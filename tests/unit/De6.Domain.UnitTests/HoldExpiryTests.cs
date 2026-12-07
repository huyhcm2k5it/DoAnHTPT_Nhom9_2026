using System.Text.Json;
using De6.Booking.Domain;
using De6.Cluster.Control;
using De6.Contracts;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static async Task RunHoldExpiryTests()
    {
        DateTime start = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        var engine = new ExpiringBookingDecisionEngine();
        CommandIdentity Cmd(BookingAction action, Guid? reservation = null, string owner = "A", Guid? request = null)
        {
            var data = new CommandData(action, 1, 1, reservation);
            return new(Fixtures.SampleDatasetId, request ?? Guid.NewGuid(), owner,
                BookingCanonical.CommandHash(Fixtures.SampleDatasetId, owner, data), data);
        }
        var holdCommand = Cmd(BookingAction.Hold);
        var held = engine.Decide(holdCommand, new(new(1, 1, SeatStatus.Available, null, null, 0), null, null, null), 1, start);
        var reservation = held.Patch.ReservationAfter!;
        var heldState = new BookingState(held.Patch.SeatAfter!, reservation, reservation, null);
        var expiry = new InternalExpiryCommand(Fixtures.SampleDatasetId, reservation.ExpiryRequestId!.Value,
            "A", 1, 1, reservation.ReservationId, reservation.ExpiresAtUtc!.Value);
        void RequireExpiry(bool ok, string message) { if (!ok) throw new Exception(message); }
        void RejectExpiry(Action work, string code)
        {
            try { work(); throw new Exception("Expected " + code); }
            catch (BookingCommandNotApplicableException error) when (error.Code == code) { }
        }

        RunTest("TTL fresh HOLD persists exactly 60 seconds and one distinct expiry identity", () =>
            RequireExpiry(held.Result.Code == ResultCodes.OkHeld && reservation.CreatedUtc == start &&
                reservation.ExpiresAtUtc == start.AddSeconds(60) && reservation.ExpiryRequestId is not null &&
                reservation.ExpiryRequestId != holdCommand.RequestId, "HOLD deadline/identity incorrect"));

        foreach (int seconds in new[] { 0, 59 })
        RunTest($"TTL CONFIRM at {seconds}s is valid and preserves expiry metadata", () =>
        {
            var sold = engine.Decide(Cmd(BookingAction.Confirm, reservation.ReservationId), heldState, 2, start.AddSeconds(seconds));
            RequireExpiry(sold.Result.Code == ResultCodes.OkSold && sold.Result.TicketId is not null &&
                sold.Patch.ReservationAfter!.ExpiresAtUtc == reservation.ExpiresAtUtc &&
                sold.Patch.ReservationAfter.ExpiryRequestId == reservation.ExpiryRequestId &&
                sold.Patch.TicketCreated!.SoldUtc == start.AddSeconds(seconds), "Valid CONFIRM changed deadline or failed");
        });

        foreach (int seconds in new[] { 60, 61 })
        RunTest($"TTL CONFIRM at {seconds}s is expired and creates no ticket/patch", () =>
        {
            var expired = engine.Decide(Cmd(BookingAction.Confirm, reservation.ReservationId), heldState, 2, start.AddSeconds(seconds));
            RequireExpiry(expired.Result.Code == ResultCodes.ReservationExpired && expired.Patch.Kind == DecisionKind.NoChange &&
                expired.Patch.TicketCreated is null && expired.Result.ReservationId is null && expired.Result.TicketId is null,
                "Late CONFIRM issued a ticket or changed state");
        });

        foreach (int seconds in new[] { 0, 59 })
        RunTest($"TTL early EXPIRE at {seconds}s is non-mutating and reusable", () =>
            RejectExpiry(() => engine.Decide(expiry.ToCommand().Identity, heldState, 2, start.AddSeconds(seconds)), "EXPIRY_NOT_DUE"));

        RunTest("TTL exact-boundary EXPIRE releases HELD and retains immutable deadline/history", () =>
        {
            var expired = engine.Decide(expiry.ToCommand().Identity, heldState, 2, start.AddSeconds(60));
            RequireExpiry(expired.Patch.Kind == DecisionKind.HoldExpired && expired.Result.Code == ResultCodes.OkExpired &&
                expired.Patch.SeatAfter is { Status: SeatStatus.Available, ReservationId: null, OwnerId: null } &&
                expired.Patch.ReservationAfter is { Status: ReservationStatus.Expired } r &&
                r.ExpiresAtUtc == reservation.ExpiresAtUtc && r.ExpiryRequestId == reservation.ExpiryRequestId,
                "EXPIRE did not release only its own reservation");
        });

        foreach (string mismatch in new[] { "request", "owner", "deadline", "reservation" })
        RunTest("TTL EXPIRE rejects a stale persisted binding: " + mismatch, () =>
        {
            var old = mismatch switch
            {
                "request" => expiry with { RequestId = Guid.NewGuid() },
                "owner" => expiry with { OwnerId = "B" },
                "deadline" => expiry with { ExpectedExpiresAtUtc = start.AddSeconds(61) },
                _ => expiry with { ReservationId = Guid.NewGuid() }
            };
            RejectExpiry(() => engine.Decide(old.ToCommand().Identity, heldState, 2, start.AddSeconds(65)), "EXPIRY_OBSOLETE");
        });

        RunTest("TTL SOLD is never expired and later CONFIRM returns the existing ticket", () =>
        {
            var sold = engine.Decide(Cmd(BookingAction.Confirm, reservation.ReservationId), heldState, 2, start.AddSeconds(59));
            var soldState = new BookingState(sold.Patch.SeatAfter!, sold.Patch.ReservationAfter, sold.Patch.ReservationAfter,
                sold.Patch.TicketCreated, sold.Patch.TicketCreated);
            RejectExpiry(() => engine.Decide(expiry.ToCommand().Identity, soldState, 3, start.AddMinutes(2)), "EXPIRY_OBSOLETE");
            var again = engine.Decide(Cmd(BookingAction.Confirm, reservation.ReservationId), soldState, 3, start.AddMinutes(2));
            RequireExpiry(again.Result.Code == ResultCodes.AlreadyConfirmed && again.Result.TicketId == sold.Result.TicketId,
                "A committed sale was reconsidered using the current clock");
        });

        RunTest("TTL an old cancelled expiry cannot release a fresh hold", () =>
        {
            var cancelled = reservation with { Status = ReservationStatus.Cancelled, UpdatedIndex = 2 };
            var fresh = reservation with { ReservationId = Guid.NewGuid(), CreatedUtc = start.AddSeconds(65),
                ExpiresAtUtc = start.AddSeconds(125), ExpiryRequestId = Guid.NewGuid(), UpdatedIndex = 3 };
            var state = new BookingState(new(1, 1, SeatStatus.Held, fresh.ReservationId, "A", 3), cancelled, fresh, null);
            RejectExpiry(() => engine.Decide(expiry.ToCommand().Identity, state, 4, start.AddSeconds(66)), "EXPIRY_OBSOLETE");
            RequireExpiry(state.Seat.ReservationId == fresh.ReservationId && state.CurrentReservation == fresh, "Stale expiry changed new hold");
        });

        RunTest("TTL legacy NULL deadlines remain manual and can still be confirmed", () =>
        {
            var legacy = reservation with { ExpiresAtUtc = null, ExpiryRequestId = null };
            var state = heldState with { RequestedReservation = legacy, CurrentReservation = legacy };
            var sold = engine.Decide(Cmd(BookingAction.Confirm, legacy.ReservationId), state, 2, start.AddDays(5));
            RequireExpiry(sold.Result.Code == ResultCodes.OkSold && sold.Patch.ReservationAfter!.ExpiresAtUtc is null &&
                sold.Patch.ReservationAfter.ExpiryRequestId is null, "Legacy hold was silently expired/retimed");
        });

        RunTest("TTL v2 event binds origin, recorded UTC decision and immutable deadline", () =>
        {
            var value = new BookingEvent(2, Fixtures.SampleDatasetId, 1, 1, 1, Guid.NewGuid(), Fixtures.ExpectedSeedHash,
                holdCommand.RequestId, "A", holdCommand.CommandHash, holdCommand.Command, 0, held.Patch, held.Result)
                { Origin = "CLIENT", DecisionUtc = start };
            var encoded = BookingEventCodec.Encode(value);
            RequireExpiry(BookingEventCodec.Decode(encoded) == value, "v2 event did not round-trip");
            try { BookingEventCodec.Encode(value with { ProtocolVersion = 1, Origin = null, DecisionUtc = null });
                throw new Exception("v1 accepted new expiry fields"); } catch (ArgumentException) { }
            try { BookingEventCodec.Encode(value with { Origin = "SYSTEM" });
                throw new Exception("Client event accepted SYSTEM origin"); } catch (ArgumentException) { }
        });

        RunTest("TTL public codec refuses forged EXPIRE/origin/deadline commands", () =>
        {
            foreach (string payload in new[] {
                "{\"action\":\"EXPIRE\",\"tripId\":1,\"seatNo\":1,\"reservationId\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"}",
                "{\"action\":\"HOLD\",\"tripId\":1,\"seatNo\":1,\"origin\":\"SYSTEM\"}",
                "{\"action\":\"HOLD\",\"tripId\":1,\"seatNo\":1,\"expiresAtUtc\":\"2026-12-07T00:01:00Z\"}" })
            {
                using var json = JsonDocument.Parse(payload);
                RequireExpiry(!BookingCommandCodec.TryRead(json.RootElement, out _, out _), "Forged public expiry accepted");
            }
        });

        await RunTestAsync("TTL public coordinator port refuses EXPIRE without changing gate or log", async () =>
        {
            var gate = new FakeAuthorityGate();
            var store = new FakeBookingStore { NodeId = 1 };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, gate, store, new FakeReplicationPipeline());
            var reply = await coordinator.SubmitAsync(expiry.ToCommand(), default);
            RequireExpiry(reply.Status == TransportStatus.Rejected && gate.CanServe && store.AppliedEvents.Count == 0,
                "Public port admitted expiry or closed serving");
        });

        await RunTestAsync("TTL early internal expiry leaves serving ready and does not poison its RequestId", async () =>
        {
            var gate = new FakeAuthorityGate();
            var store = new ExpiryPreconditionStore();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, gate, store, new FakeReplicationPipeline());
            foreach (string code in new[] { "EXPIRY_NOT_DUE", "EXPIRY_OBSOLETE" })
            {
                store.Code = code;
                var reply = await coordinator.SubmitExpiryAsync(expiry);
                RequireExpiry(reply.Status == TransportStatus.Rejected && reply.ErrorCode == code && gate.CanServe &&
                    store.Inner.AppliedEvents.Count == 0 && store.Inner.Requests.Count == 0, "Non-mutating expiry poisoned state");
            }
        });

        await RunTestAsync("Hash boundary rejects uppercase/wrong hash before Apply and still accepts the lower retry", async () =>
        {
            var gate = new FakeAuthorityGate();
            var store = new FakeBookingStore { NodeId = 1 };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, gate, store, new FakeReplicationPipeline());
            var identity = holdCommand;
            foreach (string hash in new[] { identity.CommandHash.ToUpperInvariant(), new string('0', 64) })
            {
                var rejected = await coordinator.SubmitAsync(new(identity with { CommandHash = hash }), default);
                RequireExpiry(rejected.Status == TransportStatus.Rejected && gate.CanServe && store.AppliedEvents.Count == 0,
                    "Invalid hash reached storage or blocked the gate");
            }
            var final = await coordinator.SubmitAsync(new(identity), default);
            var retry = await coordinator.SubmitAsync(new(identity), default);
            RequireExpiry(final.Status == TransportStatus.Final && retry.Result == final.Result && store.AppliedEvents.Count == 1,
                "Lowercase original RequestId no longer works after invalid attempts");
        });

        await RunTestAsync("TTL scan snapshot lease and mutation admission are serialized by the actual coordinator", async () =>
        {
            var control = ReviewReadyControl(3);
            var store = new ExpiryScanStore(control);
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store, new FakeReplicationPipeline());
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var scan = coordinator.GetDueExpiriesAsync(start, limit.Token);
            await store.ScanStarted.Task.WaitAsync(limit.Token);
            var mutation = coordinator.SubmitAsync(new(holdCommand), limit.Token);
            try
            {
                await Task.Delay(30, limit.Token);
                RequireExpiry(!mutation.IsCompleted && control.CanServe && store.Inner.AppliedEvents.Count == 0,
                    "A scan's read lease raced mutation admission or closed the serving gate");
            }
            finally { store.ScanRelease.TrySetResult(); }
            await scan.WaitAsync(limit.Token);
            var result = await mutation.WaitAsync(limit.Token);
            RequireExpiry(result.Status == TransportStatus.Final && control.CanServe && control.Snapshot.StableIndex == 1,
                "A mutation did not complete after the scan released its snapshot lease");
        });

        await RunTestAsync("TTL scan waits for an in-flight mutation and reads its published stable prefix", async () =>
        {
            var control = ReviewReadyControl(3);
            var store = new ExpiryScanStore(control);
            store.ScanRelease.TrySetResult();
            var finding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            store.Inner.BeforeFindAsync = () => { finding.TrySetResult(); return release.Task; };
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, store, new FakeReplicationPipeline());
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var mutation = coordinator.SubmitAsync(new(holdCommand), limit.Token);
            await finding.Task.WaitAsync(limit.Token);
            var scan = coordinator.GetDueExpiriesAsync(start, limit.Token);
            try
            {
                await Task.Delay(30, limit.Token);
                RequireExpiry(!store.ScanStarted.Task.IsCompleted && !scan.IsCompleted, "Expiry scan entered while mutation held the coordinator turn");
            }
            finally { release.TrySetResult(); }
            RequireExpiry((await mutation.WaitAsync(limit.Token)).Status == TransportStatus.Final, "Mutation failed during scan overlap");
            await scan.WaitAsync(limit.Token);
            RequireExpiry(store.ScannedIndex == 1 && control.CanServe, "Scan did not observe the mutation's stable prefix");
        });
    }

    private sealed class ExpiryScanStore(ClusterControl control) : De6.Booking.Domain.IBookingStore, IDueExpiryStore
    {
        internal readonly FakeBookingStore Inner = new();
        internal readonly TaskCompletionSource ScanStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ScanRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long ScannedIndex;
        public long GetStableIndex() => control.Snapshot.StableIndex;
        public ValueTask<ExistingRequestRecord?> FindByRequestIdAsync(Guid id, CancellationToken token = default) => Inner.FindByRequestIdAsync(id, token);
        public ValueTask<StableSnapshot> ReadSeatsSnapshotAsync(long index, CancellationToken token = default) => Inner.ReadSeatsSnapshotAsync(index, token);
        public ValueTask<StableReservationsSnapshot> ReadReservationsSnapshotAsync(string owner, long index, CancellationToken token = default) => Inner.ReadReservationsSnapshotAsync(owner, index, token);
        public async Task<StoreApplyResult> DecideAndApplyAsync(AuthenticatedCommand command, ServingAuthorityStamp stamp, long index, CancellationToken token = default)
        {
            using var lease = control.EnterAdmittedPrimary(stamp, index);
            var result = await Inner.DecideAndApplyAsync(command, stamp, index, token);
            control.RecordLocalAppliedIndex(index);
            return result;
        }
        public async Task MarkStableAsync(long index, ServingAuthorityStamp stamp, CancellationToken token = default)
        {
            control.PublishStableIndex(stamp, index);
            await Inner.MarkStableAsync(index, stamp, token);
        }
        public async Task<IReadOnlyList<InternalExpiryCommand>> ReadDueExpiriesAsync(long index, DateTime now, CancellationToken token = default)
        {
            using var lease = control.EnterSnapshot(index);
            ScannedIndex = index;
            ScanStarted.TrySetResult();
            await ScanRelease.Task.WaitAsync(token);
            return [];
        }
    }

    private sealed class ExpiryPreconditionStore : De6.Booking.Domain.IBookingStore
    {
        internal FakeBookingStore Inner { get; } = new();
        internal string Code = "EXPIRY_NOT_DUE";
        public long GetStableIndex() => Inner.GetStableIndex();
        public ValueTask<ExistingRequestRecord?> FindByRequestIdAsync(Guid id, CancellationToken token = default) => Inner.FindByRequestIdAsync(id, token);
        public ValueTask<StableSnapshot> ReadSeatsSnapshotAsync(long index, CancellationToken token = default) => Inner.ReadSeatsSnapshotAsync(index, token);
        public ValueTask<StableReservationsSnapshot> ReadReservationsSnapshotAsync(string owner, long index, CancellationToken token = default) => Inner.ReadReservationsSnapshotAsync(owner, index, token);
        public Task<StoreApplyResult> DecideAndApplyAsync(AuthenticatedCommand command, ServingAuthorityStamp stamp, long nextIndex, CancellationToken token = default) =>
            throw new BookingCommandNotApplicableException(Code);
        public Task MarkStableAsync(long index, ServingAuthorityStamp stamp, CancellationToken token = default) => Inner.MarkStableAsync(index, stamp, token);
    }
}
