using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using De6.Demo;

if (!args.Contains("--approve-primary")) { Console.Error.WriteLine("Pass --approve-primary to test NEW isolated local profiles."); return 2; }
string Option(string name, string fallback)
{
    int index = Array.IndexOf(args, name);
    if (index < 0) return fallback;
    if (index + 1 >= args.Length || args[index + 1].StartsWith("--")) throw new ArgumentException("Missing value for " + name);
    return args[index + 1];
}
var repo = Path.GetFullPath(Option("--repository", Directory.GetCurrentDirectory()));
if (!File.Exists(Path.Combine(repo, "DoAnHTPT_Nhom9_2026.sln"))) throw new ArgumentException("Repository solution not found: " + repo);
var root = Path.GetFullPath(Option("--evidence", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChatGPT", "Phân tán", "LocalDemo")));
if (args.Contains("--benchmark")) return await BenchmarkLiveCase.Run(repo, root);
if (args.Contains("--hold-failover") && args.Contains("--booking-races")) { Console.Error.WriteLine("Choose one regression mode per run."); return 2; }
if (args.Contains("--hold-failover")) return await LiveHoldFailoverCase.RunRepository(repo, root);
if (args.Contains("--booking-races")) return await LiveBookingRacesCase.RunRepository(repo, root);
int pauseIndex = Array.IndexOf(args, "--pause-seconds");
int longPause = pauseIndex >= 0 && pauseIndex + 1 < args.Length ? int.Parse(args[pauseIndex + 1]) : 65;
if (longPause < 2 || longPause > 180) throw new ArgumentOutOfRangeException(nameof(longPause));
var results = new List<object>(); int failed = 0;
void Assert(bool ok, string message) { if (!ok) throw new Exception(message); Console.WriteLine("PASS " + message); }
async Task Run(string name, string caseId, Func<DemoEnvironment, DemoScenario, Task> test, DemoScenarioOptions? options = null)
{
    if(args.Contains("--timeout-regression-only") && caseId!="T10") return;
    DemoEnvironment.EnsurePortsFree(); var profile = await DemoProfile.CreateAsync(repo, root);
    await using var environment = new DemoEnvironment(profile);
    await using var scenario = new DemoScenario(environment, caseId, options);
    Console.WriteLine("REGRESSION " + name + " PROFILE " + profile.ProfileId);
    try
    {
        await environment.Start(); await test(environment, scenario);
        results.Add(new { name, verdict = "PASS", profile = profile.ProfileId, evidence = scenario.Folder });
    }
    catch (Exception e)
    {
        failed++; Console.Error.WriteLine(name + ": " + e);
        results.Add(new { name, verdict = "FAIL", profile = profile.ProfileId, evidence = scenario.Folder, error = e.ToString() });
    }
    finally { await scenario.DisposeAsync(); await environment.Stop(); scenario.MarkCleanup("STOPPED_VERIFIED"); }
}
async Task Complete(DemoScenario scenario)
{ while (scenario.NextStep < scenario.Steps.Count) await scenario.Advance(true); Assert(scenario.Verdict == "PASS", "Scenario finishes only after all assertions"); }
async Task Paused(DemoEnvironment environment, DemoScenario scenario, int seconds)
{
    await scenario.Advance(true); await scenario.Advance(); var request = scenario.RequestId;
    var beforePause = await environment.Rpc.Agent(3, new { type = "SQL" });
    string originalResultBytes = beforePause.GetProperty("results").EnumerateArray()
        .Single(r => r.GetProperty("RequestId").GetGuid() == request).GetProperty("ResultPayloadBytes").GetString()!;
    Console.WriteLine("PAUSE " + seconds + " seconds; original RequestId " + request);
    await Task.Delay(TimeSpan.FromSeconds(seconds)); await Complete(scenario);
    Assert(scenario.RequestId == request, "Pause keeps original RequestId");
    Assert(File.Exists(Path.Combine(scenario.Folder, "original-mutation-unknown.json")), "Timed-out transport is recorded UNKNOWN");
    var sql = await environment.Rpc.Agent(3, new { type = "SQL" });
    var events = sql.GetProperty("events").EnumerateArray().ToArray();
    var durableResults = sql.GetProperty("results").EnumerateArray().ToArray();
    Assert(events.Count(e => e.GetProperty("RequestId").GetGuid() == request) == 1 &&
        durableResults.Count(e => e.GetProperty("RequestId").GetGuid() == request) == 1,
        "Pause/recovery did not duplicate the original HOLD event or result");
    // A 65-second pause exceeds the V13 hold lifetime. A later internal EXPIRE is
    // legitimate new work, never a duplicate HOLD; validate its stored identity.
    DemoEvidence.RequireSingleHoldWithOptionalExpiry(sql, environment.Profile.DatasetId, request);
    Assert(durableResults.Single(r => r.GetProperty("RequestId").GetGuid() == request)
        .GetProperty("ResultPayloadBytes").GetString() == originalResultBytes,
        "Original HOLD result bytes remain unchanged even after expiry");
}
async Task<Task> PauseSecondRecovery(DemoEnvironment environment, DemoScenario scenario)
{
    while (scenario.NextStep < scenario.Steps.Count - 1) await scenario.Advance(true);
    await environment.Rpc.Arm(2, scenario.RunId, "AfterRecoveryStage", mode: "Pause");
    scenario.Steps.Insert(scenario.NextStep, new DemoStep("Explicit recovery journal regression",
        "Two separately journaled Rejoins, outside the scenario final audit", async () =>
        {
            await environment.Recover("final-audit-s1", "Rejoin", 3, 1, token: scenario.Cancellation);
            await environment.Recover("final-audit-s2", "Rejoin", 3, 2, token: scenario.Cancellation);
        }));
    var running = scenario.Advance();
    await DemoEnvironment.Wait(async () =>
    {
        var hooks = await environment.Rpc.Admin(2, new { type = "ADMIN_DEMO_STATUS", runId = scenario.RunId });
        return hooks.GetProperty("rules").EnumerateArray().Any(r => r.GetProperty("rule").GetProperty("point").GetString() == "AfterRecoveryStage" && r.GetProperty("hits").GetInt64() > 0);
    }, "Second final recovery staged and paused");
    return running;
}
string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

await Run("T29 pause exceeds original transport deadline", "T29", (e, s) => Paused(e, s, longPause), new(Math.Min(60, longPause - 1)));
// Allow TLS/login to reach the armed hook even on a busy laptop. The intentional
// pause still exceeds the entire request deadline; UNKNOWN and unchanged identity remain mandatory.
await Run("T10 timeout does not enqueue a new identity", "T10", (e, s) => Paused(e, s, 12), new(10));
await Run("Resume exact second Rejoin after first completed", "T29", async (environment, scenario) =>
{
    var running = await PauseSecondRecovery(environment, scenario);
    var recovery = Path.Combine(environment.Profile.Root, "recovery"); var journal = new DemoRecoveryJournal(recovery);
    var pending = journal.Pending ?? throw new Exception("Pending request missing");
    Assert(pending.Key == "final-audit-s2", "Failure is in second Rejoin");
    var firstHistory = Path.Combine(recovery, "final-audit-s1.json.histories.json");
    var firstModified = File.GetLastWriteTimeUtc(firstHistory); var requestHash = Hash(pending.Request); var checkpointHash = Hash(pending.Request + ".checkpoint.json");
    DemoJson.Save(Path.Combine(scenario.Folder, "pending-before-interruption.json"), pending);
    DemoEnvironment.Check(await environment.Rpc.Agent(2, new { type = "CRASH_HOST" }));
    try { await running; throw new Exception("Expected interrupted recovery"); } catch (DemoRecoveryException) { }
    Assert(scenario.Verdict == "BLOCKED" && scenario.CanResumeRecovery, "Interrupted recovery remains resumable and closed");
    DemoEnvironment.Check(await environment.Rpc.Agent(2, new { type = "START_HOST" }));
    await DemoEnvironment.Wait(async () => { await environment.Rpc.Status(2); return true; }, "Returning Host TLS");
    await scenario.ResumeRecovery(false);
    await Complete(scenario);
    Assert(scenario.Verdict == "PASS", "Resume finishes remaining assertions");
    Assert(firstModified == File.GetLastWriteTimeUtc(firstHistory), "Completed first Rejoin was not re-frozen or re-executed");
    Assert(requestHash == Hash(pending.Request) && checkpointHash == Hash(pending.Request + ".checkpoint.json"), "Second request and checkpoint bytes unchanged across resume");
    Assert(journal.Pending is null && journal.IsCompleted(pending), "Only the original second RunId is completed");
});
await Run("Cancel recovery process and stop owned cluster", "T29", async (environment, scenario) =>
{
    var running = await PauseSecondRecovery(environment, scenario);
    var journal = new DemoRecoveryJournal(Path.Combine(environment.Profile.Root, "recovery"));
    var pending = journal.Pending ?? throw new Exception("Pending request missing");
    var originalRequest = Hash(pending.Request); var checkpoint = Hash(pending.Request + ".checkpoint.json");
    var watch = Stopwatch.StartNew(); scenario.CancelActiveStep();
    try { await running; throw new Exception("Cancellation did not interrupt recovery"); } catch (OperationCanceledException) { }
    await scenario.DisposeAsync(); await environment.Stop();
    Assert(watch.Elapsed < TimeSpan.FromSeconds(10), "Cancel and cleanup complete within ten seconds");
    Assert(scenario.Verdict == "BLOCKED" && !environment.IsRunning, "Cancelled scenario never reports PASS");
    Assert(journal.Pending == pending && Hash(pending.Request) == originalRequest && Hash(pending.Request + ".checkpoint.json") == checkpoint, "Cancellation preserves recovery identity/checkpoint");
    DemoEnvironment.EnsurePortsFree(); Assert(true, "No demo listeners remain after cancellation");
});
var report = Path.Combine(root, "four-fix-regressions-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".json");
DemoJson.Save(report, new { mode = "LOCAL", pauseSeconds = longPause, results }); Console.WriteLine("REGRESSION REPORT " + report);
return failed == 0 ? 0 : 1;
