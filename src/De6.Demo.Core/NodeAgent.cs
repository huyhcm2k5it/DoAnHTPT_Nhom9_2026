using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Booking.Persistence;
using De6.Contracts;
using De6.Transport.Tcp;
using Microsoft.Data.SqlClient;

namespace De6.Demo;

public sealed class NodeAgent
{
    private readonly DemoProfile profile;
    private readonly int nodeId;
    private readonly DemoNode node;
    private DemoProfile activeProfile;
    public NodeAgent(DemoProfile profile, int nodeId)
    {
        this.profile = profile; this.nodeId = nodeId; node = profile.Nodes.Single(n => n.Id == nodeId); activeProfile = profile;
    }
    private string? sourceSha256;
    private string? startupFingerprint;
    private readonly List<FileStream> artifactLocks = [];
    private void LockArtifacts()
    {
        if (artifactLocks.Count > 0) return;
        try
        {
            var manifest = DemoJson.Read<JsonElement>(Path.Combine(profile.Root, "agent-source.json"));
            foreach (var file in manifest.GetProperty("artifacts").EnumerateArray())
            {
                var path = Path.Combine(profile.Repository, file.GetProperty("path").GetString()!);
                artifactLocks.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            }
            VerifyBuild(); // Re-check under the read leases, before the process can open any DLL.
        }
        catch { UnlockArtifacts(); throw; }
    }
    private void UnlockArtifacts()
    {
        foreach (var stream in artifactLocks) stream.Dispose();
        artifactLocks.Clear();
    }
    private void VerifyBuild()
    {
        var path = Path.Combine(profile.Root, "agent-source.json");
        DemoSourceVersion.Capture(profile.Repository, path);
        sourceSha256 = DemoJson.Read<JsonElement>(path).GetProperty("sourceSha256").GetString();
        if (startupFingerprint is not null && startupFingerprint != sourceSha256)
            throw new InvalidDataException("Source/artifact changed after Agent startup. Stop owned Host and restart Agent from the verified bundle.");
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private DemoProcess? host, worker, client;
    private Guid? benchmarkRun;
    private readonly CancellationTokenSource stop = new();
    public async Task Run(CancellationToken token)
    {
        if (profile.Mode == "LAN_NODE")
        {
            if (profile.LocalNodeId != nodeId) throw new InvalidDataException("Package node mismatch.");
            var source = Path.Combine(profile.Root, "agent-source.json"); DemoSourceVersion.Capture(profile.Repository, source);
            sourceSha256 = DemoJson.Read<JsonElement>(source).GetProperty("sourceSha256").GetString();
            startupFingerprint = sourceSha256;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(node.Certificate, profile.Password, X509KeyStorageFlags.UserKeySet);
        using var listener = new TcpListener(IPAddress.Parse(node.Host), node.AgentPort); listener.Start();
        var tasks = new List<Task>();
        try
        {
            while (!linked.IsCancellationRequested)
            {
                tasks.RemoveAll(t => t.IsCompleted); if (tasks.Count >= 32) { await Task.WhenAny(tasks); continue; }
                var tcp = await listener.AcceptTcpClientAsync(linked.Token); tasks.Add(Handle(tcp, cert, linked.Token));
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        finally
        {
            linked.Cancel(); await Task.WhenAll(tasks);
            if (client is not null) { await client.Stop(); client.Dispose(); }
            if (worker is not null) { await worker.Stop(); worker.Dispose(); }
            if (host is not null) { await host.Stop(); host.Dispose(); }
            UnlockArtifacts();
        }
    }
    private async Task Handle(TcpClient tcp, X509Certificate2 cert, CancellationToken token)
    {
        using (tcp)
        using (var ssl = new SslStream(tcp.GetStream(), false, (_, c, _, _) => c is X509Certificate2 presented &&
            Convert.ToHexString(SHA256.HashData(presented.RawData)) == profile.AdminPin &&
            DateTime.UtcNow >= presented.NotBefore.ToUniversalTime() && DateTime.UtcNow < presented.NotAfter.ToUniversalTime()))
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(20));
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert,
                    ClientCertificateRequired = true,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, deadline.Token);
                await using var channel = new StreamFrameChannel(ssl, leaveOpen: true);
                var request = WireCodec.DeserializeEnvelope(await channel.ReadFrameAsync(deadline.Token));
                if (request.DatasetId != profile.DatasetId || request.ProtocolVersion != 1 || request.SenderId != 0) throw new UnauthorizedAccessException();
                JsonElement reply;
                await gate.WaitAsync(deadline.Token);
                try { reply = await Dispatch(request.Payload, deadline.Token); }
                catch (Exception ex) { reply = DemoJson.Element(new { status = "ERROR", error = ex.GetType().Name, detail = ex is InvalidOperationException or InvalidDataException ? ex.Message : "Agent operation failed; inspect local evidence." }); }
                finally { gate.Release(); }
                var response = new ClientEnvelope(1, profile.DatasetId, Guid.NewGuid(), request.CorrelationId, nodeId, reply, request.RequestId);
                await channel.WriteFrameAsync(WireCodec.SerializeEnvelope(response), deadline.Token);
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException or SocketException or InvalidDataException or UnauthorizedAccessException)
            { Console.Error.WriteLine("Agent connection closed: " + ex.GetType().Name); }
        }
    }
    private async Task<JsonElement> Dispatch(JsonElement p, CancellationToken token)
    {
        string type = p.GetProperty("type").GetString()!;
        if (profile.Mode == "LAN_NODE" && type is not ("STATUS" or "PREPARE_CASE" or "BUILD_MANIFEST"))
        {
            if (!p.TryGetProperty("caseProfileId", out var caseId) || caseId.GetString() != activeProfile.ProfileId || activeProfile.ProfileId == profile.ProfileId ||
               !p.TryGetProperty("caseDatasetId", out var caseDataset) || caseDataset.GetGuid() != activeProfile.DatasetId)
                throw new InvalidOperationException("Command does not own the active LAN case.");
        }
        switch (type)
        {
            case "BUILD_MANIFEST":
                VerifyBuild();
                return DemoJson.Read<JsonElement>(Path.Combine(profile.Root, "agent-source.json"));
            case "STATUS": return DemoJson.Element(new { status = "OK", nodeId, profile.DatasetId, lanSessionId = profile.LanSessionId, activeProfileId = activeProfile.ProfileId, sourceSha256, networkSha256 = DemoLan.NetworkFingerprint(profile), hostAlive = host?.Alive == true, hostExitCode = host?.ExitCode, host = host?.Record, workerAlive = worker?.Alive == true, worker = worker?.Record, clientAlive = client?.Alive == true });
            case "PREPARE_CASE":
                VerifyBuild();
                if (profile.Mode != "LAN_NODE") throw new InvalidOperationException("LAN preparation is unavailable on a local agent.");
                if (host?.Alive == true || worker?.Alive == true || client?.Alive == true) throw new InvalidOperationException("Stop the current owned processes before a new case.");
                var id = p.GetProperty("caseProfileId").GetString()!;
                if (!DemoLan.IsId(id) || id == profile.ProfileId) throw new InvalidDataException("Invalid case identity.");
                var listeners = new List<TcpListener>();
                try { foreach (var port in new[] { node.ClientPort, node.PeerPort }) { var probe = new TcpListener(IPAddress.Parse(node.Host), port); probe.Start(); listeners.Add(probe); } }
                finally { foreach (var probe in listeners) probe.Stop(); }
                activeProfile = await DemoLan.PrepareNodeCase(profile, id, p.GetProperty("caseDatasetId").GetGuid(), token);
                return DemoJson.Element(new { status = "OK", caseProfileId = id, database = activeProfile.Nodes.Single(n => n.Id == nodeId).Database });
            case "WORKER_EVIDENCE":
                var run = p.GetProperty("runId").GetGuid(); if (run == Guid.Empty) throw new InvalidDataException("RunId required.");
                var evidence = Path.Combine(activeProfile.Root, "workers", run.ToString("N"));
                var resolved = Path.Combine(evidence, "resolved.json");
                return DemoJson.Element(new { status = "OK", pendingSaved = File.Exists(Path.Combine(evidence, "pending-saved.json")), resolved = File.Exists(resolved) ? DemoJson.Read<JsonElement>(resolved) : (JsonElement?)null });
            case "OPEN_CLIENT":
                if(host?.Alive!=true) throw new InvalidOperationException("Server chưa chạy. Mở bán vé trước khi mở quầy.");
                if(client?.Alive==true) return DemoJson.Element(new {status="OK",alreadyRunning=true});
                VerifyBuild();client?.Dispose();
                var clientExe=Path.Combine(activeProfile.Repository,"src","De6.Client.WinForms","bin","Release","net10.0-windows","De6.Client.WinForms.exe");
                client=new(clientExe,new[]{"--config",activeProfile.Nodes.Single(n=>n.Id==nodeId).ClientConfig},activeProfile.Repository,
                    Path.Combine(activeProfile.Root,$"client-c{nodeId}-"+DateTime.UtcNow.ToString("HHmmssfff")),
                    new(){{"DE6_CLIENT_RUNTIME_ROOT",activeProfile.Root},{"DE6_CLIENT_TLS_PINS",Path.Combine(activeProfile.Root,"client-pins.json")}},true);
                return DemoJson.Element(new {status="OK",clientId=nodeId});
            case "STOP_CLIENT":
                if(client is not null) await client.Stop();return DemoJson.Element(new {status="OK"});
            case "START_HOST":
                if (p.TryGetProperty("expectedStoppedHost", out var stoppedHost) &&
                    (host is null || host.Alive || host.Record != stoppedHost.Deserialize<DemoProcessRecord>(DemoJson.Options)))
                    throw new InvalidOperationException("The stopped Host changed since preflight. Verify its PID and case.");
                VerifyBuild();
                if (profile.Mode == "LAN_NODE" && activeProfile.ProfileId == profile.ProfileId) throw new InvalidOperationException("Prepare a case before starting Host.");
                if (host?.Alive == true) return DemoJson.Element(new { status = "OK", alreadyRunning = true });
                host?.Dispose();
                LockArtifacts();
                host = new("dotnet", new[] { activeProfile.Dll("De6.Server.Host"), "--config", activeProfile.Nodes.Single(n => n.Id == nodeId).ServerConfig }, activeProfile.Root,
                    Path.Combine(activeProfile.Root, $"agent-s{nodeId}", "host-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")),
                    new() { { "DE6_HOST_TLS_CONFIG", node.TlsConfig }, { "DE6_TLS_CERTIFICATE_PASSWORD", profile.Password }, { "DE6_DEMO_PROFILE", activeProfile.Path } });
                return DemoJson.Element(new { status = "OK", process = host.Record });
            case "STOP_HOST":
                if(client is not null) await client.Stop();
                goto case "CRASH_HOST";
            case "CRASH_HOST":
                if (p.TryGetProperty("expectedHost", out var expectedHost) &&
                    (host?.Alive != true || host.Record != expectedHost.Deserialize<DemoProcessRecord>(DemoJson.Options)))
                    throw new InvalidOperationException("Host changed since preflight; refusing to stop.");
                if (host is not null) await host.Stop();
                if (worker?.Alive != true) UnlockArtifacts();
                return DemoJson.Element(new { status = "OK", nodeId, caseProfileId = activeProfile.ProfileId, activeProfile.DatasetId, observedUtc = DateTimeOffset.UtcNow, fenced = host?.Alive != true, process = host?.Record });
            case "BENCHMARK_PREPARE":
                if (host?.Alive != true || worker?.Alive == true || client?.Alive == true)
                    throw new InvalidOperationException("Benchmark needs a running Host and no active client/worker on this node.");
                var benchJob = p.GetProperty("job").Deserialize<BenchmarkJob>(DemoJson.Options) ?? throw new InvalidDataException("Missing benchmark job.");
                benchJob.Validate();
                if(!activeProfile.Accounts.ContainsKey(((char)('A'+nodeId-1)).ToString()))
                    throw new InvalidOperationException("This older node package lacks its benchmark counter account. Export a new LAN session with the updated dashboard and install each node package; never copy another counter password.");
                if (benchJob.NodeId != nodeId) throw new InvalidDataException("Wrong counter for this Agent.");
                var benchFolder = BenchmarkFiles.WorkerFolder(activeProfile, benchJob.RunId, nodeId);
                if (Directory.Exists(benchFolder)) throw new InvalidOperationException("Benchmark RunId already exists; retain its evidence.");
                VerifyBuild(); LockArtifacts(); worker?.Dispose();
                Directory.CreateDirectory(benchFolder);
                BenchmarkFiles.Save(Path.Combine(benchFolder, "job.json"), benchJob);
                BenchmarkFiles.Save(Path.Combine(benchFolder, "state.json"),
                    new BenchmarkState(benchJob.RunId, activeProfile.DatasetId, nodeId, benchJob.Workload, benchJob.Requests, "PREPARING", 0, []));
                benchmarkRun = benchJob.RunId;
                worker = new("dotnet", new[] { activeProfile.Dll("De6.Demo.Worker"), "--profile", activeProfile.Path,
                    "--benchmark", Path.Combine(benchFolder, "job.json") }, activeProfile.Root,
                    Path.Combine(benchFolder, "worker-" + DateTime.UtcNow.ToString("HHmmssfff")));
                return DemoJson.Element(new { status = "OK", nodeId, runId = benchmarkRun });
            case "BENCHMARK_STATUS":
            case "BENCHMARK_GO":
            case "BENCHMARK_STOP":
                var benchId = p.GetProperty("runId").GetGuid();
                if (benchId == Guid.Empty || benchId != benchmarkRun) throw new InvalidOperationException("Benchmark does not own this worker.");
                var benchPath = BenchmarkFiles.WorkerFolder(activeProfile, benchId, nodeId);
                if (type == "BENCHMARK_GO")
                {
                    var current = BenchmarkFiles.ReadState(Path.Combine(benchPath,"state.json"));
                    if (current.Phase != "READY" || worker?.Alive != true) throw new InvalidOperationException("Worker is not READY.");
                    File.WriteAllText(Path.Combine(benchPath, "go"), "GO");
                }
                if (type == "BENCHMARK_STOP")
                {
                    File.WriteAllText(Path.Combine(benchPath, "stop"), "STOP");
                    var limit = System.Diagnostics.Stopwatch.StartNew();
                    while (worker?.Alive == true && limit.Elapsed < TimeSpan.FromSeconds(4)) await Task.Delay(100, token);
                    if (worker?.Alive == true) await worker.Stop();
                    if (worker?.Alive == true) throw new IOException("Worker stop unverified.");
                }
                return DemoJson.Element(new { status = "OK", workerAlive = worker?.Alive == true,
                    state = BenchmarkFiles.ReadState(Path.Combine(benchPath, "state.json")) });
            case "START_WORKER":
                VerifyBuild();
                LockArtifacts();
                if (worker?.Alive == true) throw new InvalidOperationException("Worker is already running."); worker?.Dispose();
                benchmarkRun = null;
                var job = p.GetProperty("job").Deserialize<WorkerJob>(DemoJson.Options) ?? throw new InvalidDataException("Missing job.");
                if (job.RunId == Guid.Empty || job.RequestId == Guid.Empty || job.Seat is < 1 or > 10 || job.Action is not ("Send" or "Resolve")) throw new InvalidDataException("Invalid worker job.");
                var folder = Path.Combine(activeProfile.Root, "workers", job.RunId.ToString("N")); Directory.CreateDirectory(folder);
                var jobPath = Path.Combine(folder, "job.json");
                DemoJson.Save(jobPath, job);
                worker = new("dotnet", new[] { activeProfile.Dll("De6.Demo.Worker"), "--profile", activeProfile.Path, "--job", jobPath }, activeProfile.Root, Path.Combine(folder, "worker-" + DateTime.UtcNow.ToString("HHmmssfff")));
                return DemoJson.Element(new { status = "OK", process = worker.Record });
            case "STOP_WORKER": if (worker is not null) await worker.Stop(); if (host?.Alive != true) UnlockArtifacts(); return DemoJson.Element(new { status = "OK" });
            case "SQL": return await ReadSql(token);
            case "LOG":
                string[] files = host is null ? [] : [host.LogPrefix + ".out.log", host.LogPrefix + ".err.log"];
                return DemoJson.Element(new
                {
                    status = "OK", nodeId, pid = host?.Record.Pid, hostAlive = host?.Alive == true,
                    logs = files.Where(File.Exists).Select(file =>
                    {
                        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        long start = Math.Max(0, stream.Length - 16 * 1024);
                        stream.Position = start;
                        using var reader = new StreamReader(stream);
                        if (start > 0) reader.ReadLine();
                        return new { name = Path.GetFileName(file), lines = reader.ReadToEnd().Split('\n').TakeLast(100).ToArray() };
                    }).ToArray()
                });
            case "SHUTDOWN": if (profile.Mode == "LAN_NODE") throw new InvalidOperationException("Stop this agent from its own terminal."); _ = Task.Run(async () => { await Task.Delay(300); stop.Cancel(); }); return DemoJson.Element(new { status = "OK" });
            default: throw new InvalidDataException("Unsupported agent command.");
        }
    }
    private async Task<JsonElement> ReadSql(CancellationToken token)
    {
        var current = activeProfile;
        var node = current.Nodes.Single(n => n.Id == nodeId);
        var options = new SqlStoreOptions(DemoProfile.Connection(profile.SqlServer, node.Database), current.DatasetId, nodeId);
        const string stateQuery = "SELECT NodeId,DatasetId,AcceptedEpoch,AcceptedLeader,LastAppliedIndex,CONVERT(varchar(64),HeadHash,2) AS HeadHash FROM dbo.NodeState";
        // Expiry can append without a user click. Never export a mixture of audit K
        // and table rows K+1 as one piece of evidence. This retries reads only.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var audit = await new SqlBookingStore(options, new InspectionGate()).AuditLocalAsync(token);
            await using var sql = new SqlConnection(options.ConnectionString); await sql.OpenAsync(token);
            async Task<List<Dictionary<string, object?>>> Rows(string query)
            {
                using var cmd = new SqlCommand(query, sql); await using var reader = await cmd.ExecuteReaderAsync(token);
                var rows = new List<Dictionary<string, object?>>();
                while (await reader.ReadAsync(token)) { var row = new Dictionary<string, object?>(); for (int i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i); rows.Add(row); }
                return rows;
            }
            var state = await Rows(stateQuery);
            var before = state.Single();
            if ((Guid)before["DatasetId"]! != current.DatasetId || (int)before["NodeId"]! != nodeId)
                throw new InvalidDataException("SQL identity mismatch.");
            var events = await Rows("SELECT LogIndex,Epoch,WriterId,RequestId,EventId,CONVERT(varchar(64),EventHash,2) AS EventHash,PayloadBytes FROM dbo.OperationLog ORDER BY LogIndex");
            var results = await Rows("SELECT RequestId,LogIndex,ResultPayloadBytes FROM dbo.RequestResults ORDER BY LogIndex");
            var seats = await Rows("SELECT TripId,SeatNo,Status,CurrentReservationId,CurrentOwnerId,VersionIndex FROM dbo.Seats ORDER BY TripId,SeatNo");
            var tickets = await Rows("SELECT * FROM dbo.Tickets");
            var reservations = await Rows("SELECT * FROM dbo.Reservations");
            var after = (await Rows(stateQuery)).Single();
            bool consistent = before.All(pair => after.TryGetValue(pair.Key, out var value) && Equals(pair.Value, value)) &&
                (long)before["LastAppliedIndex"]! == audit.LocalAppliedIndex &&
                (string)before["HeadHash"]! == Convert.ToHexString(audit.HeadHash.Span);
            if (!consistent) { await Task.Delay(50, token); continue; }
            return DemoJson.Element(new
            {
                status = "OK", nodeId, database = node.Database, state,
                audit = new { audit.LocalAppliedIndex, headHash = Convert.ToHexString(audit.HeadHash.Span), digest = Convert.ToHexString(audit.BusinessDigest.Span), audit.MatchesHistory },
                events, results, seats, tickets, reservations
            });
        }
        throw new IOException("SQL evidence changed during the read; retry after the current mutation is stable.");
    }
    private sealed class InspectionGate : IStoreAccessGate
    {
        public IDisposable EnterRecoveryInspection() => new Lease();
        public IDisposable EnterPrimary(AcceptedAuthority a, long i) => throw new UnauthorizedAccessException();
        public IDisposable EnterAppend(AuthenticatedPeerAuthority p) => throw new UnauthorizedAccessException();
        public IDisposable EnterReplay(AuthenticatedPeerIdentity s, RecoveryContext c) => throw new UnauthorizedAccessException();
        public IDisposable EnterSnapshot(long i) => throw new UnauthorizedAccessException();
        public IDisposable EnterMaintenance(long i) => throw new UnauthorizedAccessException();
        public void Block(string reason) { }
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
