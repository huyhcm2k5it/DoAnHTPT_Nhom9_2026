using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using De6.Contracts;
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

        DemoEvidence.RequireExpiredSeats(baseline, Board(index: 2, version: 2), result, 2);
        Assert(true, "A proven expiry exposes AVAILABLE only at its exact published index and cleared binding");
        Reject(() => DemoEvidence.RequireExpiredSeats(baseline, baseline, result, 2), "A seed AVAILABLE board is not proof of an expired HOLD");
        Reject(() => DemoEvidence.RequireExpiredSeats(baseline, Board(index: 2, version: 1), result, 2), "Expiry cannot hide an old seat version behind a new applied index");
        Reject(() => DemoEvidence.RequireExpiredSeats(baseline, Board(index: 2, version: 2, owner: "C"), result, 2), "Expired AVAILABLE must clear the owner binding");
        Reject(() => DemoEvidence.RequireExpiredSeats(baseline, Board(index: 2, version: 2), result, 3), "An unrelated later event index is not the original HOLD expiry");
        var changedOtherSeat = JsonNode.Parse(Board(index: 2, version: 2).GetRawText())!;
        var other = changedOtherSeat["seats"]![1]!;
        other["status"] = "HELD"; other["ownerId"] = "B";
        other["reservationId"] = Guid.NewGuid().ToString("N"); other["versionIndex"] = 2;
        Reject(() => DemoEvidence.RequireExpiredSeats(baseline, JsonSerializer.SerializeToElement(changedOtherSeat), result, 2),
            "Valid expiry of one seat cannot conceal an unrelated change to the other nine seats");

        var originalRequest = Guid.NewGuid(); var expiryRequest = Guid.NewGuid();
        var created = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);
        var held = new ReservationData(reservation, 1, 1, "C", ReservationStatus.Held, created, 1)
            { ExpiresAtUtc = created + HoldPolicy.Duration, ExpiryRequestId = expiryRequest };
        var holdCommand = new CommandData(BookingAction.Hold, 1, 1, null);
        var holdValue = new BookingEvent(2, dataset, 1, 1, 3, Guid.NewGuid(), CanonicalProtocol.ComputeSeedHashHex(dataset),
            originalRequest, "C", BookingCanonical.CommandHash(dataset, "C", holdCommand), holdCommand, 0,
            new(DecisionKind.HeldCreated, new(1, 1, SeatStatus.Held, reservation, "C", 1), held, null),
            new(ResultCodes.OkHeld, 1, 1, reservation, null)) { Origin = "CLIENT", DecisionUtc = created };
        var holdEntry = BookingEventCodec.Encode(holdValue);
        var expireCommand = new CommandData(BookingAction.Expire, 1, 1, reservation)
            { ExpectedExpiresAtUtc = held.ExpiresAtUtc };
        var expiryValue = new BookingEvent(2, dataset, 2, 1, 3, Guid.NewGuid(), Convert.ToHexStringLower(holdEntry.EventHash.Span),
            expiryRequest, "C", BookingCanonical.CommandHash(dataset, "C", expireCommand), expireCommand, 1,
            new(DecisionKind.HoldExpired, new(1, 1, SeatStatus.Available, null, null, 2),
                held with { Status = ReservationStatus.Expired, UpdatedIndex = 2 }, null),
            new(ResultCodes.OkExpired, 1, 1, reservation, null)) { Origin = "SYSTEM", DecisionUtc = held.ExpiresAtUtc };
        JsonElement SqlEvidence(BookingEvent[] history, bool audited = true, bool badHash = false, bool badResult = false)
        {
            var entries = history.Select(BookingEventCodec.Encode).ToArray();
            return DemoJson.Element(new
            {
                audit = new { matchesHistory = audited },
                events = entries.Select(entry => new Dictionary<string, object?>
                {
                    ["LogIndex"] = entry.LogIndex, ["Epoch"] = entry.Epoch, ["WriterId"] = entry.WriterId,
                    ["RequestId"] = history.Single(value => value.EventId == entry.EventId).RequestId,
                    ["EventId"] = entry.EventId, ["PayloadBytes"] = entry.PayloadBytes.ToArray(),
                    ["EventHash"] = badHash ? new string('0', 64) : Convert.ToHexString(entry.EventHash.Span)
                }).ToArray(),
                results = entries.Select(entry => new Dictionary<string, object?>
                {
                    ["RequestId"] = history.Single(value => value.EventId == entry.EventId).RequestId,
                    ["LogIndex"] = entry.LogIndex,
                    ["ResultPayloadBytes"] = badResult
                        ? BookingCanonical.ResultBytes(new(ResultCodes.AlreadySold, 1, 1, null, null))
                        : entry.ResultPayload.ToArray()
                }).ToArray()
            });
        }
        Assert(DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue]), dataset, originalRequest) is null,
            "An immutable original HOLD alone does not invent an expiry");
        Assert(DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue]), dataset, originalRequest)?.RequestId == expiryRequest,
            "The exact durable SYSTEM expiry identity is accepted after the original HOLD");
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue]), Guid.NewGuid(), originalRequest),
            "Foreign dataset bytes cannot prove this scenario expired");
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue], audited: false), dataset, originalRequest),
            "A false SQL oracle cannot be hidden by matching expiry identifiers");
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue], badHash: true), dataset, originalRequest),
            "Changed event hash invalidates expiry evidence");
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue], badResult: true), dataset, originalRequest),
            "Result bytes must match the immutable canonical event");
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue with { RequestId = Guid.NewGuid() }]), dataset, originalRequest),
            "A different request ID cannot replace the persisted expiry ID");
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, expiryValue with { DecisionUtc = held.ExpiresAtUtc!.Value.AddTicks(-1) }]), dataset, originalRequest),
            "Early expiry cannot pass because its ID and result code look correct");
        var cancelCommand = new CommandData(BookingAction.Cancel, 1, 1, reservation);
        var cancelUnderExpiryId = expiryValue with
        {
            Origin = "CLIENT", CommandData = cancelCommand,
            CommandHash = BookingCanonical.CommandHash(dataset, "C", cancelCommand),
            Decision = new(DecisionKind.HoldCancelled, new(1, 1, SeatStatus.Available, null, null, 2),
                held with { Status = ReservationStatus.Cancelled, UpdatedIndex = 2 }, null),
            Result = new(ResultCodes.OkCancelled, 1, 1, reservation, null)
        };
        Reject(() => DemoEvidence.RequireSingleHoldWithOptionalExpiry(SqlEvidence([holdValue, cancelUnderExpiryId]), dataset, originalRequest),
            "A valid public CANCEL under the stored expiry ID is not a SYSTEM expiry");
        var correlation = Guid.NewGuid();
        Reject(() => DemoEvidence.RequireReadObserved(DemoJson.Element(new { events = Array.Empty<object>() }), correlation), "Timeout before Host observes read is not a passing safety test");
        DemoEvidence.RequireReadObserved(DemoJson.Element(new { events = new[] { new { category = "demo_observation", point = "ReadSeats", correlationId = correlation } } }), correlation);
        Assert(true, "Read timeout bound to the actual Host correlation");

        var folder = Path.Combine(Path.GetTempPath(), "de6-demo-regression-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            var journal = new DemoRecoveryJournal(folder); int requestsCreated = 0;
            object Request() { requestsCreated++; return new { runId = Guid.NewGuid(), kind = "Rejoin" }; }
            var first = journal.Prepare("first", Request); journal.Complete(first);
            var second = journal.Prepare("second", Request);
            var checkpoint = second.Request + ".checkpoint.json"; File.WriteAllText(checkpoint, "original-checkpoint");
            var pendingBytes = File.ReadAllBytes(Path.Combine(folder, "pending.json"));
            var replayFirst = journal.Prepare("first", () => throw new Exception("Completed request was recreated"));
            Assert(journal.IsCompleted(replayFirst) && requestsCreated == 2, "Completed first substep skips execution and factory");
            Assert(journal.Pending == second, "Skipping first substep preserves second pending request");
            Reject(() => journal.Prepare("third", Request), "Cannot overwrite a pending recovery with a new key");
            Assert(pendingBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "pending.json"))), "Rejected recovery leaves pending bytes intact");
            var resumed = journal.Prepare("second", () => throw new Exception("Pending RunId replaced"));
            Assert(resumed == second && File.ReadAllText(checkpoint) == "original-checkpoint", "Resume keeps path, RunId, hash and checkpoint");
            Reject(() => journal.ClearExpectedRejection(), "An interrupted Rejoin must not be cleared as an expected rejection");
            journal.Complete(second); Assert(journal.Pending is null, "Only successful completion clears matching pending");
            // Crash after writing completed.json but before deleting pending.json.
            DemoJson.Save(Path.Combine(folder, "pending.json"), second);
            journal.Prepare("second", Request); Assert(journal.Pending is null && requestsCreated == 2, "Completion crash window does not rerun or recreate request");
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
        DemoEnvironment.RequireHostRunning(DemoJson.Element(new { hostAlive = true, hostExitCode = (int?)null }), 2);
        Assert(true, "A running Host may still be completing bounded SQL startup");
        bool startupFailure = false;
        try { DemoEnvironment.RequireHostRunning(DemoJson.Element(new { hostAlive = false, hostExitCode = 1 }), 2); }
        catch (InvalidOperationException e) { startupFailure = e.Message.Contains("S2 Host exited") && e.Message.Contains("exit 1") && e.Message.Contains("SQL"); }
        Assert(startupFailure, "A crashed Host is diagnosed immediately with node/exit code instead of a generic TLS timeout");
        Console.WriteLine($"Demo regression checks: {checks} passed."); return checks;
    }
}
