using System.Diagnostics;
using System.Text.Json;
using De6.Demo;

internal static class RegressionChecks
{
    public static async Task<int> Run()
    {
        int checks = 0;
        void Assert(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
        void Reject(Action action, string name)
        {
            try { action(); }
            catch (Exception e) when (e is DemoAssertionException or InvalidOperationException or InvalidDataException) { checks++; return; }
            throw new Exception(name);
        }
        var dataset = Guid.NewGuid(); var reservation = Guid.NewGuid();
        JsonElement Board(Guid? data = null, long epoch = 1, long index = 0, string firstStatus = "AVAILABLE", string? owner = null, Guid? res = null, long version = 0, int count = 10, bool duplicate = false) =>
            DemoJson.Element(new
            {
                status = "FINAL",
                datasetId = data ?? dataset,
                epoch,
                appliedIndex = index,
                seats = Enumerable.Range(1, count).Select(n => new
                {
                    tripId = 1,
                    seatNo = duplicate && n == 10 ? 9 : n,
                    status = n == 1 ? firstStatus : "AVAILABLE",
                    ownerId = n == 1 ? owner : null,
                    reservationId = n == 1 ? res : null,
                    versionIndex = n == 1 ? version : 0
                }).ToArray()
            });
        var baseline = Board();
        DemoEvidence.RequireSameSeats(baseline, baseline); Assert(true, "Identical published seats accepted");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(firstStatus: "HELD", owner: "C", res: reservation)), "K0 label must not hide leaked HELD projection");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(owner: "C")), "Owner changes cannot hide behind the same index");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(res: reservation)), "Reservation changes cannot hide behind the same index");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(version: 1)), "Unpublished version rejected");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(data: Guid.NewGuid())), "Wrong dataset rejected");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(epoch: 2)), "Wrong epoch rejected");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(count: 9)), "Missing seat rejected");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(duplicate: true)), "Duplicate seat rejected");
        Reject(() => DemoEvidence.RequireSameSeats(baseline, Board(firstStatus: "INVALID")), "Invalid status is an oracle failure");
        var result = DemoJson.Element(new { code = "OK_HELD", tripId = 1, seatNo = 1, reservationId = reservation.ToString("N"), ticketId = (string?)null });
        DemoEvidence.RequireHeldSeats(baseline, Board(index: 1, firstStatus: "HELD", owner: "C", res: reservation, version: 1), result, "C");
        Assert(true, "Published HOLD matches all ten seats and exact result identity");
        Reject(() => DemoEvidence.RequireHeldSeats(baseline, Board(index: 1, firstStatus: "HELD", owner: "B", res: reservation, version: 1), result, "C"), "Wrong HOLD owner rejected after Stable");
        var correlation = Guid.NewGuid();
        Reject(() => DemoEvidence.RequireReadObserved(DemoJson.Element(new { events = Array.Empty<object>() }), correlation), "Timeout before Host observes read is not a passing safety test");
        DemoEvidence.RequireReadObserved(DemoJson.Element(new { events = new[] { new { category = "demo_observation", point = "ReadSeats", correlationId = correlation } } }), correlation);
        Assert(true, "Read timeout bound to the actual Host correlation");

        var folder = Path.Combine(Path.GetTempPath(), "de6-demo-regression-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            var journal = new DemoRecoveryJournal(folder); int created = 0;
            object Request() { created++; return new { runId = Guid.NewGuid(), kind = "Rejoin" }; }
            var first = journal.Prepare("first", Request); journal.Complete(first);
            var second = journal.Prepare("second", Request);
            var checkpoint = second.Request + ".checkpoint.json"; File.WriteAllText(checkpoint, "original-checkpoint");
            var pendingBytes = File.ReadAllBytes(Path.Combine(folder, "pending.json"));
            var replayFirst = journal.Prepare("first", () => throw new Exception("Completed request was recreated"));
            Assert(journal.IsCompleted(replayFirst) && created == 2, "Completed first substep skips execution and factory");
            Assert(journal.Pending == second, "Skipping first substep preserves second pending request");
            Reject(() => journal.Prepare("third", Request), "Cannot overwrite a pending recovery with a new key");
            Assert(pendingBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "pending.json"))), "Rejected recovery leaves pending bytes intact");
            var resumed = journal.Prepare("second", () => throw new Exception("Pending RunId replaced"));
            Assert(resumed == second && File.ReadAllText(checkpoint) == "original-checkpoint", "Resume keeps path, RunId, hash and checkpoint");
            Reject(() => journal.ClearExpectedRejection(), "An interrupted Rejoin must not be cleared as an expected rejection");
            journal.Complete(second); Assert(journal.Pending is null, "Only successful completion clears matching pending");
            // Crash after writing completed.json but before deleting pending.json.
            DemoJson.Save(Path.Combine(folder, "pending.json"), second);
            journal.Prepare("second", Request); Assert(journal.Pending is null && created == 2, "Completion crash window does not rerun or recreate request");
            File.AppendAllText(first.Request, " "); Reject(() => journal.IsCompleted(first), "Changed request hash cannot skip or resume recovery");
        }
        finally
        {
            var absolute = Path.GetFullPath(folder); var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!absolute.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Test cleanup path escaped temp root");
            Directory.Delete(absolute, true);
        }
        using (var cancel = new CancellationTokenSource(30))
        {
            var watch = Stopwatch.StartNew(); bool cancelled = false;
            try { await DemoEnvironment.Wait(() => Task.FromResult(false), "cancelled wait", 60, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled && watch.Elapsed < TimeSpan.FromSeconds(2), "Cancellation interrupts a long wait promptly");
        }
        bool propagated = false;
        try { await DemoEnvironment.Wait(() => throw new DemoAssertionException("oracle violation"), "must not swallow oracle", 1); } catch (DemoAssertionException) { propagated = true; }
        Assert(propagated, "Assertion failure is not swallowed into a timeout");
        Console.WriteLine($"Demo regression checks: {checks} passed."); return checks;
    }
}
