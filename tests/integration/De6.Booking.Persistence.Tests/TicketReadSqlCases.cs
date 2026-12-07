using De6.Booking.Persistence;
using De6.Contracts;

internal static class TicketReadSqlCases
{
    internal static async Task Run(string server)
    {
        Guid dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
        await using var database = await TestDatabase.Create(server, 1);
        var gate = new TestGate();
        var store = new SqlBookingStore(new(database.ConnectionString, dataset, 1), gate, new HoldFixture());
        long index = 0;
        async Task<BusinessResult> Apply(BookingAction action, int seat, string owner, Guid? reservation = null)
        {
            var applied = await store.DecideAndApplyAsync(AdvancedCases.Cmd(action, seat, reservation, owner), new(1, 1), ++index);
            gate.StableIndex = index;
            return BookingEventCodec.Decode(applied.Event).Result;
        }
        var holdA = await Apply(BookingAction.Hold, 1, "A");
        var soldA = await Apply(BookingAction.Confirm, 1, "A", holdA.ReservationId);
        var holdB = await Apply(BookingAction.Hold, 2, "B");
        var soldB = await Apply(BookingAction.Confirm, 2, "B", holdB.ReservationId);
        var cancelled = await Apply(BookingAction.Hold, 3, "A");
        await Apply(BookingAction.Cancel, 3, "A", cancelled.ReservationId);
        await Apply(BookingAction.Hold, 4, "A");

        // A new store instance reconstructs the read entirely from SQL; no resolved client cache is involved.
        var reopened = new SqlBookingStore(new(database.ConnectionString, dataset, 1), gate, new HoldFixture());
        var mine = await reopened.ReadMyReservationsAsync("A", index);
        SqlTest.Require(mine.Reservations.Count == 3 && mine.Reservations.All(r => r.OwnerId == "A") &&
            mine.Reservations.Single(r => r.Status == ReservationStatus.Confirmed).TicketId == soldA.TicketId &&
            mine.Reservations.Where(r => r.Status != ReservationStatus.Confirmed).All(r => r.TicketId is null),
            "SQL ticket read lost issued identity, invented a ticket for a hold/cancel, or leaked owner B.");
        Console.WriteLine("PASS real SQL restarted reservation read restores full TicketId without changing persisted history");

        var pageA = await reopened.ReadReservationsPageAsync("A", index, 0);
        var pageB = await reopened.ReadReservationsPageAsync("B", index, 0);
        SqlTest.Require(pageA.Reservations.Count == 3 && pageA.Reservations.Single(r => r.TicketId.HasValue).TicketId == soldA.TicketId &&
            pageB.Reservations.Count == 1 && pageB.Reservations.Single().TicketId == soldB.TicketId && soldA.TicketId != soldB.TicketId &&
            (await reopened.ReadReservationsPageAsync("C", index, 0)).Reservations.Count == 0,
            "SQL paged ticket lookup mixed owners or lost the matching issued ticket.");
        Console.WriteLine("PASS real SQL paginated ticket reads keep owner, reservation, seat and ticket identities aligned");
    }
}
