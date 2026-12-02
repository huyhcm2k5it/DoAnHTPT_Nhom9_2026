using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Client.Sdk;
using De6.Contracts;
using De6.Server.Host;
using De6.Transport.Tcp;
using Microsoft.Data.SqlClient;

internal static class StandaloneBootCase
{
    internal static async Task Run(string sqlServer, bool remoteBootstrap = false)
    {
        var dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
        await using var db1 = await TestDatabase.Create(sqlServer, 1, activate: false);
        await using var db2 = await TestDatabase.Create(sqlServer, 2, activate: false);
        await using var db3 = await TestDatabase.Create(sqlServer, 3, activate: false);
        var databases = new[] { db1, db2, db3 };
        var listeners = Enumerable.Range(0, 6).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
        NodeEndpoint[] endpoints;
        try
        {
            foreach (var listener in listeners) listener.Start();
            var ports = listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
            endpoints = Enumerable.Range(1, 3).Select(id => new NodeEndpoint(id, "127.0.0.1", ports[id * 2 - 2], ports[id * 2 - 1])).ToArray();
        }
        finally { foreach (var listener in listeners) listener.Stop(); }

        var work = Directory.CreateTempSubdirectory("de6-standalone-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var token = timeout.Token;
        var running = new List<Process>();
        var pins = new Dictionary<int, string>();
        var runId = Guid.NewGuid();
        var pfxPassword = Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        var pendingPath = work.CreateSubdirectory("counter-a");
        var elapsed = Stopwatch.StartNew();
        Exception? originalFailure = null;
        try
        {
            foreach (var node in endpoints)
            {
                var id = node.NodeId;
                using var key = RSA.Create(2048);
                var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var names = new SubjectAlternativeNameBuilder();
                names.AddIpAddress(IPAddress.Loopback);
                request.CertificateExtensions.Add(names.Build());
                using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
                pins[id] = cert.GetCertHashString(HashAlgorithmName.SHA256);
                await File.WriteAllBytesAsync(Path.Combine(work.FullName, $"s{id}.pfx"), cert.Export(X509ContentType.Pfx, pfxPassword), token);
                var builder = new SqlConnectionStringBuilder(databases[id - 1].ConnectionString);
                await WriteAsync($"s{id}.json", new ServerOptions(id, dataset, endpoints, $"data/servers/s{id}",
                    new SqlOptions(builder.DataSource, builder.InitialCatalog, 15)), token);
            }
            using var adminKey = RSA.Create(2048);
            var adminRequest = new CertificateRequest("CN=de6-test-operator", adminKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var adminCert = adminRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
            string adminPath = Path.Combine(work.FullName, "admin.pfx");
            await File.WriteAllBytesAsync(adminPath, adminCert.Export(X509ContentType.Pfx, pfxPassword), token);
            var adminPins = new Dictionary<string, string> { ["test-operator"] = adminCert.GetCertHashString(HashAlgorithmName.SHA256) };
            var accounts = new[] { "A", "B", "C" }.Select(owner => ClientSessionManager.HashAccount(owner, owner, password)).ToArray();
            foreach (var id in pins.Keys)
                await WriteAsync($"tls{id}.json", new HostTlsOptions(Path.Combine(work.FullName, $"s{id}.pfx"),
                    pins.Where(p => p.Key != id).ToDictionary(), accounts, adminPins), token);

            if (remoteBootstrap)
            {
                await StartListeningAsync(1, closed: true);
                await StartListeningAsync(2, closed: true);
                await StartListeningAsync(3, closed: true);
                await Recover(new RecoveryOperatorRequest(runId, "Bootstrap", [1, 2, 3], adminPath, "test-operator", pins));
                await Task.Delay(1500, token);
                var bootstrapFactory = new TlsClientNodeConnectionFactory(endpoint => pins[endpoint.NodeId],
                    new ClientLoginRequest("A", password, dataset), "A");
                await using var bootstrapClient = await bootstrapFactory.ConnectAsync(endpoints[2], token);
                SqlTest.Require((await bootstrapClient.GetClusterStatusAsync(dataset, token)).Role == ClientNodeRole.PrimaryReady,
                    "Remote bootstrap did not activate the verified S3 primary.");
                Console.WriteLine("PASS remote bootstrap audits and activates three independent Host/SQL participants through admin TLS");
                return;
            }
            var prepare = Start(1, "--prepare-local-bootstrap");
            var prepareOut = prepare.StandardOutput.ReadToEndAsync(token);
            var prepareError = prepare.StandardError.ReadToEndAsync(token);
            await prepare.WaitForExitAsync(token);
            SqlTest.Require(prepare.ExitCode == 0, $"Bootstrap exited {prepare.ExitCode}. {await prepareOut} {await prepareError}");
            var primary = await StartListeningAsync(3);
            var factory = new TlsClientNodeConnectionFactory(endpoint => pins[endpoint.NodeId],
                new ClientLoginRequest("A", password, dataset), "A");
            await using var route = new ClientRouteManager(new(1, "A", dataset, endpoints, "data/clients/c1"), factory);
            await using var isolatedPrimary = await factory.ConnectAsync(endpoints[2], token);
            var unavailable = await isolatedPrimary.SendAsync(new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1,
                JsonSerializer.SerializeToElement(new { type = WireMessageTypes.Hold, tripId = 1, seatNo = 3 }), Guid.NewGuid()), token);
            var after = await SqlTest.Scalar(db3.ConnectionString, "SELECT LastAppliedIndex FROM dbo.NodeState");
            SqlTest.Require(unavailable.Payload.GetProperty("status").GetString() == "CLUSTER_NOT_READY" &&
                Convert.ToInt64(after) == 0, "Known loss of both backups must prevent local Apply.");
            await using (var lone = await factory.ConnectAsync(endpoints[2], token))
            {
                var blockedRead = await lone.SendAsync(new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1,
                    JsonSerializer.SerializeToElement(new { type = WireMessageTypes.GetSeats })), token);
                SqlTest.Require(blockedRead.Payload.GetProperty("status").GetString() == "CLUSTER_NOT_READY",
                    "Known loss of both backups must block authoritative reads as well.");
            }
            Console.WriteLine("PASS loss of both backups rejects mutation and reads before local Apply");
            var firstBackup = await StartListeningAsync(1);
            var survivor = await StartListeningAsync(2);
            await Task.Delay(1500, token); // Allow the closed availability gate to observe a verified backup.
            await using (var gateway = new SdkBookingGateway(new(1, "A", dataset, endpoints, "data/clients/c1"), "A",
                new FileClientPendingStore(Path.Combine(work.FullName, "k6"), dataset, "A"),
                new ClientRouteManager(new(1, "A", dataset, endpoints, "data/clients/c1"), factory)))
            {
                var board = await gateway.ReadSeatsAsync(token);
                var mine = await gateway.ReadMyReservationsAsync(token);
                SqlTest.Require(board.Seats.Count == 10 && board.DatasetId == mine.DatasetId && board.Epoch == mine.Epoch &&
                    board.AppliedIndex == mine.AppliedIndex, "K6 gateway does not understand the real Host read snapshots.");
            }
            Console.WriteLine("PASS K6 gateway reads direct snapshots from real TLS Hosts");
            using (var peerCertificate = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(work.FullName, "s1.pfx"),
                pfxPassword, X509KeyStorageFlags.UserKeySet))
            await using (var peerConnection = await TlsClientConnector.ConnectAsync(endpoints[2].Host, endpoints[2].PeerPort,
                pins[3], token, peerCertificate))
            {
                var attempt = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1,
                    JsonSerializer.SerializeToElement(new { type = "ADMIN_FREEZE", runId = Guid.NewGuid() }));
                await peerConnection.Channel.WriteFrameAsync(WireCodec.SerializeEnvelope(attempt), token);
                var denial = WireCodec.DeserializeEnvelope(await peerConnection.Channel.ReadFrameAsync(token));
                SqlTest.Require(denial.Payload.GetProperty("status").GetString() == "REJECTED",
                    "A normal node certificate obtained administrative access.");
            }
            Console.WriteLine("PASS peer certificate cannot enter the admin recovery path");


            var bookingId = Guid.NewGuid();
            var holdPayload = new { type = WireMessageTypes.Hold, tripId = 1, seatNo = 1 };
            var command = new CommandData(BookingAction.Hold, 1, 1, null);
            await using (var pending = new FileClientPendingStore(pendingPath.FullName, dataset, "A"))
                await pending.SaveBeforeSendAsync(new(dataset, bookingId, "A",
                    BookingCanonical.CommandHash(dataset, "A", command), command),
                    JsonSerializer.SerializeToUtf8Bytes(holdPayload), token);
            var hold = await SendAsync(holdPayload, bookingId);
            SqlTest.Require(hold.Payload.GetProperty("status").GetString() == "FINAL", "Standalone HOLD failed.");
            var reservationId = Guid.Parse(hold.Payload.GetProperty("result").GetProperty("reservationId").GetString()!);
            Guid confirmId = Guid.NewGuid();
            using var confirmBytes = JsonDocument.Parse(ReadModelCodec.WriteCanonicalCommand(new(BookingAction.Confirm, 1, 1, reservationId)));
            var confirm = await SendAsync(confirmBytes.RootElement, confirmId);
            SqlTest.Require(confirm.Payload.GetProperty("result").GetProperty("code").GetString() == ResultCodes.OkSold, "Standalone CONFIRM failed.");
            var confirmRetry = await SendAsync(new { type = WireMessageTypes.Confirm, tripId = 1, seatNo = 1, reservationId }, confirmId);
            SqlTest.Require(confirmRetry.Payload.GetProperty("result").GetRawText() == confirm.Payload.GetProperty("result").GetRawText(),
                "D-format retry of the same canonical N-format CONFIRM changed its original result.");
            Console.WriteLine("PASS SDK canonical CONFIRM N UUID reaches real TLS Hosts/SQL; D UUID retry deduplicates");
            var read = await SendAsync(new { type = WireMessageTypes.GetResult }, bookingId);
            SqlTest.Require(read.Payload.GetProperty("appliedIndex").GetInt64() == 2 &&
                Guid.Parse(read.Payload.GetProperty("result").GetProperty("reservationId").GetString()!) == reservationId,
                "GET_RESULT after CONFIRM did not return the original HOLD result.");
            await using (var pending = new FileClientPendingStore(pendingPath.FullName, dataset, "A"))
            {
                await using var restartedRoute = new ClientRouteManager(new(1, "A", dataset, endpoints, "data/clients/c1"), factory);
                var executor = new ClientCommandExecutor(pending, restartedRoute, dataset, "A");
                var recovered = await executor.ResolvePendingAsync(bookingId, token);
                SqlTest.Require(recovered.IsFinal && CanonicalProtocol.DeserializeBusinessResult(
                    recovered.ResultPayload!.Value.Span).ReservationId == reservationId &&
                    (await executor.RestorePendingAsync(token)).Count == 0,
                    "Counter restart did not resolve the original reservation without retrying the command.");
            }
            Console.WriteLine("PASS reopened counter store resolves original RequestId over TLS and clears pending");
            var hashes = await Task.WhenAll(databases.Select(db => SqlTest.Scalar(db.ConnectionString,
                "SELECT CONVERT(varchar(64),HeadHash,2) FROM dbo.NodeState WHERE LastAppliedIndex=2")));
            SqlTest.Require(hashes[2] is string && hashes.Take(2).Any(hash => Equals(hash, hashes[2])),
                "Primary head hash must match at least one backup after FINAL.");
            Console.WriteLine("PASS three standalone Hosts bootstrap from verified SQL manifests and serve HOLD / CONFIRM / GET_RESULT over TLS");

            Guid deniedId=Guid.NewGuid();
            var denied=await SendAsync(new {type=WireMessageTypes.Cancel,tripId=1,seatNo=1,reservationId=reservationId.ToString("N")},deniedId);
            SqlTest.Require(denied.Payload.GetProperty("status").GetString()=="FINAL" &&
                denied.Payload.GetProperty("result").GetProperty("code").GetString()==ResultCodes.TicketNotCancellable &&
                denied.Payload.GetProperty("result").GetProperty("reservationId").ValueKind==JsonValueKind.Null,
                "Real SDK/Host/SQL rejected a normal CANCEL-on-SOLD business result.");
            var deniedRetry=await SendAsync(new {type=WireMessageTypes.GetResult},deniedId);
            SqlTest.Require(deniedRetry.Payload.GetProperty("result").GetRawText()==denied.Payload.GetProperty("result").GetRawText(),
                "Business failure GET_RESULT changed the original result.");
            using (var statusDeadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                statusDeadline.CancelAfter(TimeSpan.FromSeconds(10));
                await using var statusConnection=await factory.ConnectAsync(endpoints[2],statusDeadline.Token);
                while ((await statusConnection.GetClusterStatusAsync(dataset,statusDeadline.Token)).FollowerLag!=0)
                    await Task.Delay(100,statusDeadline.Token);
            }
            Console.WriteLine("PASS CANCEL-on-SOLD is durable FINAL over TLS; fresh authenticated backup probes report zero lag");

            var contenders = await Task.WhenAll(Enumerable.Range(1, 3).Select(async clientId =>
            {
                var owner = ((char)('A' + clientId - 1)).ToString();
                var connectionFactory = new TlsClientNodeConnectionFactory(endpoint => pins[endpoint.NodeId],
                    new ClientLoginRequest(owner, password, dataset), owner);
                await using var client = new ClientRouteManager(new(clientId, owner, dataset, endpoints,
                    $"data/clients/c{clientId}"), connectionFactory);
                return await client.SendAsync(new ClientRequest(Guid.NewGuid(), JsonSerializer.SerializeToElement(
                    new { type = WireMessageTypes.Hold, tripId = 1, seatNo = 2 })), token);
            }));
            var codes = contenders.Select(reply => reply.Payload.GetProperty("result").GetProperty("code").GetString()).ToArray();
            SqlTest.Require(codes.Count(code => code == ResultCodes.OkHeld) == 1 &&
                codes.Count(code => code == ResultCodes.SeatBusy) == 2, "Exactly one of the three counters may HOLD the same seat.");
            Console.WriteLine("PASS three counter sessions race the same seat, one OK_HELD and two SEAT_BUSY");

            Guid cancelId;
            Guid cancelledReservation;
            byte[] cancelCanonical;
            await using (var pending = new FileClientPendingStore(pendingPath.FullName, dataset, "A"))
            {
                var executor = new ClientCommandExecutor(pending, route, dataset, "A");
                var holdCommand = new CommandData(BookingAction.Hold, 1, 4, null);
                Guid holdId = Guid.NewGuid();
                var held = await executor.ExecuteAsync(new(dataset, holdId, "A", BookingCanonical.CommandHash(dataset, "A", holdCommand), holdCommand),
                    ReadModelCodec.WriteCanonicalCommand(holdCommand), _ => null, token);
                cancelledReservation = Guid.Parse(held.Payload.GetProperty("result").GetProperty("reservationId").GetString()!);
                var cancelCommand = new CommandData(BookingAction.Cancel, 1, 4, cancelledReservation);
                cancelId = Guid.NewGuid();
                cancelCanonical = ReadModelCodec.WriteCanonicalCommand(cancelCommand);
                await pending.SaveBeforeSendAsync(new(dataset, cancelId, "A", BookingCanonical.CommandHash(dataset, "A", cancelCommand), cancelCommand), cancelCanonical, token);
                // The server applies CANCEL, but the client deliberately does not persist its response.
                using var cancelDocument = JsonDocument.Parse(cancelCanonical);
                var cancelled = await SendAsync(cancelDocument.RootElement, cancelId);
                SqlTest.Require(cancelled.Payload.GetProperty("result").GetProperty("code").GetString() == ResultCodes.OkCancelled,
                    "Canonical SDK CANCEL did not return FINAL OK_CANCELLED.");
            }
            var countBeforeResolve = Convert.ToInt64(await SqlTest.Scalar(db3.ConnectionString, "SELECT COUNT_BIG(*) FROM dbo.OperationLog"));
            await using (var reopened = new FileClientPendingStore(pendingPath.FullName, dataset, "A"))
            {
                var executor = new ClientCommandExecutor(reopened, route, dataset, "A");
                var resolution = await executor.ResolvePendingAsync(cancelId, token);
                SqlTest.Require(resolution.IsFinal && CanonicalProtocol.DeserializeBusinessResult(resolution.ResultPayload!.Value.Span).Code == ResultCodes.OkCancelled &&
                    (await executor.RestorePendingAsync(token)).Count == 0, "Restart did not resolve the original canonical CANCEL.");
            }
            var cancelRetry = await SendAsync(new { action = "CANCEL", tripId = 1, seatNo = 4,
                reservationId = cancelledReservation.ToString("D") }, cancelId);
            SqlTest.Require(cancelRetry.Payload.GetProperty("result").GetProperty("code").GetString() == ResultCodes.OkCancelled &&
                Convert.ToInt64(await SqlTest.Scalar(db3.ConnectionString, "SELECT COUNT_BIG(*) FROM dbo.OperationLog")) == countBeforeResolve &&
                Convert.ToString(await SqlTest.Scalar(db3.ConnectionString, "SELECT Status FROM dbo.Seats WHERE SeatNo=4")) == "AVAILABLE",
                "CANCEL retry changed projection or created a duplicate event.");
            Console.WriteLine("PASS SDK canonical CANCEL over real TLS/SQL, lost-response pending restart and N/D retry create one event");

            primary.Kill(entireProcessTree: true);
            await primary.WaitForExitAsync(token);
            var elected = false;
            while (await survivor.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (!line.StartsWith("Bully candidate S2", StringComparison.Ordinal)) continue;
                elected = true;
                break;
            }
            using var query = JsonDocument.Parse("{\"type\":\"HOLD\",\"tripId\":1,\"seatNo\":3}");
            await using var backupConnection = await factory.ConnectAsync(endpoints[1], token);
            var reply = await backupConnection.SendAsync(new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1,
                query.RootElement, Guid.NewGuid()), token);
            SqlTest.Require(elected && reply.Payload.GetProperty("status").GetString() == "CLUSTER_NOT_READY",
                "Bully may record a candidate but must not grant writes by itself.");
            Console.WriteLine("PASS primary loss elects S2 without granting writes");

            var promotionRun = Guid.NewGuid();
            var promotion = new RecoveryOperatorRequest(promotionRun, "Promotion", [1, 2], adminPath,
                "test-operator", pins, CandidateNodeId: 2, FenceEvidenceReference: "test-killed-s3-process");
            try
            {
                await Recover(promotion with { FenceEvidenceReference = null });
                throw new Exception("Promotion accepted missing physical fence evidence.");
            }
            catch (UnauthorizedAccessException) { }
            Console.WriteLine("PASS remote promotion refuses missing physical fence evidence and keeps participants closed");
            try
            {
                await Recover(promotion, (action, id) => action == "ADMIN_STAGE" && id == 1
                    ? throw new IOException("Injected interruption after the first durable stage") : Task.CompletedTask);
                throw new Exception("Recovery stage interruption did not execute.");
            }
            catch (IOException) { }
            string checkpointFile = Path.Combine(work.FullName, promotionRun.ToString("N") + ".json.checkpoint.json");
            string checkpointJson = await File.ReadAllTextAsync(checkpointFile, token);
            await File.WriteAllTextAsync(checkpointFile, checkpointJson, new System.Text.UTF8Encoding(true), token);
            await Recover(promotion);
            Console.WriteLine("PASS interrupted remote manifest staging resumes the exact same RunId without changing the plan");
            await Task.Delay(1500, token);
            await route.RefreshPrimaryAsync(token);
            var afterPromotion = await SendAsync(new { type = WireMessageTypes.GetResult }, bookingId);
            SqlTest.Require(afterPromotion.Payload.GetProperty("status").GetString() == "FINAL" &&
                Guid.Parse(afterPromotion.Payload.GetProperty("result").GetProperty("reservationId").GetString()!) == reservationId,
                "Promotion lost the original FINAL result.");
            var extra = await SendAsync(new { type = WireMessageTypes.Hold, tripId = 1, seatNo = 3 }, Guid.NewGuid());
            SqlTest.Require(extra.Payload.GetProperty("status").GetString() == "FINAL", "Promoted primary cannot replicate.");
            Console.WriteLine("PASS authenticated remote promotion preserves FINAL and serves a new replicated command");

            var returning = await StartListeningAsync(3, closed: true);
            await Recover(new RecoveryOperatorRequest(Guid.NewGuid(), "CatchUp", [2, 3], adminPath,
                "test-operator", pins, SourceNodeId: 2, ReturningNodeId: 3));
            var rejoined = await SqlTest.Scalar(db3.ConnectionString, "SELECT CONVERT(varchar(64),HeadHash,2) FROM dbo.NodeState");
            var current = await SqlTest.Scalar(db2.ConnectionString, "SELECT CONVERT(varchar(64),HeadHash,2) FROM dbo.NodeState");
            SqlTest.Require(Equals(rejoined, current), "Rejoin did not replay the exact frozen primary history.");
            Console.WriteLine("PASS admin catch-up replays historical bytes over authenticated peer TLS and matches SQL head hash");

            // Restart both participants without inferring serving permission from persisted authority.
            survivor.Kill(entireProcessTree: true); returning.Kill(entireProcessTree: true);
            await Task.WhenAll(survivor.WaitForExitAsync(token), returning.WaitForExitAsync(token));
            var restartedPrimary = await StartListeningAsync(2, closed: true);
            var restartedBackup = await StartListeningAsync(3, closed: true);
            await Recover(new RecoveryOperatorRequest(Guid.NewGuid(), "Rejoin", [2, 3], adminPath,
                "test-operator", pins, SourceNodeId: 2, ReturningNodeId: 3));
            await Task.Delay(1500, token);
            await route.RefreshPrimaryAsync(token);
            SqlTest.Require((await SendAsync(new { type = WireMessageTypes.GetResult }, bookingId)).Payload
                .GetProperty("status").GetString() == "FINAL", "Full restart failed to preserve the FINAL request.");
            Console.WriteLine("PASS full participant restart stays closed until verified recovery, preserving FINAL");

            restartedPrimary.Kill(entireProcessTree: true);
            await restartedPrimary.WaitForExitAsync(token);
            while (await restartedBackup.StandardOutput.ReadLineAsync(token) is { } candidateLine)
                if (candidateLine.StartsWith("Bully candidate S3 at epoch 2", StringComparison.Ordinal)) break;
            restartedBackup.Kill(entireProcessTree: true);
            await restartedBackup.WaitForExitAsync(token);
            bool candidateRestarted = false;
            while (await firstBackup.StandardOutput.ReadLineAsync(token) is { } candidateLine)
            {
                if (!candidateLine.StartsWith("Bully candidate S1 at epoch 2", StringComparison.Ordinal)) continue;
                candidateRestarted = true;
                break;
            }
            await using var onlySurvivor = await factory.ConnectAsync(endpoints[0], token);
            var lastStatus = await onlySurvivor.GetClusterStatusAsync(dataset, token);
            SqlTest.Require(candidateRestarted && lastStatus.Role != ClientNodeRole.PrimaryReady,
                "Candidate loss failed to start a new round or incorrectly granted serving.");
            Console.WriteLine("PASS epoch change rebuilds Bully; candidate loss elects a surviving candidate without granting serving");


            async Task Recover(RecoveryOperatorRequest request, Func<string, int, Task>? afterAction = null)
            {
                string file = request.RunId.ToString("N") + ".json";
                await WriteAsync(file, request, token);
                string? previous = Environment.GetEnvironmentVariable("DE6_ADMIN_CERTIFICATE_PASSWORD");
                try
                {
                    Environment.SetEnvironmentVariable("DE6_ADMIN_CERTIFICATE_PASSWORD", pfxPassword);
                    await RecoveryOperator.RunAsync(ConfigurationFile.ReadServer(Path.Combine(work.FullName, "s1.json")),
                        Path.Combine(work.FullName, file), token, afterAction);
                }
                finally { Environment.SetEnvironmentVariable("DE6_ADMIN_CERTIFICATE_PASSWORD", previous); }
            }


            async Task<ClientEnvelope> SendAsync(object body, Guid id) =>
                await route.SendAsync(new ClientRequest(id, JsonSerializer.SerializeToElement(body)), token);

            async Task<Process> StartListeningAsync(int id, bool closed = false)
            {
                var process = Start(id, closed ? "" : "--activate-local-bootstrap");
                var errors = process.StandardError.ReadToEndAsync(token);
                while (await process.StandardOutput.ReadLineAsync(token) is { } line)
                    if (line.StartsWith("TLS listeners active", StringComparison.Ordinal)) return process;
                throw new InvalidOperationException($"S{id} exited before serving. {await errors}");
            }
        }
        catch (Exception error)
        {
            originalFailure = error;
            Console.Error.WriteLine($"Standalone scenario failed after {elapsed.Elapsed.TotalSeconds:F1}s: {error}");
            throw;
        }
        finally
        {
            try
            {
                foreach (var process in running)
                {
                    try
                    {
                        if (!process.HasExited) process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    }
                    finally { process.Dispose(); }
                }
                foreach (var file in work.EnumerateFiles()) await DeleteTestFileAsync(file);
                var datasetDirectory = new DirectoryInfo(Path.Combine(pendingPath.FullName, dataset.ToString("N")));
                var ownerDirectory = new DirectoryInfo(Path.Combine(datasetDirectory.FullName, Convert.ToHexString(SHA256.HashData("A"u8))));
                if (ownerDirectory.Exists)
                {
                    foreach (var file in ownerDirectory.EnumerateFiles()) await DeleteTestFileAsync(file);
                    ownerDirectory.Delete();
                }
                if (datasetDirectory.Exists) datasetDirectory.Delete();
                var k6Path = Path.Combine(work.FullName, "k6");
                if (!Path.GetFullPath(k6Path).StartsWith(work.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Test cleanup escaped its own temporary directory.");
                if (Directory.Exists(k6Path)) Directory.Delete(k6Path, recursive: true);
                foreach (var file in pendingPath.EnumerateFiles()) await DeleteTestFileAsync(file);
                pendingPath.Delete();
                work.Delete();
            }
            catch (Exception cleanupError) when (originalFailure is not null)
            {
                Console.Error.WriteLine($"Standalone cleanup also failed; preserving the original scenario failure: {cleanupError.Message}");
            }
        }

        async Task DeleteTestFileAsync(FileInfo file)
        {
            if (!Path.GetFullPath(file.FullName).StartsWith(work.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Test cleanup escaped its temporary directory.");
            for (int attempt = 0; ; attempt++)
            {
                try { file.Delete(); return; }
                catch (IOException) when (attempt < 19) { await Task.Delay(100); }
            }
        }

        Task WriteAsync<T>(string file, T value, CancellationToken cancellation) =>
            File.WriteAllTextAsync(Path.Combine(work.FullName, file), JsonSerializer.Serialize(value),
                new System.Text.UTF8Encoding(true), cancellation);

        Process Start(int id, string action)
        {
            var dotnet = Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),
                "../../..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
            var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = work.FullName };
            start.Environment["DE6_HOST_TLS_CONFIG"] = Path.Combine(work.FullName, $"tls{id}.json");
            start.Environment["DE6_TLS_CERTIFICATE_PASSWORD"] = pfxPassword;
            var host = typeof(HostPersistence).Assembly.Location;
            foreach (var argument in new[] { host, "--config", Path.Combine(work.FullName, $"s{id}.json") })
                start.ArgumentList.Add(argument);
            if (action.Length > 0) { start.ArgumentList.Add(action); start.ArgumentList.Add(runId.ToString("D")); }
            var child = Process.Start(start) ?? throw new InvalidOperationException($"Cannot start Host S{id}.");
            running.Add(child);
            return child;
        }
    }
}
