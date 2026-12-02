using System.Collections.Concurrent;
using De6.Booking.Domain;
using De6.Contracts;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static async Task RunBookingHistoryTests()
    {
        for (int seed = 1; seed <= 12; seed++)
        {
            int scenario = seed;
            await RunTestAsync($"Bounded booking history respects real-time order, three counters and retry, seed {seed}", async () =>
            {
                var random = new Random(scenario);
                var store = new FakeBookingStore();
                var sender = new FakeReplicationPipeline { BeforeReceiptAsync = entry => Task.Delay(1 + (int)(entry.LogIndex % 5)) };
                await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, new FakeAuthorityGate(), store, sender);
                var history = new ConcurrentBag<BookingHistoryEntry>();
                long clock = 0;
                int seat = 1 + scenario % 10;
                async Task<CommandReply> Invoke(AuthenticatedCommand command)
                {
                    long start = Interlocked.Increment(ref clock);
                    var reply = await coordinator.SubmitAsync(command, default);
                    history.Add(new(start, Interlocked.Increment(ref clock), command.Identity, reply, null));
                    return reply;
                }
                async Task Read()
                {
                    long start = Interlocked.Increment(ref clock);
                    var snapshot = await coordinator.GetSeatsAsync();
                    history.Add(new(start, Interlocked.Increment(ref clock), null, null, snapshot));
                }
                var holds = new[] { "A", "B", "C" }.Select(owner =>
                    Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), owner, seat)).OrderBy(_ => random.Next()).ToArray();
                Task<CommandReply>[] pending = holds.Select(Invoke).ToArray();
                Task readDuringHold = Read();
                var results = await Task.WhenAll(pending);
                await readDuringHold;
                int winner = Array.FindIndex(results, reply => reply.Result?.Code == ResultCodes.OkHeld);
                AssertTrue(winner >= 0);
                var reservation = results[winner].Result!.ReservationId!.Value;
                string owner = holds[winner].Identity.OwnerId;
                Func<Task<CommandReply>>[] next = [
                    () => Invoke(Fixtures.CreateConfirmCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), owner, seat, reservation)),
                    () => Invoke(Fixtures.CreateCancelCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), owner, seat, reservation)),
                    () => Invoke(holds[winner]), // A cached success remains the result of the original request.
                    () => Invoke(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "B", seat))];
                await Task.WhenAll(next.OrderBy(_ => random.Next()).Select(invoke => invoke()));
                await Read();
                var entries = history.OrderBy(entry => entry.Start).ToArray();
                AssertTrue(BookingHistoryOracle.Accepts(entries));
                // A checker must reject a plausible-looking but stale final read.
                var last = entries[^1];
                var stale = last.Read! with { Seats = Enumerable.Range(1, 10)
                    .Select(id => new SeatView(1, id, SeatStatus.Available, null, null, 0)).ToArray() };
                // If cancellation won and nobody re-held the seat, fabricate SOLD instead.
                if (last.Read!.Seats.All(value => value.Status == SeatStatus.Available))
                    stale = stale with { Seats = stale.Seats.Select(value => value.SeatNo == seat
                        ? value with { Status = SeatStatus.Sold, OwnerId = "A", ReservationId = Guid.NewGuid() } : value).ToArray() };
                entries[^1] = last with { Read = stale };
                AssertTrue(!BookingHistoryOracle.Accepts(entries));
                AssertTrue(store.Tickets.Values.GroupBy(ticket => ticket.SeatNo).All(group => group.Count() == 1));
                AssertEqual(6, store.AppliedEvents.Count); // Seven mutation invocations include one RequestId retry.
            });
        }
    }

    private sealed record BookingHistoryEntry(long Start, long End, CommandIdentity? Identity, CommandReply? Reply, StableSnapshot? Read);

    /// <summary>Independent bounded sequential specification. Does not call the domain decision engine
    /// or use LogIndex as an ordering oracle. One test driver clock establishes happens-before.</summary>
    private sealed class BookingHistoryOracle
    {
        private sealed record ModelSeat(SeatStatus Status, string? Owner = null, Guid? Reservation = null, Guid? Ticket = null);
        private readonly Dictionary<int, ModelSeat> _seats = Enumerable.Range(1, 10).ToDictionary(id => id, _ => new ModelSeat(SeatStatus.Available));
        private readonly Dictionary<Guid, (CommandIdentity Identity, BusinessResult Result)> _requests = new();
        private readonly Dictionary<Guid, (int Seat, string Owner, ReservationStatus Status, Guid? Ticket)> _reservations = new();

        private BookingHistoryOracle Clone()
        {
            var copy = new BookingHistoryOracle();
            foreach (var pair in _seats) copy._seats[pair.Key] = pair.Value;
            foreach (var pair in _requests) copy._requests.Add(pair.Key, pair.Value);
            foreach (var pair in _reservations) copy._reservations.Add(pair.Key, pair.Value);
            return copy;
        }

        internal static bool Accepts(BookingHistoryEntry[] history)
        {
            if (history.Length > 12 || history.Any(entry => entry.End <= entry.Start)) return false;
            return Search(new BookingHistoryOracle(), 0);
            bool Search(BookingHistoryOracle state, int chosen)
            {
                if (chosen == (1 << history.Length) - 1) return true;
                for (int i = 0; i < history.Length; i++)
                {
                    if ((chosen & 1 << i) != 0) continue;
                    bool predecessorMissing = history.Where((entry, index) => (chosen & 1 << index) == 0 && index != i)
                        .Any(entry => entry.End < history[i].Start);
                    if (predecessorMissing) continue;
                    var next = state.Clone();
                    if (next.Take(history[i]) && Search(next, chosen | 1 << i)) return true;
                }
                return false;
            }
        }

        private bool Take(BookingHistoryEntry entry)
        {
            if (entry.Read is { } read)
                return read.Seats.Count == 10 && read.Seats.Select(seat => seat.SeatNo).Distinct().Count() == 10 &&
                    read.Seats.All(seat => _seats.TryGetValue(seat.SeatNo, out var model) && seat.Status == model.Status &&
                        seat.OwnerId == model.Owner && seat.ReservationId == model.Reservation);
            if (entry.Identity is not { } id || entry.Reply is not { Status: TransportStatus.Final, Result: { } result }) return false;
            if (_requests.TryGetValue(id.RequestId, out var previous)) return previous.Identity == id && previous.Result == result;
            var command = id.Command;
            if (result.TripId != command.TripId || result.SeatNo != command.SeatNo) return false;
            var seat = _seats[command.SeatNo];
            string expected;
            Guid? reservationId = null, ticketId = null;
            if (command.Action == BookingAction.Hold)
            {
                expected = seat.Status switch { SeatStatus.Available => ResultCodes.OkHeld, SeatStatus.Held => ResultCodes.SeatBusy, _ => ResultCodes.AlreadySold };
                if (expected == ResultCodes.OkHeld)
                {
                    reservationId = result.ReservationId;
                    if (reservationId is null || reservationId == Guid.Empty || _reservations.ContainsKey(reservationId.Value)) return false;
                    _reservations.Add(reservationId.Value, (command.SeatNo, id.OwnerId, ReservationStatus.Held, null));
                    _seats[command.SeatNo] = new(SeatStatus.Held, id.OwnerId, reservationId);
                }
            }
            else
            {
                if (command.ReservationId is not { } requested || !_reservations.TryGetValue(requested, out var reservation))
                    expected = ResultCodes.ReservationNotFound;
                else if (reservation.Owner != id.OwnerId) expected = ResultCodes.NotOwner;
                else if (reservation.Seat != command.SeatNo) expected = ResultCodes.ReservationSeatMismatch;
                else if (reservation.Status == ReservationStatus.Cancelled)
                {
                    expected = command.Action == BookingAction.Confirm ? ResultCodes.ReservationCancelled : ResultCodes.AlreadyCancelled;
                    if (command.Action == BookingAction.Cancel) reservationId = requested;
                }
                else if (reservation.Status == ReservationStatus.Confirmed)
                {
                    expected = command.Action == BookingAction.Confirm ? ResultCodes.AlreadyConfirmed : ResultCodes.TicketNotCancellable;
                    if (command.Action == BookingAction.Confirm) { reservationId = requested; ticketId = reservation.Ticket; }
                }
                else
                {
                    reservationId = requested;
                    if (command.Action == BookingAction.Confirm)
                    {
                        expected = ResultCodes.OkSold; ticketId = result.TicketId;
                        if (ticketId is null || ticketId == Guid.Empty || _reservations.Values.Any(value => value.Ticket == ticketId)) return false;
                        _seats[command.SeatNo] = new(SeatStatus.Sold, id.OwnerId, requested, ticketId);
                        _reservations[requested] = (command.SeatNo, id.OwnerId, ReservationStatus.Confirmed, ticketId);
                    }
                    else
                    {
                        expected = ResultCodes.OkCancelled;
                        _seats[command.SeatNo] = new(SeatStatus.Available);
                        _reservations[requested] = (command.SeatNo, id.OwnerId, ReservationStatus.Cancelled, null);
                    }
                }
            }
            if (result.Code != expected || result.ReservationId != reservationId || result.TicketId != ticketId) return false;
            _requests.Add(id.RequestId, (id, result)); return true;
        }
    }
}
