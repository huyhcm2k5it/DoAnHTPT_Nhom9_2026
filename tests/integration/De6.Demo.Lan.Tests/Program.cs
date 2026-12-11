using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using De6.Contracts;
using De6.Demo;
using Microsoft.Data.SqlClient;

if (args.Length == 3 && args[0] == "--connection-limits")
    return await ConnectionLimitCase.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
if (!args.Contains("--approve-primary")) { Console.Error.WriteLine("Requires --approve-primary for NEW isolated test databases."); return 2; }
string Option(string key, string fallback) { int i = Array.IndexOf(args, key); return i < 0 ? fallback : args[i + 1]; }
var repository = Path.GetFullPath(Option("--repository", Directory.GetCurrentDirectory()));
var output = Path.GetFullPath(Option("--evidence", Path.Combine(DemoLan.EvidenceRoot, "verification")));
var selectedCase = Option("--case", "");
if (selectedCase.Length > 0 && !DemoScenario.CaseIds.Contains(selectedCase)) { Console.Error.WriteLine("Unknown scenario ID."); return 2; }
var endpoints = Enumerable.Range(1, 3).Select(i => new NodeEndpoint(i, "127.0.0." + (20 + i), 19001, 19100)).ToArray();
var session = DemoLan.Export(repository, output, endpoints, 19200);
var results = new List<object>(); var agents = new List<DemoProcess>(); int checks = 0; bool failed = false;
bool lastCaseStopVerified = false;
void Assert(bool ok, string message) { if (!ok) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
async Task<bool> DatabaseExists(string name)
{
    await using var sql = new SqlConnection(DemoProfile.Connection(session.SqlServer, "master")); await sql.OpenAsync();
    using var command = new SqlCommand("SELECT DB_ID(@name)", sql); command.Parameters.AddWithValue("@name", name); return await command.ExecuteScalarAsync() != DBNull.Value;
}
try
{
    foreach (var node in session.Nodes)
    {
        Assert(!await DatabaseExists(node.Database), "Export did not create SQL S" + node.Id);
        var source = Path.Combine(Directory.GetParent(session.Root)!.FullName, "S" + node.Id);
        var remote = Path.Combine(Directory.GetParent(session.Root)!.FullName, "remote-machine-" + node.Id);
        Directory.Move(source, remote);
        var installed = DemoLan.Install(Path.Combine(remote, "profile.json"), repository, node.Id);
        string owner=((char)('A'+node.Id-1)).ToString();
        Assert(installed.Accounts.ContainsKey(owner) && installed.Accounts.ContainsKey("C"), "Node has own benchmark account and pending recovery account S"+node.Id);
        Assert(installed.Accounts.Keys.All(k=>k==owner || k=="C"), "Node has no unrelated counter credentials S"+node.Id);
        Assert(!File.Exists(installed.AdminCertificate), "Node package S" + node.Id + " has no operator private key");
        Assert(Directory.GetFiles(remote, "*.pfx").Length == 1, "Node package has only its own private key");
        agents.Add(new DemoProcess("dotnet", new[] { session.Dll("De6.Demo.Agent"), "--profile", installed.Path, "--node", node.Id.ToString() }, remote, Path.Combine(remote, "agent-test")));
    }
    var rpc = new DemoRpc(session);
    foreach (var node in session.Nodes) await DemoEnvironment.Wait(async () => { var a = await rpc.Agent(node.Id, new { type = "STATUS" }); return a.GetProperty("status").GetString() == "OK"; }, "LAN agent ready");
    var wrongCase = DemoLan.CreateCase(session);
    DemoJson.Save(Path.Combine(wrongCase.Root, "source-manifest.json"), new { sourceSha256 = "wrong" });
    await using (var mismatch = new DemoEnvironment(wrongCase))
    {
        bool rejected = false; try { await mismatch.Start(); } catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "Mismatched source version rejected before SQL changes");
        foreach (var node in wrongCase.Nodes) Assert(!await DatabaseExists(node.Database), "Mismatched source did not create S" + node.Id + " DB");
    }
    var foreign = session with { DatasetId = Guid.NewGuid() };
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
    {
        bool rejected = false; try { await new DemoRpc(foreign).Agent(1, new { type = "STATUS" }, timeout.Token); } catch (Exception e) when (e is IOException or OperationCanceledException or System.Net.Sockets.SocketException or AuthenticationException) { rejected = true; }
        Assert(rejected, "Agent rejects a different DatasetId");
    }
    var counterfeit = session with { AdminCertificate = Path.Combine(Directory.GetParent(session.Root)!.FullName, "remote-machine-1", "s1.pfx") };
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
    {
        bool rejected = false; try { await new DemoRpc(counterfeit).Agent(1, new { type = "STATUS" }, timeout.Token); } catch (Exception e) when (e is IOException or OperationCanceledException or System.Net.Sockets.SocketException or AuthenticationException) { rejected = true; }
        Assert(rejected, "Peer private key cannot authenticate as operator");
    }
    string? priorDatabase = null; Guid? priorDataset = null;
    foreach (string caseId in args.Contains("--benchmark") || args.Contains("--counter-d") ? Array.Empty<string>() : selectedCase.Length == 0 ? DemoScenario.CaseIds : new[] { selectedCase })
    {
        lastCaseStopVerified = false;
        var profile = DemoLan.CreateCase(session); await using var environment = new DemoEnvironment(profile); await using var scenario = new DemoScenario(environment, caseId);
        Assert(profile.DatasetId != session.DatasetId && profile.DatasetId != priorDataset, "New case uses a fresh business DatasetId"); priorDataset = profile.DatasetId;
        Console.WriteLine("LAN CASE " + caseId + " PROFILE " + profile.ProfileId);
        try
        {
            await environment.Start();
            foreach (var node in profile.Nodes) Assert(await DatabaseExists(node.Database), "Node creates its own case DB S" + node.Id);
            if (priorDatabase is not null) Assert(await DatabaseExists(priorDatabase), "New case preserves previous case DB");
            var reject = await rpc.Agent(1, new { type = "STOP_HOST" }); Assert(reject.GetProperty("status").GetString() == "ERROR", "A different case cannot stop the active Host");
            var monitorProfile = profile with { Mode = "LAN_MONITOR", EnableFaults = false };
            await using (var monitor = new DemoEnvironment(monitorProfile)) { await monitor.Start(); await monitor.Stop(); }
            Assert((await environment.Rpc.Agent(1, new { type = "STATUS" })).GetProperty("hostAlive").GetBoolean(), "Monitor disconnect does not stop remote Host");
            scenario.Changed += Console.WriteLine;
            while (scenario.NextStep < scenario.Steps.Count) await scenario.Advance(true);
            Assert(scenario.Verdict == "PASS", "LAN protocol scenario " + caseId + " passes");
            var report = DemoJson.Read<JsonElement>(Path.Combine(scenario.Folder, "report.json")); Assert(report.GetProperty("mode").GetString() == "LAN" && report.GetProperty("sameMachine").ValueKind == JsonValueKind.Null, "Report identifies LAN protocol mode");
            results.Add(new { caseId, verdict = scenario.Verdict, evidence = scenario.Folder }); priorDatabase = profile.Nodes[0].Database;
        }
        catch (Exception e) { failed = true; Console.Error.WriteLine(caseId + ": " + e); results.Add(new { caseId, verdict = "FAIL", error = e.ToString(), evidence = scenario.Folder }); }
        finally
        {
            await scenario.DisposeAsync(); await environment.Stop(); scenario.MarkCleanup("STOPPED_VERIFIED");
            foreach (var node in session.Nodes) { var state = await rpc.Agent(node.Id, new { type = "STATUS" }); Assert(!state.GetProperty("hostAlive").GetBoolean() && !state.GetProperty("workerAlive").GetBoolean(), "Remote owned processes stopped S" + node.Id); }
            lastCaseStopVerified = true;
        }
    }
    if (args.Contains("--counter-d"))
    {
        await CounterDCase.Run(session, Assert);
        lastCaseStopVerified = true;
        results.Add(new { caseId = "COUNTER_D_REGRESSION", verdict = "PASS" });
    }
    if(args.Contains("--benchmark"))
    {
        await BenchmarkLanCase.Run(session,Assert);
        lastCaseStopVerified=true;
        results.Add(new {caseId="BENCHMARK",verdict="PASS"});
    }
}
catch (Exception e) { failed = true; Console.Error.WriteLine(e); results.Add(new { verdict = "FAIL", error = e.ToString() }); }
finally
{
    foreach (var process in agents)
    {
        try { await process.Stop(); process.Dispose(); }
        catch (Exception error) { failed = true; results.Add(new { verdict = "CLEANUP_FAILED", phase = "agent", errorType = error.GetType().Name }); }
    }
    // Agent process termination skips managed finally; verify and stop ONLY children in our unique test packages.
    // Successful per-case STOP/STATUS has already verified every owned Host/worker exited.
    // Do not reopen historical PIDs afterward: the OS may have reused them for another user.
    foreach (var recordPath in lastCaseStopVerified ? Array.Empty<string>() : Directory.GetFiles(Directory.GetParent(session.Root)!.FullName, "*.process.json", SearchOption.AllDirectories))
    {
        var record = DemoJson.Read<DemoProcessRecord>(recordPath);
        if (!record.Arguments.Contains(session.Dll("De6.Server.Host")) && !record.Arguments.Contains(session.Dll("De6.Demo.Worker"))) continue;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(record.Pid);
            if (!process.HasExited && process.StartTime.ToUniversalTime().Ticks == record.StartUtcTicks && string.Equals(process.MainModule?.FileName, record.Executable, StringComparison.OrdinalIgnoreCase)) { process.Kill(); await process.WaitForExitAsync(); }
        }
        catch (ArgumentException) { }
        catch (System.ComponentModel.Win32Exception error)
        {
            failed = true; results.Add(new { verdict = "CLEANUP_UNVERIFIED", pid = record.Pid, errorCode = error.NativeErrorCode });
        }
    }
}
var reportPath = Path.Combine(session.Root, "lan-verification.json");
DemoJson.Save(reportPath, new { mode = "LAN_PROTOCOL_LOOPBACK", samePhysicalMachine = true, sameSqlInstance = true, note = "Three isolated node directories and processes, shared port numbers on distinct loopback IPs; not physical LAN certification", checks, selectedCase, lastCaseStopVerified, results });
Console.WriteLine("REPORT " + reportPath); return failed ? 1 : 0;
