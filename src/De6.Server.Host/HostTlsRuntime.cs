using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Cluster.Replication;
using De6.Contracts;
using De6.Transport.Tcp;

namespace De6.Server.Host;

internal sealed record HostTlsOptions(string CertificatePath, Dictionary<int, string> PeerPins, ClientAccount[] Accounts,
    Dictionary<string, string>? AdminPins = null)
{
    public static HostTlsOptions Load(string path) =>
        JsonSerializer.Deserialize<HostTlsOptions>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new InvalidDataException("Host TLS configuration is empty.");
}

internal static class HostTlsRuntime
{
    internal static bool ObserveBackupResponse(JsonElement payload, int nodeId, AcceptedAuthority authority,
        long stableIndex, FollowerProgressTracker progress)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("epoch", out var epoch) || epoch.ValueKind != JsonValueKind.Number ||
            !epoch.TryGetInt64(out var actualEpoch) || actualEpoch != authority.Epoch ||
            !payload.TryGetProperty("acceptedLeaderId", out var leader) || leader.ValueKind != JsonValueKind.Number ||
            !leader.TryGetInt32(out var actualLeader) || actualLeader != authority.LeaderId ||
            !payload.TryGetProperty("localAppliedIndex", out var index) || index.ValueKind != JsonValueKind.Number ||
            !index.TryGetInt64(out var appliedIndex) || appliedIndex < 0)
        {
            progress.Forget(nodeId, authority);
            return false;
        }

        progress.Observe(nodeId, authority, appliedIndex);
        return appliedIndex == stableIndex && payload.TryGetProperty("status", out var status) &&
            status.ValueKind == JsonValueKind.String && status.GetString() == "OK";
    }

    public static async Task RunAsync(ServerOptions options, HostPersistence persistence, HostTlsOptions tls,
        SqlStoreOptions sql, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tls.CertificatePath);
        var local = options.Nodes.Single(n => n.NodeId == options.NodeId);
        var remote = options.Nodes.Where(n => n.NodeId != options.NodeId).ToArray();
        if (tls.PeerPins is null || !remote.Select(n => n.NodeId).Order().SequenceEqual(tls.PeerPins.Keys.Order()))
            throw new InvalidDataException("Provision a certificate pin for each remote peer.");
        if (tls.Accounts is null || !tls.Accounts.Select(a => a.OwnerId).Distinct().Order().SequenceEqual(new[] { "A", "B", "C" }))
            throw new InvalidDataException("Provision accounts for counters A, B and C.");

        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(tls.CertificatePath,
            Environment.GetEnvironmentVariable("DE6_TLS_CERTIFICATE_PASSWORD"),
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet);
        if (!certificate.HasPrivateKey) throw new InvalidDataException("Host TLS certificate needs a private key.");
        var pins = new Dictionary<int, string>(tls.PeerPins)
        {
            [options.NodeId] = certificate.GetCertHashString(HashAlgorithmName.SHA256)
        };
        var authenticator = new PeerCertificateAuthenticator(options.NodeId, pins);
        var adminPins = (tls.AdminPins ?? new Dictionary<string, string>()).ToDictionary(
            pair => pair.Value.Replace(":", "").Replace(" ", "").ToUpperInvariant(), pair => pair.Key);
        if (adminPins.Any(pair => pair.Key.Length != 64 || pair.Key.Any(c => !Uri.IsHexDigit(c)) ||
            string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Length > 32 || pair.Value.Contains('|')) ||
            pins.Values.Any(pin => adminPins.ContainsKey(pin.Replace(":", "").Replace(" ", "").ToUpperInvariant())))
            throw new InvalidDataException("Admin certificates must have valid pins distinct from every peer certificate.");
        var progress = new FollowerProgressTracker(remote.Select(n => n.NodeId));
        var peers = remote.Select(n => new TlsPeer(n, options, tls.PeerPins[n.NodeId], certificate, progress)).ToArray();
        await using var coordinator = persistence.CreateCoordinator(peers, HasEligibleBackupAsync);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sqlHealthy = 1;
        var clientDispatcher = new ClientRequestDispatcher(options.DatasetId, options.NodeId, persistence.Control,
            coordinator, new ClientSessionManager(tls.Accounts), () => Volatile.Read(ref sqlHealthy) == 1,
            followerLag: () =>
            {
                var state = persistence.Control.Snapshot;
                return state.AcceptedAuthority is { } authority && authority.LeaderId == options.NodeId &&
                    state.Role is ServingRole.PrimaryReady or ServingRole.BackupUnavailable
                    ? progress.GetMaximumLag(authority, state.LastAppliedIndex) : null;
            });
        var election = new HostElectionWorker(persistence.Control, options.Nodes, async (id, payload, token) =>
        {
            await peers.Single(peer => peer.TargetNodeId == id).ExchangeAsync(payload, token).ConfigureAwait(false);
        });
        var recovery = new RecoveryAdminDispatcher(persistence, (id, payload, token) =>
            peers.Single(peer => peer.TargetNodeId == id).ExchangeAsync(payload, token),
            Path.Combine(options.DataDirectory, "archives"));
        var peerDispatcher = new PeerRequestDispatcher(options.NodeId, options.DatasetId, persistence.Receiver,
            () => persistence.Control.Snapshot, async (type, envelope, identity, token) =>
                await recovery.HandlePeerAsync(type, envelope, identity, token).ConfigureAwait(false) ??
                await election.HandleAsync(type, envelope, identity, token).ConfigureAwait(false));
        var address = IPAddress.TryParse(local.Host, out var ip)
            ? ip : (await Dns.GetHostAddressesAsync(local.Host, AddressFamily.InterNetwork, stop.Token)).First();
        using var clientListener = new TcpListener(address, local.ClientPort);
        using var peerListener = new TcpListener(address, local.PeerPort);
        clientListener.Start();
        peerListener.Start();
        Console.WriteLine($"TLS listeners active on S{options.NodeId}, client {local.ClientPort}, peer {local.PeerPort}.");

        var endpoints = new[]
        {
            ListenAsync(clientListener, false, stop.Token), ListenAsync(peerListener, true, stop.Token),
            MonitorSqlAsync(stop.Token), election.RunAsync(stop.Token), MonitorBackupsAsync(stop.Token)
        };
        try { await await Task.WhenAny(endpoints).ConfigureAwait(false); }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(endpoints).ConfigureAwait(false);
        }

        async Task<bool> HasEligibleBackupAsync(AcceptedAuthority authority, long stableIndex, CancellationToken token)
        {
            var probes = peers.Select(peer => peer.IsReadyAsync(authority.Epoch, stableIndex, token)).ToList();
            while (probes.Count > 0)
            {
                var completed = await Task.WhenAny(probes).ConfigureAwait(false);
                if (await completed.ConfigureAwait(false)) return true;
                probes.Remove(completed);
            }
            token.ThrowIfCancellationRequested();
            return false;
        }

        async Task MonitorBackupsAsync(CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    var snapshot = persistence.Control.Snapshot;
                    if (snapshot.Role is not (De6.Cluster.Control.ServingRole.PrimaryReady or
                        De6.Cluster.Control.ServingRole.BackupUnavailable) || snapshot.AcceptedAuthority is not { } authority)
                        continue;
                    bool available = await HasEligibleBackupAsync(authority, snapshot.StableIndex, token).ConfigureAwait(false);
                    persistence.Control.ReportBackupAvailability(authority, snapshot.StableIndex, available);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        async Task ListenAsync(TcpListener listener, bool peerPort, CancellationToken token)
        {
            var connections = new List<Task>();
            try
            {
                while (!token.IsCancellationRequested)
                {
                    connections.RemoveAll(t => t.IsCompletedSuccessfully);
                    if (connections.Count >= 128)
                    {
                        var done = await Task.WhenAny(connections).WaitAsync(token).ConfigureAwait(false);
                        connections.Remove(done);
                        await done.ConfigureAwait(false);
                    }
                    var tcp = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                    connections.Add(HandleAsync(tcp, peerPort, token));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally { await Task.WhenAll(connections).ConfigureAwait(false); }
        }

        async Task HandleAsync(TcpClient tcp, bool peerPort, CancellationToken token)
        {
            using (tcp)
            {
                AuthenticatedPeerIdentity? identity = null;
                string? operatorId = null;
                await using var ssl = peerPort
                    ? new SslStream(tcp.GetStream(), false, (_, presented, _, _) =>
                    {
                        if (presented is null) return false;
                        using var remoteCertificate = X509CertificateLoader.LoadCertificate(presented.GetRawCertData());
                        if (adminPins.TryGetValue(remoteCertificate.GetCertHashString(HashAlgorithmName.SHA256), out var admin) &&
                            remoteCertificate.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
                            remoteCertificate.NotAfter.ToUniversalTime() >= DateTime.UtcNow)
                        { operatorId = admin; return true; }
                        try { identity = authenticator.Authenticate(remoteCertificate, DateTimeOffset.UtcNow); return true; }
                        catch (UnauthorizedAccessException) { return false; }
                    })
                    : new SslStream(tcp.GetStream());
                try
                {
                    using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
                    handshake.CancelAfter(TimeSpan.FromSeconds(10));
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = certificate, ClientCertificateRequired = peerPort,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                    }, handshake.Token).ConfigureAwait(false);
                    await using var channel = new StreamFrameChannel(ssl, leaveOpen: true);
                    if (peerPort)
                    {
                        if (operatorId is not null)
                            await recovery.HandleConnectionAsync(channel, operatorId, token).ConfigureAwait(false);
                        else if (identity is not null)
                            await peerDispatcher.HandleConnectionAsync(channel, identity, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await clientDispatcher.HandleConnectionAsync(channel, token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException or AuthenticationException or SocketException or
                    OperationCanceledException or JsonException or InvalidOperationException or FormatException or ArgumentException or
                    UnauthorizedAccessException or KeyNotFoundException or InvalidDataException)
                {
                    // Log metadata only: exception messages and request bodies may contain secrets.
                    if (!(ex is OperationCanceledException && token.IsCancellationRequested))
                        Console.Error.WriteLine(JsonSerializer.Serialize(new { category = "connection_closed",
                            nodeId = options.NodeId, port = peerPort ? "peer" : "client",
                            exceptionType = ex.GetType().Name }));
                }
            }
        }

        async Task MonitorSqlAsync(CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        await new SqlStorageHealth().ProbeAsync(sql, token).ConfigureAwait(false);
                        Volatile.Write(ref sqlHealthy, 1);
                    }
                    catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidDataException)
                    {
                        if (Interlocked.Exchange(ref sqlHealthy, 0) == 1)
                            Console.Error.WriteLine($"S{options.NodeId} SQL health check failed ({ex.GetType().Name}). Serving gate closed.");
                        persistence.Control.Block("SQL_HEALTH_CHECK_FAILED");
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }

    private sealed class TlsPeer(NodeEndpoint endpoint, ServerOptions local, string pin, X509Certificate2 certificate,
        FollowerProgressTracker progress) : IPeerChannel
    {
        public int TargetNodeId => endpoint.NodeId;

        public async Task<bool> IsReadyAsync(long epoch, long stableIndex, CancellationToken cancellationToken)
        {
            try
            {
                var response = await ExchangeAsync(new { type = WireMessageTypes.CheckBackup, epoch, appliedIndex = stableIndex },
                    cancellationToken).ConfigureAwait(false);
                return ObserveBackupResponse(response.Payload, TargetNodeId, new(epoch, local.NodeId), stableIndex, progress);
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or
                OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException)
            {
                progress.Forget(TargetNodeId, new(epoch, local.NodeId));
                return false;
            }
        }

        public async Task<ClientEnvelope> ExchangeAsync(object payload, CancellationToken cancellationToken)
        {
            if (JsonSerializer.SerializeToElement(payload).GetProperty("type").GetString() == WireMessageTypes.Heartbeat &&
                await DemoFaults.HitAsync("Heartbeat", null, TargetNodeId, cancellationToken).ConfigureAwait(false))
                throw new IOException("Demo heartbeat dropped.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await using var tls = await TlsClientConnector.ConnectAsync(endpoint.Host, endpoint.PeerPort, pin,
                deadline.Token, certificate).ConfigureAwait(false);
            var request = new ClientEnvelope(1, local.DatasetId, Guid.NewGuid(), Guid.NewGuid(), local.NodeId,
                JsonSerializer.SerializeToElement(payload));
            await tls.Channel.WriteFrameAsync(WireCodec.SerializeEnvelope(request), deadline.Token).ConfigureAwait(false);
            var response = WireCodec.DeserializeEnvelope(await tls.Channel.ReadFrameAsync(deadline.Token).ConfigureAwait(false));
            if (response.DatasetId != local.DatasetId || response.SenderId != TargetNodeId ||
                response.CorrelationId != request.CorrelationId)
                throw new InvalidDataException("Peer reply does not match the request.");
            return response;
        }

        public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry, TimeSpan timeout, CancellationToken token) =>
            (await SendAppendApplyDetailedAsync(entry, timeout, token).ConfigureAwait(false)).Receipt;

        public async Task<PeerAppendResponse> SendAppendApplyDetailedAsync(PersistedEvent persistedEvent, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            if (DemoFaults.Enabled && await DemoFaults.HitAsync("Append", BookingEventCodec.Decode(persistedEvent).RequestId, TargetNodeId, cancellationToken).ConfigureAwait(false))
                throw new IOException("Demo APPEND dropped.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            await using var tls = await TlsClientConnector.ConnectAsync(endpoint.Host, endpoint.PeerPort, pin,
                deadline.Token, certificate).ConfigureAwait(false);
            var channel = new NetworkPeerChannel(TargetNodeId, local.NodeId, local.DatasetId, tls.Channel);
            return await channel.SendAppendApplyDetailedAsync(persistedEvent, timeout, deadline.Token).ConfigureAwait(false);
        }
    }
}
