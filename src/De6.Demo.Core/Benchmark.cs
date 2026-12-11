using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using De6.Contracts;
namespace De6.Demo;

public sealed record BenchmarkJob(Guid RunId, int NodeId, string Workload, int Requests)
{
    public void Validate()
    {
        if (RunId == Guid.Empty || NodeId is < 1 or > 3 || Workload is not ("ReadSeats" or "SeatRace") ||
            Requests is < 1 or > 500 || Workload == "SeatRace" && Requests != 1)
            throw new InvalidDataException("Invalid bounded benchmark job.");
    }
}
public sealed record BenchmarkSample(int Number, Guid? RequestId, double OffsetMs, double ElapsedMs,
    string Outcome, string? BusinessCode = null, Guid? ReservationId = null);
public sealed record BenchmarkState(Guid RunId, Guid DatasetId, int NodeId, string Workload, int Planned,
    string Phase, double ElapsedMs, BenchmarkSample[] Samples, string? Error = null);
public sealed record BenchmarkStatistics(int Count, double? MedianMs, double? P95Ms, double? MaxMs,
    int Completed, int BusinessRejected, int Unknown, int Errors);
public static class BenchmarkMath
{
    public static BenchmarkStatistics Summarize(IEnumerable<BenchmarkSample> samples)
    {
        var all = samples.ToArray();
        if (all.Any(s => !double.IsFinite(s.ElapsedMs) || s.ElapsedMs < 0))
            throw new InvalidDataException("Invalid timing sample.");
        var sorted = all.Select(s => s.ElapsedMs).Order().ToArray();
        double? median = sorted.Length == 0 ? null : sorted.Length % 2 == 0 ?
            (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2 : sorted[sorted.Length / 2];
        return new(all.Length, median, sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * .95) - 1],
            sorted.Length == 0 ? null : sorted[^1],
            all.Count(s => s.Outcome is "READ_OK" or "FINAL"),
            all.Count(s => s.Outcome == "FINAL" && s.BusinessCode != ResultCodes.OkHeld),
            all.Count(s => s.Outcome == "UNKNOWN"),
            all.Count(s => s.Outcome is not ("READ_OK" or "FINAL" or "UNKNOWN")));
    }
}
public static class BenchmarkFiles
{
    public static string Folder(DemoProfile p, Guid run) => Path.Combine(p.Root, "benchmarks", run.ToString("N"));
    public static string WorkerFolder(DemoProfile p, Guid run, int node) => Path.Combine(Folder(p, run), "workers", "s" + node);
    // Windows can briefly deny opens/replaces while a previous file handle is closing.
    // Retry only filesystem operations, bounded to one second; never retry business commands.
    private static T FileOperation<T>(Func<T> action)
    {
        for (int attempt=0;;attempt++)
        {
            try {return action();}
            catch (Exception ex) when (attempt<200 && ex is not InvalidDataException && (ex is IOException or UnauthorizedAccessException))
            {Thread.Sleep(5);}
        }
    }
    public static BenchmarkState ReadState(string path) => FileOperation(() =>
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<BenchmarkState>(input, DemoJson.Options)
            ?? throw new InvalidDataException("Missing benchmark state.");
    });
    public static void Save(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, DemoJson.Options), new UTF8Encoding(false));
        try
        {
            FileOperation(() =>
            {
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return true;
            });
        }
        finally
        {
            try {if(File.Exists(temporary)) File.Delete(temporary);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
public sealed class BenchmarkRun(DemoProfile profile, string workload, int clients, int requests)
{
    public Guid RunId { get; } = Guid.NewGuid();
    public string Folder => BenchmarkFiles.Folder(profile, RunId);
    public string Phase { get; private set; } = "PREPARING";
    public string? Error { get; private set; }
    public bool AuditVerified { get; private set; }
    public BenchmarkState[] States { get; private set; } = [];
    public double ObservationMs { get; private set; }
    private readonly List<int> started = [];
    private readonly DemoRpc rpc = new(profile);
    public async Task Run(IProgress<BenchmarkRun>? progress, CancellationToken token)
    {
        if (profile.Mode is not ("LAN" or "LOCAL") || clients is not (1 or 3) ||
            workload == "SeatRace" && clients != 3) throw new InvalidDataException("Benchmark requires an owned three-server case.");
        new BenchmarkJob(RunId, 1, workload, requests).Validate();
        Directory.CreateDirectory(Folder);
        var ids = Enumerable.Range(1, clients).ToArray();
        var watch = new Stopwatch();
        try
        {
            var statuses = await Task.WhenAll(profile.Nodes.Select(n => rpc.Status(n.Id, token)));
            if (!statuses.All(s => s.GetProperty("sqlHealthy").GetBoolean()) ||
                statuses.Count(s => s.GetProperty("role").GetString() == "PRIMARYREADY") != 1 ||
                statuses.Count(s => s.GetProperty("role").GetString() == "BACKUPREADY") != 2 ||
                statuses.Select(s => s.GetProperty("acceptedLeaderId").GetInt32()).Distinct().Count() != 1)
                throw new InvalidOperationException("Three healthy serving Hosts are required.");
            var baseline = await Sql(token);
            // An isolated seed prevents external activity, expiry and leftovers contaminating this run.
            RequireSeed(baseline);
            BenchmarkFiles.Save(Path.Combine(Folder, "sql-before.json"), baseline);
            foreach (int id in ids) started.Add(id); // Include ambiguous start replies in verified cleanup.
            await Task.WhenAll(ids.Select(async id => DemoEnvironment.Check(await rpc.Agent(id,
                new { type = "BENCHMARK_PREPARE", job = new BenchmarkJob(RunId, id, workload, requests) }, token))));
            var ready = Stopwatch.StartNew();
            while (true)
            {
                States = await ReadStates(ids, token);
                Save(); progress?.Report(this);
                if (States.Any(s => s.Phase is "BLOCKED" or "CANCELLED")) throw new IOException("Worker warmup: "+string.Join("; ",States.Where(s=>s.Phase is "BLOCKED" or "CANCELLED").Select(s=>"C"+s.NodeId+": "+s.Error)));
                if (States.All(s => s.Phase == "READY")) break;
                if (ready.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException("Benchmark workers did not become READY.");
                await Task.Delay(250, token);
            }
            Phase = "RUNNING"; watch.Start();
            await Task.WhenAll(ids.Select(async id => DemoEnvironment.Check(await rpc.Agent(id,
                new { type = "BENCHMARK_GO", runId = RunId }, token))));
            while (true)
            {
                States = await ReadStates(ids, token);
                ObservationMs = watch.Elapsed.TotalMilliseconds;
                Save(); progress?.Report(this);
                if (States.Any(s => s.Phase is "BLOCKED" or "CANCELLED")) throw new IOException("A worker stopped; inspect per-counter evidence.");
                if (States.All(s => s.Phase == "DONE")) break;
                if (watch.Elapsed > TimeSpan.FromMinutes(5)) throw new TimeoutException("Benchmark exceeded five minutes.");
                await Task.Delay(250, token);
            }
            watch.Stop(); ObservationMs = watch.Elapsed.TotalMilliseconds;
            Phase = "VERIFYING"; Save(); progress?.Report(this);
            if (States.Any(s => s.Samples.Length != requests)) throw new DemoAssertionException("Missing timing samples.");
            JsonElement[] after = [];
            await DemoEnvironment.Wait(async () =>
            {
                after = await Sql(token); BenchmarkFiles.Save(Path.Combine(Folder, "sql-after.json"), after);
                return RequireConverged(after);
            }, "Benchmark replicas converge without repair", 40, token);
            if (workload == "ReadSeats") RequireSeed(after);
            else RequireRace(after);
            AuditVerified = true;
            Phase = "COMPLETED"; // Completion and correctness, never a performance PASS.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Phase = "CANCELLED"; Error = "Stopped by operator; partial evidence retained."; }
        catch (Exception ex) { Phase = ex is DemoAssertionException ? "FAIL" : "BLOCKED"; Error = ex.Message; }
        finally
        {
            if (watch.IsRunning) { watch.Stop(); ObservationMs = watch.Elapsed.TotalMilliseconds; }
            var failures = new List<string>();
            foreach (int id in started)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    DemoEnvironment.Check(await rpc.Agent(id, new { type = "BENCHMARK_STOP", runId = RunId }, timeout.Token));
                }
                catch (Exception ex) { failures.Add("S" + id + ": " + ex.Message); }
            }
            // Fetch final partial samples after cooperative cancellation, without changing the verdict.
            try { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)); States = await ReadStates(ids, timeout.Token); }
            catch (Exception) { }
            if (failures.Count > 0) { Phase = "BLOCKED"; Error = Error + " | Worker cleanup unverified: " + string.Join("; ", failures); }
            Save(); progress?.Report(this);
        }
    }
    private async Task<BenchmarkState[]> ReadStates(int[] ids, CancellationToken token) =>
        await Task.WhenAll(ids.Select(async id =>
        {
            var reply = await rpc.Agent(id, new { type = "BENCHMARK_STATUS", runId = RunId }, token); DemoEnvironment.Check(reply);
            var state = reply.GetProperty("state").Deserialize<BenchmarkState>(DemoJson.Options)!;
            if (state.RunId != RunId || state.DatasetId != profile.DatasetId || state.NodeId != id ||
                state.Workload != workload || state.Planned != requests)
                throw new InvalidDataException("Benchmark response belongs to another run.");
            if (!reply.GetProperty("workerAlive").GetBoolean() && state.Phase is not ("DONE" or "CANCELLED" or "BLOCKED"))
                throw new IOException("Benchmark worker exited before writing its final result.");
            return state;
        }));
    private async Task<JsonElement[]> Sql(CancellationToken token) =>
        await Task.WhenAll(profile.Nodes.Select(async n =>
        { var s = await rpc.Agent(n.Id, new { type = "SQL" }, token); DemoEnvironment.Check(s);
            if(s.GetProperty("nodeId").GetInt32()!=n.Id || s.GetProperty("state")[0].GetProperty("DatasetId").GetGuid()!=profile.DatasetId)
                throw new DemoAssertionException("SQL evidence identity differs from benchmark.");
            return s; }));
    public static bool RequireConverged(JsonElement[] rows)
    {
        if (rows.Length != 3 || rows.Select(s => s.GetProperty("nodeId").GetInt32()).Distinct().Count() != 3)
            throw new DemoAssertionException("Missing SQL node evidence.");
        var audits = rows.Select(s => s.GetProperty("audit")).ToArray();
        if (audits.Any(a => !a.GetProperty("matchesHistory").GetBoolean()))
            throw new DemoAssertionException("SQL does not match its recorded history.");
        foreach (var group in audits.GroupBy(a => a.GetProperty("localAppliedIndex").GetInt64()))
            if (group.Select(a => a.GetProperty("headHash").GetString()).Distinct().Count() != 1 ||
                group.Select(a => a.GetProperty("digest").GetString()).Distinct().Count() != 1)
                throw new DemoAssertionException("Replicas diverge at the same index.");
        return audits.Select(a => a.GetProperty("localAppliedIndex").GetInt64()).Distinct().Count() == 1;
    }
    private static void RequireSeed(JsonElement[] rows)
    {
        if (!RequireConverged(rows) || rows.Any(s => s.GetProperty("events").GetArrayLength() != 0 || s.GetProperty("results").GetArrayLength() != 0 ||
            s.GetProperty("tickets").GetArrayLength() != 0 || s.GetProperty("reservations").GetArrayLength() != 0 ||
            s.GetProperty("seats").GetArrayLength() != 10 ||
            s.GetProperty("seats").EnumerateArray().Any(x => x.GetProperty("Status").GetString() != "AVAILABLE")))
            throw new DemoAssertionException("Use a new benchmark case with ten empty seats.");
    }
    private void RequireRace(JsonElement[] rows)
    {
        var samples = States.SelectMany(s => s.Samples).ToArray();
        if (samples.Length != 3 || samples.Any(s => s.RequestId is null || s.RequestId == Guid.Empty) ||
            samples.Select(s => s.RequestId).Distinct().Count() != 3 || samples.Count(s => s.Outcome == "FINAL" && s.BusinessCode == ResultCodes.OkHeld) != 1 ||
            samples.Count(s => s.Outcome == "FINAL" && s.BusinessCode == ResultCodes.SeatBusy) != 2)
            throw new DemoAssertionException("Race requires exactly one OK_HELD and two SEAT_BUSY.");
        var winner = States.Single(s => s.Samples.Single().BusinessCode == ResultCodes.OkHeld);
        foreach (var row in rows)
        {
            // Expiry is legitimate after 60 seconds, but cannot mask missing/duplicate race results.
            foreach (var sample in samples)
            {
                var found = row.GetProperty("results").EnumerateArray().Where(x => x.GetProperty("RequestId").GetGuid() == sample.RequestId).ToArray();
                if (found.Length != 1 || row.GetProperty("events").EnumerateArray().Count(x => x.GetProperty("RequestId").GetGuid() == sample.RequestId) != 1) throw new DemoAssertionException("Race request is missing or duplicated in SQL.");
                using var result = JsonDocument.Parse(Convert.FromBase64String(found[0].GetProperty("ResultPayloadBytes").GetString()!));
                var business = CanonicalProtocol.DeserializeBusinessResult(JsonSerializer.SerializeToUtf8Bytes(result.RootElement));
                if (business.Code != sample.BusinessCode || business.ReservationId != sample.ReservationId || business.TicketId is not null || business.TripId != 1 || business.SeatNo != 1)
                    throw new DemoAssertionException("Wire result differs from durable SQL result.");
            }
            if (row.GetProperty("results").GetArrayLength() != row.GetProperty("events").GetArrayLength() ||
                row.GetProperty("tickets").GetArrayLength() != 0 || row.GetProperty("reservations").GetArrayLength() != 1)
                throw new DemoAssertionException("Race produced unexpected tickets/reservations.");
            var reservation = row.GetProperty("reservations")[0];
            string status = reservation.GetProperty("Status").GetString()!;
            if (status is not ("HELD" or "EXPIRED")) throw new DemoAssertionException("Unexpected reservation transition during race.");
            var extra = row.GetProperty("events").EnumerateArray().Where(e => !samples.Any(s => s.RequestId == e.GetProperty("RequestId").GetGuid())).ToArray();
            if (extra.Length > 1 || (status == "HELD" && extra.Length != 0) || (status == "EXPIRED" && extra.Length != 1))
                throw new DemoAssertionException("Unexpected events during race.");
            if (extra.Length == 1 && extra[0].GetProperty("RequestId").GetGuid() != reservation.GetProperty("ExpiryRequestId").GetGuid())
                throw new DemoAssertionException("Extra event is not the winner's expiry.");
            if (reservation.GetProperty("ReservationId").GetGuid() != winner.Samples[0].ReservationId ||
                reservation.GetProperty("TripId").GetInt32() != 1 || reservation.GetProperty("SeatNo").GetInt32() != 1 ||
                reservation.GetProperty("OwnerId").GetString() != ((char)('A' + winner.NodeId - 1)).ToString())
                throw new DemoAssertionException("Winning owner/reservation differs.");
        }
    }
    public void Save()
    {
        var all = States.SelectMany(s => s.Samples).ToArray();
        var summary = BenchmarkMath.Summarize(all);
        JsonElement? manifest = File.Exists(Path.Combine(profile.Root, "source-manifest.json")) ?
            DemoJson.Read<JsonElement>(Path.Combine(profile.Root, "source-manifest.json")) : null;
        var report = new { RunId, profile.DatasetId, profile.ProfileId, profile.Mode, workload, clients, requests,
            Phase, Error, AuditVerified, ObservationMs,
            throughputObserved = ObservationMs > 0 ? all.Length * 1000 / ObservationMs : (double?)null,
            summary, states = States,
            sourceSha256 = manifest?.GetProperty("sourceSha256").GetString(),
            nodes = profile.Nodes.Select(n => new { n.Id, n.Host, n.ClientPort }),
            measurement = "Stopwatch per worker, SDK + TCP/TLS; one warmup read per client excluded. Per-call latency includes SDK routing/reconnect if it occurs, excludes SQL setup, final audit and UI refresh. Aggregate observed throughput includes GO delivery and polling. Not a performance PASS. SeatRace measures one three-way attempt, not sustained load.",
            exportedUtc = DateTimeOffset.UtcNow };
        BenchmarkFiles.Save(Path.Combine(Folder, "report.json"), report);
        var csv = new StringBuilder("node,number,requestId,offsetMs,elapsedMs,outcome,businessCode\n");
        foreach (var state in States)
            foreach (var s in state.Samples) csv.AppendLine(string.Join(",", state.NodeId, s.Number, s.RequestId,
                s.OffsetMs.ToString("F3", CultureInfo.InvariantCulture), s.ElapsedMs.ToString("F3", CultureInfo.InvariantCulture), s.Outcome, s.BusinessCode));
        File.WriteAllText(Path.Combine(Folder, "samples.csv"), csv.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(Folder, "report.html"), "<!doctype html><meta charset='utf-8'><title>DE6 Benchmark</title><style>body{font:16px Segoe UI;max-width:1000px;margin:40px auto}pre{white-space:pre-wrap}</style><h1>DE6 · Hiệu năng</h1><pre>" +
            WebUtility.HtmlEncode(JsonSerializer.Serialize(report, DemoJson.Options)) + "</pre>", new UTF8Encoding(false));
    }
}
