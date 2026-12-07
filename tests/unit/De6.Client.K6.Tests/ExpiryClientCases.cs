using De6.Client.Sdk;
using De6.Contracts;

internal static class ExpiryClientCases
{
    internal static IEnumerable<(string Name, Func<Task<bool>> Run)> All(Guid dataset)
    {
        DateTime start = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        yield return ("TTL UI 60/1/0s countdown follows the persisted server deadline; timer zero never releases a seat", async () =>
        {
            var gateway = new Gateway(dataset, start);
            var clock = new Clock(start);
            await using var controller = new BookingController(gateway, "A", dataset, 1, timeProvider: clock);
            await controller.StartAsync();
            bool initial = controller.BuildCells()[0].HoldSecondsRemaining == 60 && controller.GetActions(1).CanConfirm;
            clock.Now = start.AddSeconds(59);
            bool before = controller.BuildCells()[0].HoldSecondsRemaining == 1 && controller.GetActions(1).CanConfirm;
            clock.Now = start.AddSeconds(60);
            bool boundary = controller.BuildCells()[0] is { Status: SeatStatus.Held, HoldSecondsRemaining: 0 } &&
                !controller.GetActions(1).CanConfirm && !controller.GetActions(1).CanHold && controller.GetActions(1).CanCancel;
            gateway.ReleasedByServer = true;
            await controller.RefreshAsync();
            return initial && before && boundary && controller.BuildCells()[0].Status == SeatStatus.Available &&
                controller.GetActions(1).CanHold && gateway.Commands == 0;
        });
        foreach (int seconds in new[] { 30, 65 })
        yield return ($"TTL UI restart at {seconds}s restores remaining time without granting a fresh 60 seconds", async () =>
        {
            var gateway = new Gateway(dataset, start);
            var clock = new Clock(start.AddSeconds(seconds));
            await using var controller = new BookingController(gateway, "A", dataset, 1, timeProvider: clock);
            await controller.StartAsync();
            int remaining = Math.Max(0, 60 - seconds);
            return controller.Last is null && controller.Pending.Count == 0 &&
                controller.MyReservations.Single().ExpiresAtUtc == start.AddSeconds(60) &&
                controller.BuildCells()[0].HoldSecondsRemaining == remaining &&
                controller.GetActions(1).CanConfirm == (remaining > 0) && !controller.GetActions(1).CanHold;
        });
        yield return ("TTL UI legacy NULL hold stays manual rather than inventing a deadline", async () =>
        {
            var gateway = new Gateway(dataset, start) { Legacy = true };
            await using var controller = new BookingController(gateway, "A", dataset, 1, timeProvider: new Clock(start.AddDays(1)));
            await controller.StartAsync();
            return controller.BuildCells()[0].HoldSecondsRemaining is null && controller.GetActions(1).CanConfirm;
        });
        yield return ("TTL read codec carries the server deadline but never exports internal expiry identity", () =>
        {
            var row = new ReservationReadRow(Guid.NewGuid(), 1, 1, "A", ReservationStatus.Held, start, 1,
                ExpiresAtUtc: start.AddSeconds(60));
            byte[] bytes = ReadModelCodec.WriteReservations(new(dataset, 1, 1, new[] { row }));
            string json = System.Text.Encoding.UTF8.GetString(bytes);
            var read = ReadModelCodec.ParseReservations(bytes);
            return Task.FromResult(read.Reservations.Single().ExpiresAtUtc == row.ExpiresAtUtc &&
                !json.Contains("expiryRequestId", StringComparison.Ordinal));
        });
        yield return ("TTL read codec rejects a changed/non-60s deadline", () =>
        {
            var row = new ReservationReadRow(Guid.NewGuid(), 1, 1, "A", ReservationStatus.Held, start, 1,
                ExpiresAtUtc: start.AddSeconds(61));
            try { ReadModelCodec.ParseReservations(ReadModelCodec.WriteReservations(new(dataset, 1, 1, new[] { row }))); return Task.FromResult(false); }
            catch (InvalidDataException) { return Task.FromResult(true); }
        });
    }

    private sealed class Clock(DateTime now) : TimeProvider
    {
        internal DateTime Now = now;
        public override DateTimeOffset GetUtcNow() => new(Now);
    }
    private sealed class Gateway(Guid dataset, DateTime start) : IBookingGateway
    {
        private readonly Guid reservation = Guid.NewGuid();
        internal bool ReleasedByServer, Legacy;
        internal int Commands;
        public ClientNodeStatus? ActiveStatus => null;
        public Task<StableSnapshot> ReadSeatsAsync(CancellationToken token)
        {
            long index = ReleasedByServer ? 2 : 1;
            return Task.FromResult(new StableSnapshot(dataset, 1, index, Enumerable.Range(1, 10).Select(n =>
                n == 1 && !ReleasedByServer ? new SeatView(1,n,SeatStatus.Held,reservation,"A",1) :
                    new SeatView(1,n,SeatStatus.Available,null,null,n == 1 ? index : 0)).ToArray()));
        }
        public Task<ReservationsSnapshot> ReadMyReservationsAsync(CancellationToken token) => Task.FromResult(new ReservationsSnapshot(
            dataset, 1, ReleasedByServer ? 2 : 1, new[] { new ReservationReadRow(reservation,1,1,"A",
                ReleasedByServer ? ReservationStatus.Expired : ReservationStatus.Held, start, ReleasedByServer ? 2 : 1,
                ExpiresAtUtc: Legacy ? null : start.AddSeconds(60)) }));
        public Task<IReadOnlyList<PendingCommand>> ReadPendingAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<PendingCommand>>([]);
        public Task<CommandOutcome> ExecuteAsync(CommandIdentity command, ReadOnlyMemory<byte> bytes, CancellationToken token)
        { Commands++; throw new NotSupportedException(); }
        public Task<CommandOutcome> ResolveAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
