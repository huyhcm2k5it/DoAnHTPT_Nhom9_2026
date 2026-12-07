using System.Text.Json;
using De6.Demo;

internal static class LiveBookingRacesCase
{
    internal static async Task<int> RunRepository(string repository, string evidence)
    {
        Directory.CreateDirectory(evidence);
        var checks = new List<string>();
        try
        {
            DemoEnvironment.EnsurePortsFree();
            var profile = await DemoProfile.CreateAsync(repository, evidence);
            await using var environment = new DemoEnvironment(profile);
            await environment.Start();
            await environment.Recover("race-bootstrap", "Bootstrap");
            string[] owners = ["A", "B", "C"];
            Guid[] requestIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
            object hold = new { type = "HOLD", tripId = 1, seatNo = 1, reservationId = (Guid?)null };
            var held = await Task.WhenAll(owners.Select((owner, i) => environment.Rpc.Client(3, hold, requestIds[i], owner: owner)));
            Check(held.All(r => r.GetProperty("status").GetString() == "FINAL"), "All three concurrent callers receive authoritative FINAL results");
            Check(held.Count(r => Code(r) == "OK_HELD") == 1 && held.Count(r => Code(r) == "SEAT_BUSY") == 2,
                "Three TLS callers race one seat: exactly one hold and two SEAT_BUSY results");
            int winner = Array.FindIndex(held, r => Code(r) == "OK_HELD");
            var reservation = Guid.Parse(held[winner].GetProperty("result").GetProperty("reservationId").GetString()!);
            var duplicate = await environment.Rpc.Client(3, hold, requestIds[winner], owner: owners[winner]);
            Check(DemoEvidence.SameBusinessResult(held[winner].GetProperty("result"), duplicate.GetProperty("result")),
                "Concurrent winner retries the same request and retains the original reservation");
            int other = (winner + 1) % 3;
            var wrongOwner = await environment.Rpc.Client(3, new { type = "CONFIRM", tripId = 1, seatNo = 1, reservationId = reservation }, Guid.NewGuid(), owner: owners[other]);
            Check(wrongOwner.GetProperty("status").GetString() == "FINAL" && Code(wrongOwner) == "NOT_OWNER",
                "An authenticated losing owner cannot confirm the winning reservation");
            var cancelled = await environment.Rpc.Client(3, new { type = "CANCEL", tripId = 1, seatNo = 1, reservationId = reservation }, Guid.NewGuid(), owner: owners[winner]);
            Check(Code(cancelled) == "OK_CANCELLED", "The winning owner can release its own held seat");
            var second = await environment.Rpc.Client(3, hold, Guid.NewGuid(), owner: owners[other]);
            Check(Code(second) == "OK_HELD", "A new owner can acquire the released seat with a new reservation");
            var secondReservation = Guid.Parse(second.GetProperty("result").GetProperty("reservationId").GetString()!);
            var terminal = await Task.WhenAll(
                environment.Rpc.Client(3, new { type = "CONFIRM", tripId = 1, seatNo = 1, reservationId = secondReservation }, Guid.NewGuid(), owner: owners[other]),
                environment.Rpc.Client(3, new { type = "CANCEL", tripId = 1, seatNo = 1, reservationId = secondReservation }, Guid.NewGuid(), owner: owners[other]));
            bool sold = terminal.Count(r => Code(r) == "OK_SOLD") == 1 && terminal.Count(r => Code(r) == "TICKET_NOT_CANCELLABLE") == 1;
            bool released = terminal.Count(r => Code(r) == "OK_CANCELLED") == 1 && terminal.Count(r => Code(r) == "RESERVATION_CANCELLED") == 1;
            Check(terminal.All(r => r.GetProperty("status").GetString() == "FINAL") && (sold || released),
                "Concurrent CONFIRM/CANCEL has exactly one terminal transition and a consistent losing result");
            JsonElement[] snapshots = [];
            await DemoEnvironment.Wait(async () =>
            {
                snapshots = await Task.WhenAll(new[] { 1, 2, 3 }.Select(i => environment.Rpc.Agent(i, new { type = "SQL" })));
                return snapshots.All(s => s.GetProperty("events").GetArrayLength() == 8 && s.GetProperty("results").GetArrayLength() == 8 &&
                    s.GetProperty("tickets").GetArrayLength() == (sold ? 1 : 0) && s.GetProperty("audit").GetProperty("matchesHistory").GetBoolean()) &&
                    snapshots.Select(s => s.GetProperty("audit").GetProperty("headHash").GetString()).Distinct().Count() == 1 &&
                    snapshots.Select(s => s.GetProperty("audit").GetProperty("digest").GetString()).Distinct().Count() == 1;
            }, "Racing calls converge on all SQL replicas", 40);
            foreach (var snapshot in snapshots)
            {
                var seat = snapshot.GetProperty("seats").EnumerateArray().Single(r => r.GetProperty("SeatNo").GetInt32() == 1);
                Check(seat.GetProperty("Status").GetString() == (sold ? "SOLD" : "AVAILABLE"), "Replica seat matches the one terminal outcome S" + snapshot.GetProperty("nodeId").GetInt32());
            }
            DemoJson.Save(Path.Combine(evidence, "race-sql-final.json"), snapshots);
            // Sell-out runs last in the same dataset, without resetting earlier history.
            for (int seatNo = sold ? 2 : 1; seatNo <= 10; seatNo++)
            {
                var reserve = await environment.Rpc.Client(3, new { type = "HOLD", tripId = 1, seatNo, reservationId = (Guid?)null }, Guid.NewGuid(), owner: "A");
                Check(Code(reserve) == "OK_HELD", "Sell-out holds an available seat " + seatNo);
                var reservedId = Guid.Parse(reserve.GetProperty("result").GetProperty("reservationId").GetString()!);
                var purchase = await environment.Rpc.Client(3, new { type = "CONFIRM", tripId = 1, seatNo, reservationId = reservedId }, Guid.NewGuid(), owner: "A");
                Check(purchase.GetProperty("status").GetString() == "FINAL" && Code(purchase) == "OK_SOLD", "Sell-out issues a final ticket for seat " + seatNo);
            }
            var oversold = await environment.Rpc.Client(3, hold, Guid.NewGuid(), owner: "B");
            Check(Code(oversold) == "ALREADY_SOLD", "A further request cannot sell a previously sold seat");
            await DemoEnvironment.Wait(async () =>
            {
                snapshots = await Task.WhenAll(new[] { 1, 2, 3 }.Select(i => environment.Rpc.Agent(i, new { type = "SQL" })));
                return snapshots.All(s => s.GetProperty("tickets").GetArrayLength() == 10 &&
                    s.GetProperty("tickets").EnumerateArray().Select(r => r.GetProperty("TicketId").GetGuid()).Distinct().Count() == 10 &&
                    s.GetProperty("seats").EnumerateArray().Count(r => r.GetProperty("Status").GetString() == "SOLD") == 10 &&
                    s.GetProperty("audit").GetProperty("matchesHistory").GetBoolean()) &&
                    snapshots.Select(s => s.GetProperty("audit").GetProperty("headHash").GetString()).Distinct().Count() == 1 &&
                    snapshots.Select(s => s.GetProperty("audit").GetProperty("digest").GetString()).Distinct().Count() == 1;
            }, "Sell-out keeps exactly ten tickets and equal audited histories", 40);
            Check(true, "All three SQL replicas contain exactly ten sold seats and ten distinct tickets after sell-out");
            DemoJson.Save(Path.Combine(evidence, "sellout-sql-final.json"), snapshots);
            DemoJson.Save(Path.Combine(evidence, "live-booking-races.json"), new { verdict = "PASS", samePhysicalMachine = true, sameSqlInstance = true, sold, checks });
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL live booking races: " + error);
            DemoJson.Save(Path.Combine(evidence, "live-booking-races.json"), new { verdict = "FAIL", samePhysicalMachine = true, sameSqlInstance = true, checks, error = error.ToString() });
            return 1;
        }
        void Check(bool ok, string name)
        { if (!ok) throw new InvalidOperationException(name); checks.Add(name); Console.WriteLine("PASS " + name); }
        static string? Code(JsonElement value) => value.GetProperty("result").GetProperty("code").GetString();
    }
}
