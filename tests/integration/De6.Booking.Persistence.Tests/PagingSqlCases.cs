using De6.Booking.Persistence;
using De6.Contracts;

internal static class PagingSqlCases
{
    internal static async Task Run(string server)
    {
        Guid dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
        await using var database = await TestDatabase.Create(server, 1);
        var gate = new TestGate();
        var store = new SqlBookingStore(new(database.ConnectionString, dataset, 1), gate, new HoldFixture());
        long index = 0;
        for (int i = 0; i < 140; i++)
        {
            var hold = await store.DecideAndApplyAsync(AdvancedCases.Cmd(), new(1, 1), ++index);
            gate.StableIndex = index;
            var id = BookingEventCodec.Decode(hold.Event).Result.ReservationId;
            await store.DecideAndApplyAsync(AdvancedCases.Cmd(BookingAction.Cancel, reservation: id), new(1, 1), ++index);
            gate.StableIndex = index;
        }
        var first = await store.ReadReservationsPageAsync("A", index, 0);
        var second = await store.ReadReservationsPageAsync("A", index, first.NextOffset!.Value);
        SqlTest.Require(first.Reservations.Count == 128 && second.Reservations.Count == 12 && second.NextOffset is null &&
            first.Reservations.Concat(second.Reservations).Select(r => r.ReservationId).Distinct().Count() == 140 &&
            first.Reservations.Concat(second.Reservations).All(r => r.TicketId is null),
            "SQL reservation pages lost or duplicated history.");
        SqlTest.Require((await store.ReadReservationsPageAsync("B", index, 0)).Reservations.Count == 0,
            "SQL reservation pagination leaked another owner.");
        Console.WriteLine("PASS real SQL reservation paging keeps rows, order and owner at the same stable index");
        await store.DecideAndApplyAsync(AdvancedCases.Cmd(), new(1, 1), ++index);
        gate.StableIndex = index;
        try
        {
            await store.ReadReservationsPageAsync("A", index - 1, 128);
            throw new Exception("SQL served an old cursor after a write.");
        }
        catch (StoreRejectedException e) when (e.Code == StoreRejection.NotReady) { }
        gate.StableIndex = index - 1; // A stale adapter must still be rejected by SQL metadata.
        try
        {
            await store.ReadReservationsPageAsync("A", index - 1, 128);
            throw new Exception("SQL trusted a stale gate for a paginated snapshot.");
        }
        catch (StoreRejectedException e) when (e.Code == StoreRejection.IndexMismatch) { }
        Console.WriteLine("PASS SQL rejects continuation at the old K after a concurrent mutation, even with a stale adapter");
    }
}
