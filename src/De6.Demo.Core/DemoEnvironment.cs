using System.Diagnostics;
using System.Text.Json;

namespace De6.Demo;

public sealed class DemoRecoveryException(string reason, string requestPath) : InvalidOperationException("Recovery stopped; preserve request/checkpoint: " + requestPath + ". " + reason)
{
    public string Reason { get; } = reason;
}

public sealed class DemoEnvironment(DemoProfile profile) : IAsyncDisposable
{
    public static void EnsurePortsFree()
    {
        var listeners = new List<System.Net.Sockets.TcpListener>();
        try { foreach (var port in new[] { 9001, 9002, 9003, 9101, 9102, 9103, 9201, 9202, 9203 }) { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port); l.Start(); listeners.Add(l); } }
        catch (System.Net.Sockets.SocketException e) { throw new InvalidOperationException("A local demo port is occupied. Stop the existing demo through its dashboard; do not kill unrelated processes.", e); }
        finally { foreach (var l in listeners) l.Stop(); }
    }
    public DemoProfile Profile => profile;
    public DemoRpc Rpc { get; } = new(profile);
    private readonly List<DemoProcess> agents = [];
    private readonly List<DemoProcess> clients = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly DemoRecoveryJournal journal = new(Path.Combine(profile.Root, "recovery"));
    private bool stopped;
    private bool lanAttached;
    public bool IsRunning => agents.Count > 0 || lanAttached;
    public bool PendingNeedsAuthority => journal.Pending?.Kind is "Bootstrap" or "Promotion";
    public bool HasPendingRecovery => journal.Pending is not null;
    public void ClearExpectedRejection() => journal.ClearExpectedRejection();
    public async Task Start(CancellationToken token = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = operation.Token;
        await lifecycle.WaitAsync(token);
        try
        {
            if (profile.Mode == "LAN_MONITOR") { lanAttached = true; return; }
            if (profile.Mode == "LAN")
            {
                var manifest = DemoJson.Read<JsonElement>(Path.Combine(profile.Root, "source-manifest.json"));
                foreach (var n in profile.Nodes)
                {
                    var status = await Rpc.Agent(n.Id, new { type = "STATUS" }, token); Check(status);
                    DemoLan.RequireAgentMatch(profile, n.Id, status);
                    if (status.GetProperty("lanSessionId").GetString() != profile.LanSessionId ||
                       status.GetProperty("sourceSha256").GetString() != manifest.GetProperty("sourceSha256").GetString())
                        {
                        var actual = await Rpc.Agent(n.Id, new { type = "BUILD_MANIFEST" }, token);
                        DemoJson.Save(Path.Combine(profile.Root, $"source-manifest-s{n.Id}.json"), actual);
                        string Paths(JsonElement doc) => string.Join(", ", DemoSourceVersion.Differences(manifest, doc).Take(8));
                        throw new InvalidDataException("S" + n.Id + " has a different LAN session or source/artifact version. " + Paths(actual));
                    }
                    if (status.GetProperty("hostAlive").GetBoolean() || status.GetProperty("workerAlive").GetBoolean() ||
                        status.TryGetProperty("clientAlive",out _) && status.GetProperty("clientAlive").GetBoolean())
                        throw new InvalidOperationException("Stop the active agent-owned case on S" + n.Id + " before preparing another case.");
                }
                lanAttached = true;
                await Task.WhenAll(profile.Nodes.Select(async n => Check(await Rpc.Agent(n.Id, new { type = "PREPARE_CASE" }, token))));
                await Task.WhenAll(profile.Nodes.Select(async n => Check(await Rpc.Agent(n.Id, new { type = "START_HOST" }, token))));
                await Task.WhenAll(profile.Nodes.Select(n => WaitForHost(n.Id, token)));
                return;
            }
            if (profile.Mode != "LOCAL") throw new InvalidOperationException("Only controller profiles can operate a cluster.");
            foreach (var n in profile.Nodes)
            {
                token.ThrowIfCancellationRequested();
                agents.Add(new("dotnet", new[] { profile.Dll("De6.Demo.Agent"), "--profile", profile.Path, "--node", n.Id.ToString() }, profile.Root, Path.Combine(profile.Root, $"agent-s{n.Id}", "agent")));
                await Wait(async () => { var r = await Rpc.Agent(n.Id, new { type = "STATUS" }, token); return r.GetProperty("status").GetString() == "OK"; }, "Agent startup", token: token);
                Check(await Rpc.Agent(n.Id, new { type = "START_HOST" }, token));
            }
            foreach (var n in profile.Nodes) await WaitForHost(n.Id, token);
        }
        finally { lifecycle.Release(); }
    }
    private Task WaitForHost(int nodeId, CancellationToken token) => Wait(async () =>
    {
        var status = await Rpc.Agent(nodeId, new { type = "STATUS" }, token);
        Check(status);
        RequireHostRunning(status, nodeId);
        await Rpc.Status(nodeId, token);
        return true;
    }, $"S{nodeId} Host SQL/TLS startup", seconds: 75, token: token);

    internal static void RequireHostRunning(JsonElement status, int nodeId)
    {
        if (!status.GetProperty("hostAlive").GetBoolean())
        {
            string exit = status.TryGetProperty("hostExitCode", out var code) && code.ValueKind == JsonValueKind.Number
                ? code.GetInt32().ToString() : "unknown";
            throw new InvalidOperationException($"S{nodeId} Host exited before SQL/TLS readiness (exit {exit}). Inspect that node's host .err.log for its startup phase and SQL error; no business scenario has started.");
        }
    }
    public async Task Recover(string key, string kind, int source = 3, int target = 1, int candidate = 2, string? fence = null, CancellationToken token = default, int formerLeader = 3)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = operation.Token;
        await lifecycle.WaitAsync(token);
        try
        {
            if (kind == "Promotion" && (formerLeader is < 1 or > 3 || candidate is < 1 or > 3 || candidate == formerLeader))
                throw new InvalidOperationException("The candidate must be one of the two survivors.");
            int[] participants = kind switch
            {
                "Bootstrap" => [1, 2, 3],
                "Promotion" => Enumerable.Range(1, 3).Where(id => id != formerLeader).ToArray(),
                _ => [source, target]
            };
            var recovery = journal.Prepare(key, () => new
            {
                runId = Guid.NewGuid(),
                kind,
                participants,
                adminCertificatePath = profile.AdminCertificate,
                operatorId = "demo-operator",
                serverPins = profile.Nodes.ToDictionary(n => n.Id.ToString(), n => n.Pin),
                candidateNodeId = kind == "Promotion" ? candidate : 0,
                sourceNodeId = kind == "Rejoin" ? source : 0,
                returningNodeId = kind == "Rejoin" ? target : 0,
                fenceEvidenceReference = fence
            });
            var request = DemoJson.Read<JsonElement>(recovery.Request);
            if (recovery.Kind != kind || !request.GetProperty("participants").EnumerateArray().Select(id => id.GetInt32()).SequenceEqual(participants) ||
                kind == "Rejoin" && (request.GetProperty("sourceNodeId").GetInt32() != source || request.GetProperty("returningNodeId").GetInt32() != target) ||
                kind == "Promotion" && (request.GetProperty("candidateNodeId").GetInt32() != candidate || request.GetProperty("fenceEvidenceReference").GetString() != fence))
                throw new InvalidDataException("Existing recovery key belongs to a different operation.");
            if (!journal.IsCompleted(recovery)) await RunRecovery(recovery, token);
        }
        finally { lifecycle.Release(); }
    }
    public async Task ResumePending(CancellationToken token = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = operation.Token;
        await lifecycle.WaitAsync(token);
        try
        {
            var recovery = journal.Pending ?? throw new InvalidOperationException("No pending request to resume.");
            if (journal.IsCompleted(recovery)) journal.Complete(recovery);
            else await RunRecovery(recovery, token);
        }
        finally { lifecycle.Release(); }
    }
    private async Task RunRecovery(DemoRecoveryOperation recovery, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var prefix = Path.Combine(profile.Root, "recovery", recovery.Key + "-" + DateTime.UtcNow.ToString("HHmmssfff"));
        int exit;
        using (var process = new DemoProcess("dotnet", new[] { profile.Dll("De6.Server.Host"), "--config", profile.Nodes[0].ServerConfig, "--recover", recovery.Request }, profile.Root,
            prefix, new() { { "DE6_ADMIN_CERTIFICATE_PASSWORD", profile.Password } }))
        {
            try { exit = await process.Wait(token); }
            catch (OperationCanceledException) { await process.Stop(); throw; }
        }
        if (exit != 0) throw new DemoRecoveryException(File.ReadAllText(prefix + ".err.log"), recovery.Request);
        var checkpoint = DemoJson.Read<JsonElement>(recovery.Request + ".checkpoint.json").GetProperty("manifest");
        if (checkpoint.GetProperty("runId").GetGuid() != recovery.RunId || checkpoint.GetProperty("datasetId").GetGuid() != profile.DatasetId)
            throw new InvalidDataException("Recovery checkpoint identity differs from its journal.");
        journal.Complete(recovery);
    }
    public async Task OpenClient(int id, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested(); lifetime.Token.ThrowIfCancellationRequested();
        var n = profile.Nodes.Single(n => n.Id == id);
        if(profile.Mode=="LAN") { Check(await Rpc.Agent(id,new {type="OPEN_CLIENT"},token));return; }
        var exe = Path.Combine(profile.Repository, "src", "De6.Client.WinForms", "bin", "Release", "net10.0-windows", "De6.Client.WinForms.exe");
        clients.Add(new(exe, new[] { "--config", n.ClientConfig }, profile.Repository, Path.Combine(profile.Root, $"client-c{id}-" + DateTime.UtcNow.ToString("HHmmssfff")),
            new() { { "DE6_CLIENT_RUNTIME_ROOT", profile.Root }, { "DE6_CLIENT_TLS_PINS", Path.Combine(profile.Root, "client-pins.json") } }, true));
        await Task.CompletedTask;
    }
    public static void Check(JsonElement r) => DemoRpc.Require(r.GetProperty("status").GetString() == "OK", r.GetRawText());
    public static async Task Wait(Func<Task<bool>> predicate, string description, int seconds = 20, CancellationToken token = default)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            token.ThrowIfCancellationRequested();
            try { if (await predicate()) return; }
            catch (Exception ex) when (!token.IsCancellationRequested && (ex is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or TimeoutException or OperationCanceledException)) { }
            await Task.Delay(200, token);
        }
        throw new TimeoutException(description + " did not reach the expected state.");
    }
    public async Task Stop()
    {
        lifetime.Cancel();
        await lifecycle.WaitAsync();
        try
        {
            if (stopped) return;
            if (agents.Count == 0 && clients.Count == 0 && !lanAttached) { stopped = true; return; }
            foreach (var c in clients) { await c.Stop(); c.Dispose(); }
            clients.Clear();
            if (profile.Mode.StartsWith("LAN", StringComparison.Ordinal))
            {
                if (profile.Mode == "LAN")
                {
                    var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
                    await Task.WhenAll(profile.Nodes.Select(async n =>
                    {
                        try
                        {
                            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                            var status = await Rpc.Agent(n.Id, new { type = "STATUS" }, deadline.Token); Check(status);
                            if (status.GetProperty("activeProfileId").GetString() != profile.ProfileId)
                            {
                                if (status.GetProperty("hostAlive").GetBoolean() || status.GetProperty("workerAlive").GetBoolean() ||
                        status.TryGetProperty("clientAlive",out _) && status.GetProperty("clientAlive").GetBoolean()) throw new InvalidOperationException("A different case is active.");
                                return; // Preparation did not reach this node; never stop a different case.
                            }
                            Check(await Rpc.Agent(n.Id, new { type = "STOP_WORKER" }, deadline.Token)); Check(await Rpc.Agent(n.Id, new { type = "STOP_HOST" }, deadline.Token));
                            status = await Rpc.Agent(n.Id, new { type = "STATUS" }, deadline.Token); Check(status);
                            if (status.GetProperty("hostAlive").GetBoolean() || status.GetProperty("workerAlive").GetBoolean() ||
                        status.TryGetProperty("clientAlive",out _) && status.GetProperty("clientAlive").GetBoolean()) throw new InvalidOperationException("Owned process still running.");
                        }
                        catch (Exception ex) { failures.Add("S" + n.Id + ": " + ex.Message); }
                    }));
                    if (!failures.IsEmpty) throw new InvalidOperationException("LAN stop not verified; agents remain available for retry. " + string.Join("; ", failures));
                }
                lanAttached = false; stopped = true;
                DemoJson.Save(Path.Combine(profile.Root, "stopped.json"), new { utc = DateTimeOffset.UtcNow, scope = profile.Mode == "LAN" ? "Owned remote Host/worker stopped; agents and SQL retained" : "Monitor disconnected; remote servers unchanged" });
                return;
            }
            await Task.WhenAll(profile.Nodes.Select(async n =>
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { Check(await Rpc.Agent(n.Id, new { type = "STOP_WORKER" }, deadline.Token)); Check(await Rpc.Agent(n.Id, new { type = "STOP_HOST" }, deadline.Token)); }
                catch (Exception ex) { Console.Error.WriteLine("Stop via agent failed: " + ex.GetType().Name); }
            }));
            // If an agent crashed, stop only children recorded by this isolated profile, never all dotnet processes.
            var hostRecords = profile.Nodes.SelectMany(n => Directory.Exists(Path.Combine(profile.Root, $"agent-s{n.Id}")) ?
                Directory.GetFiles(Path.Combine(profile.Root, $"agent-s{n.Id}"), "host-*.process.json") : Array.Empty<string>());
            var workerRoot = Path.Combine(profile.Root, "workers");
            var workerRecords = Directory.Exists(workerRoot) ? Directory.GetFiles(workerRoot, "worker-*.process.json", SearchOption.AllDirectories) : Array.Empty<string>();
            foreach (var file in hostRecords.Concat(workerRecords))
            {
                var record = DemoJson.Read<DemoProcessRecord>(file);
                bool valid = record.Arguments.Contains(profile.Dll("De6.Server.Host"), StringComparison.OrdinalIgnoreCase) && profile.Nodes.Any(n => record.Arguments.Contains(n.ServerConfig, StringComparison.OrdinalIgnoreCase)) ||
                    record.Arguments.Contains(profile.Dll("De6.Demo.Worker"), StringComparison.OrdinalIgnoreCase) && record.Arguments.Contains(profile.Path, StringComparison.OrdinalIgnoreCase);
                if (!valid) throw new InvalidDataException("Unexpected process manifest in the demo profile.");
                Process? child; try { child = Process.GetProcessById(record.Pid); } catch (ArgumentException) { continue; }
                using (child)
                {
                    if (child.HasExited || child.StartTime.ToUniversalTime().Ticks != record.StartUtcTicks) continue;
                    if (!string.Equals(child.MainModule?.FileName, record.Executable, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Process executable differs; refusal to stop.");
                    child.Kill(); await child.WaitForExitAsync();
                }
            }
            foreach (var a in agents) { await a.Stop(); a.Dispose(); }
            agents.Clear();
            EnsurePortsFree();
            DemoJson.Save(Path.Combine(profile.Root, "stopped.json"), new { utc = DateTimeOffset.UtcNow, scope = "Owned local demo processes only; SQL databases preserved" });
            stopped = true;
        }
        finally { lifecycle.Release(); }
    }
    public async ValueTask DisposeAsync() => await Stop();
}
