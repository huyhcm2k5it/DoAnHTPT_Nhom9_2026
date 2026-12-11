using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Booking.Persistence;
using De6.Contracts;
using Microsoft.Data.SqlClient;

namespace De6.Demo;

public static class DemoLan
{
    public static string EvidenceRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChatGPT", "Phân tán", "LanDemo");
    public static string NetworkFingerprint(DemoProfile p) => Convert.ToHexString(SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(string.Join("\n", p.Nodes.OrderBy(n => n.Id)
            .Select(n => $"{n.Id}|{IPAddress.Parse(n.Host)}|{n.ClientPort}|{n.PeerPort}|{n.AgentPort}|{n.Pin}")))));

    public static void RequireAgentMatch(DemoProfile p, int id, JsonElement status)
    {
        if (!status.TryGetProperty("lanSessionId", out var session) || session.GetString() != p.LanSessionId)
            throw new InvalidDataException($"S{id} đang dùng phiên LAN khác. Chọn đúng gói của cùng phiên trên cả ba máy.");
        if (!status.TryGetProperty("networkSha256", out var network) || network.GetString() != NetworkFingerprint(p))
            throw new InvalidDataException($"S{id} có bảng IP/cổng/chứng chỉ khác máy điều phối. Dừng Agent rồi nhập cùng bảng IP bằng Run-S{id}.");
    }

    public static bool IsId(string value) => value.Length == 12 && value.All(Uri.IsHexDigit);
    public static void Validate(DemoProfile p, string path)
    {
        if (p.DatasetId == Guid.Empty || !IsId(p.ProfileId) || p.Nodes.Length != 3 ||
            !p.Nodes.Select(n => n.Id).Order().SequenceEqual(new[] { 1, 2, 3 }) ||
            !Path.GetFullPath(p.Path).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid demo profile identity.");
        if (p.Mode is not ("LOCAL" or "LAN" or "LAN_NODE" or "LAN_MONITOR")) throw new InvalidDataException("Unknown demo mode.");
        foreach (var n in p.Nodes)
        {
            if (!IPAddress.TryParse(n.Host, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.Broadcast) || ip.GetAddressBytes()[0] >= 224 ||
                new[] { n.ClientPort, n.PeerPort, n.AgentPort }.Any(v => v is < 1024 or > 65535)) throw new InvalidDataException("Use concrete IPv4 endpoints and valid ports.");
            if (p.Mode == "LOCAL" && (!IPAddress.IsLoopback(ip) || n.Database != $"De6_DemoCtl_{p.ProfileId}_S{n.Id}")) throw new InvalidDataException("Invalid local isolation.");
            if (p.Mode is "LAN" or "LAN_NODE" && n.Database != $"De6_DemoLan_{p.ProfileId}_S{n.Id}") throw new InvalidDataException("Invalid LAN isolation.");
        }
        var endpoints = p.Nodes.SelectMany(n => new[] { (n.Host, n.ClientPort), (n.Host, n.PeerPort), (n.Host, n.AgentPort) }).ToArray();
        if (endpoints.Distinct().Count() != 9) throw new InvalidDataException("Demo endpoints overlap.");
        if (p.Mode != "LAN_MONITOR" && !p.EnableFaults) throw new InvalidDataException("Controlled demo profile must explicitly enable faults.");
        if (p.Mode == "LAN_MONITOR" && p.EnableFaults) throw new InvalidDataException("Monitor profile cannot authorize faults.");
        if (p.Mode is "LAN" or "LAN_NODE" && (p.LanSessionId is null || !IsId(p.LanSessionId))) throw new InvalidDataException("LAN session identity required.");
        if (p.Mode is "LAN" or "LAN_NODE" && p.ProfileId != p.LanSessionId && (p.AgentDatasetId is null || p.AgentDatasetId == Guid.Empty || p.AgentDatasetId == p.DatasetId)) throw new InvalidDataException("Each LAN case requires a new business dataset and a separate agent session.");
        if (p.Mode == "LAN_NODE" && (p.LocalNodeId is null or < 1 or > 3 || p.SqlServer != @"lpc:.\SQLEXPRESS")) throw new InvalidDataException("LAN agent requires one node and local SQL.");
        if (p.Nodes.Any(n => n.Pin.Length != 64 || !n.Pin.All(Uri.IsHexDigit))) throw new InvalidDataException("Missing server certificate pin.");
        if (p.Mode != "LAN_MONITOR" && (p.AdminPin.Length != 64 || !p.AdminPin.All(Uri.IsHexDigit) || p.Nodes.Any(n => n.Pin == p.AdminPin))) throw new InvalidDataException("Operator certificate must be distinct from node certificates.");
    }

    // Produces files only. SQL is created on each node, on explicit Prepare case.
    public static DemoProfile Export(string repository, string root, NodeEndpoint[] endpoints, int agentPort = 9200)
    {
        var id = Guid.NewGuid().ToString("N")[..12]; var dataset = Guid.NewGuid();
        var session = Path.GetFullPath(Path.Combine(root, id)); var controller = Path.Combine(session, "controller"); Directory.CreateDirectory(controller);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var accounts = new[] { "A", "B", "C", "D" }.ToDictionary(x => x, _ => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)));
        if (endpoints.Length != 3 || !endpoints.Select(n => n.NodeId).Order().SequenceEqual(new[] { 1, 2, 3 })) throw new ArgumentException("Exactly three endpoints required.");
        var nodes = endpoints.OrderBy(n => n.NodeId).Select(n => new DemoNode(n.NodeId, n.Host, n.ClientPort, n.PeerPort, agentPort, $"De6_DemoLan_{id}_S{n.NodeId}",
            Path.Combine(controller, $"s{n.NodeId}.json"), Path.Combine(controller, $"c{n.NodeId}.json"), "", "", new string('0', 64))).ToArray();
        var p = new DemoProfile(dataset, id, controller, Path.GetFullPath(repository), @"lpc:.\SQLEXPRESS", password, Path.Combine(controller, "operator.pfx"), new string('1', 64), accounts, nodes, true, "LAN", null, id);
        Validate(p, p.Path); // Reject unsafe addresses/port overlap before generating keys.
        p = p with { AdminPin = Certificate("de6-lan-operator", p.AdminCertificate, password, null) };
        var hashed = accounts.Select(pair => { var salt = RandomNumberGenerator.GetBytes(16); return new { username = pair.Key, ownerId = pair.Key, salt = Convert.ToBase64String(salt), passwordHash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(pair.Value, salt, 600000, HashAlgorithmName.SHA256, 32)) }; }).ToArray();
        foreach (var n in nodes)
        {
            var package = Path.Combine(session, $"S{n.Id}"); Directory.CreateDirectory(package);
            var certificate = Path.Combine(package, $"s{n.Id}.pfx"); var pin = Certificate("de6-lan-s" + n.Id, certificate, password, n.Host);
            nodes[n.Id - 1] = n with { Certificate = certificate, Pin = pin };
        }
        p = p with { Nodes = nodes }; WriteConfigs(p); DemoJson.Save(p.Path, p);
        foreach (var n in nodes)
        {
            var package = Path.GetDirectoryName(n.Certificate)!;
            string owner = ((char)('A' + n.Id - 1)).ToString();
            // C remains required by the existing pending-recovery worker.
            // Each node also receives only its own benchmark counter credential.
            var nodeAccounts = new Dictionary<string,string> { ["C"] = accounts["C"] };
            nodeAccounts[owner] = accounts[owner];
            var copy = Rebase(p, package, repository, "LAN_NODE", n.Id) with { Accounts = nodeAccounts };
            DemoJson.Save(copy.Nodes[n.Id - 1].TlsConfig, new
            {
                certificatePath = copy.Nodes[n.Id - 1].Certificate,
                peerPins = nodes.Where(x => x.Id != n.Id).ToDictionary(x => x.Id, x => x.Pin),
                accounts = hashed,
                adminPins = new Dictionary<string, string> { { "demo-operator", p.AdminPin } }
            });
            WriteConfigs(copy); DemoJson.Save(copy.Path, copy);
            File.WriteAllText(Path.Combine(package, "README.txt"), $"Node S{n.Id}. Keep this package private and copy ONLY this S{n.Id} folder to its laptop.\nS1/S2: double-click Run-S{n.Id}.cmd in the updated repository and choose this folder. S3: use Run-S3.cmd with controller/profile.json of the same session.\nAll laptops enter the same current S1/S2/S3 IP table. The launcher builds/caches the exact S3 commit with SDK 10.0.404 and verifies source/DLL hashes; do not copy or edit individual DLLs.\nFirst start imports secrets-transfer.json using the separate transfer password. Later IP changes keep certificates and pins. Stop the old case and Agent before changing IPs.\nSQL remains local. Agent TCP {n.AgentPort}; client {n.ClientPort}; peer {n.PeerPort} must be reachable on the demo network. No database is deleted. See docs/operations/LAN_QUICKSTART.md.\n");
        }
        var manifest = Path.Combine(controller, "source-manifest.json");
        DemoSourceVersion.Capture(repository, manifest);
        foreach (var n in nodes) File.Copy(manifest, Path.Combine(session, $"S{n.Id}", "source-manifest.json"));
        return p;
    }
    // Update only network endpoints. The session, dataset, pins, keys, accounts and SQL are preserved.
    // Stop the local Agent/Host before calling this; old case profiles remain evidence for their original network.
    public static DemoProfile Readdress(string profilePath, string[] hosts)
    {
        var current = DemoProfile.Load(profilePath);
        if (current.Mode is not ("LAN" or "LAN_NODE") || current.ProfileId != current.LanSessionId)
            throw new InvalidOperationException("Select a LAN session profile, not an existing business case.");
        if (hosts.Length != 3) throw new ArgumentException("Provide S1, S2 and S3 IPv4 addresses.", nameof(hosts));
        var updated = current with { Nodes = current.Nodes.Select(n => n with { Host = hosts[n.Id - 1].Trim() }).ToArray() };
        Validate(updated, updated.Path);
        bool changed = !current.Nodes.Select(n => n.Host).SequenceEqual(updated.Nodes.Select(n => n.Host));

        var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        if (changed && listeners.Any(e => updated.Nodes.Any(n => new[] { n.AgentPort, n.ClientPort, n.PeerPort }.Contains(e.Port) &&
                (e.Address.Equals(IPAddress.Any) || e.Address.Equals(IPAddress.IPv6Any) ||
                 e.Address.ToString() == n.Host || e.Address.ToString() == current.Nodes[n.Id - 1].Host))))
            throw new InvalidOperationException("Stop the local LAN Agent/Host before changing IP addresses.");

        var certificates = current.Mode == "LAN_NODE"
            ? new[] { current.Nodes.Single(n => n.Id == current.LocalNodeId) }
            : current.Nodes;
        foreach (var node in certificates)
        {
            using var cert = X509CertificateLoader.LoadPkcs12FromFile(node.Certificate, current.Password, X509KeyStorageFlags.UserKeySet);
            if (DateTime.UtcNow < cert.NotBefore.ToUniversalTime() || DateTime.UtcNow >= cert.NotAfter.ToUniversalTime())
                throw new InvalidDataException($"Chứng chỉ S{node.Id} chưa có hiệu lực hoặc đã hết hạn. Kiểm tra đồng hồ và gói LAN.");
            if (cert.GetCertHashString(HashAlgorithmName.SHA256) != node.Pin ||
                !cert.MatchesHostname($"de6-lan-s{node.Id}", allowWildcards: false, allowCommonName: false))
                throw new InvalidDataException($"S{node.Id} certificate predates stable TLS identity. Create one new LAN session with the updated release.");
        }
        if (!changed) return current;
        DemoJson.Save(updated.Path, updated);
        WriteConfigs(updated);
        return updated;
    }

    public static DemoProfile Install(string profilePath, string repository, int nodeId, string[]? hosts = null)
    {
        var raw = DemoJson.Read<DemoProfile>(profilePath);
        if (raw.Mode != "LAN_NODE" || raw.LocalNodeId != nodeId) throw new InvalidDataException("Package belongs to a different node.");
        var p = Rebase(raw, Path.GetDirectoryName(Path.GetFullPath(profilePath))!, repository, "LAN_NODE", nodeId);
        if (hosts is not null)
        {
            if (hosts.Length != 3) throw new InvalidDataException("Cần đủ IP của S1, S2 và S3.");
            p = p with { Nodes = p.Nodes.Select(n => n with { Host = hosts[n.Id - 1].Trim() }).ToArray() };
        }
        Validate(p, p.Path);
        var own = p.Nodes[nodeId - 1];
        using var cert = X509CertificateLoader.LoadPkcs12FromFile(own.Certificate, p.Password, X509KeyStorageFlags.UserKeySet);
        if (cert.GetCertHashString(HashAlgorithmName.SHA256) != own.Pin) throw new InvalidDataException("Node certificate differs from manifest.");
        if (hosts is not null && !cert.MatchesHostname($"de6-lan-s{nodeId}", allowWildcards: false, allowCommonName: false))
            throw new InvalidDataException("Gói cũ chưa có tên TLS cố định. Tạo một phiên mới bằng bản chạy đã cập nhật.");
        if (DateTime.UtcNow < cert.NotBefore.ToUniversalTime() || DateTime.UtcNow >= cert.NotAfter.ToUniversalTime())
            throw new InvalidDataException("Chứng chỉ chưa có hiệu lực hoặc đã hết hạn. Kiểm tra đồng hồ máy và gói LAN.");
        var tls = DemoJson.Read<JsonElement>(own.TlsConfig);
        DemoJson.Save(own.TlsConfig, new { certificatePath = own.Certificate, peerPins = tls.GetProperty("peerPins"), accounts = tls.GetProperty("accounts"), adminPins = tls.GetProperty("adminPins") });
        WriteConfigs(p); DemoJson.Save(p.Path, p); return p;
    }
    private static DemoProfile Rebase(DemoProfile p, string root, string repository, string mode, int nodeId) => p with
    {
        Root = Path.GetFullPath(root),
        Repository = Path.GetFullPath(repository),
        Mode = mode,
        LocalNodeId = nodeId,
        AdminCertificate = Path.Combine(root, "operator.pfx"),
        Nodes = p.Nodes.Select(n => n with { ServerConfig = Path.Combine(root, $"s{n.Id}.json"), ClientConfig = Path.Combine(root, $"c{n.Id}.json"), TlsConfig = Path.Combine(root, $"tls-s{n.Id}.json"), Certificate = Path.Combine(root, $"s{n.Id}.pfx") }).ToArray()
    };
    public static DemoProfile CreateCase(DemoProfile session)
    {
        if (session.Mode != "LAN" || session.ProfileId != session.LanSessionId) throw new InvalidOperationException("Select the LAN controller session, not a previous case.");
        var id = Guid.NewGuid().ToString("N")[..12]; var root = Path.Combine(session.Root, "cases", id);
        var p = CaseProfile(session, id, root, Guid.NewGuid()); WriteConfigs(p); DemoJson.Save(p.Path, p);
        DemoSourceVersion.Capture(p.Repository, Path.Combine(root, "source-manifest.json")); return p;
    }
    private static DemoProfile CaseProfile(DemoProfile session, string id, string root, Guid dataset) => session with
    {
        ProfileId = id,
        Root = root,
        DatasetId = dataset,
        AgentDatasetId = session.DatasetId,
        Nodes = session.Nodes.Select(n => n with { Database = $"De6_DemoLan_{id}_S{n.Id}", ServerConfig = Path.Combine(root, $"s{n.Id}.json"), ClientConfig = Path.Combine(root, $"c{n.Id}.json") }).ToArray()
    };
    public static async Task<DemoProfile> PrepareNodeCase(DemoProfile session, string id, Guid dataset, CancellationToken token)
    {
        if (session.Mode != "LAN_NODE" || !IsId(id) || dataset == Guid.Empty || dataset == session.DatasetId) throw new InvalidDataException("Invalid node case.");
        var root = Path.Combine(session.Root, "cases", id); var path = Path.Combine(root, "profile.json");
        var p = CaseProfile(session, id, root, dataset);
        var own = p.Nodes.Single(n => n.Id == p.LocalNodeId);
        // A durable profile is the ownership record for retrying a partially created NEW database.
        if (File.Exists(path))
        {
            var existing = DemoProfile.Load(path);
            if (existing.DatasetId != p.DatasetId || existing.LanSessionId != p.LanSessionId || existing.LocalNodeId != p.LocalNodeId) throw new InvalidDataException("Existing case identity differs.");
        }
        await using var master = new SqlConnection(DemoProfile.Connection(p.SqlServer, "master")); await master.OpenAsync(token);
        using var check = new SqlCommand("SELECT DB_ID(@name)", master); check.Parameters.AddWithValue("@name", own.Database);
        bool exists = await check.ExecuteScalarAsync(token) != DBNull.Value;
        if (exists && !File.Exists(path)) throw new InvalidOperationException("Refusing an unowned existing database.");
        WriteConfigs(p); DemoJson.Save(path, p);
        if (!exists) { using var create = new SqlCommand($"CREATE DATABASE [{own.Database}]", master); await create.ExecuteNonQueryAsync(token); }
        await new SqlDatabaseBootstrap(DemoProfile.Connection(p.SqlServer, own.Database)).InitializeAsync(p.DatasetId, own.Id, token);
        return p;
    }
    public static DemoProfile Existing(string repository)
    {
        var config = ConfigurationFile.ReadServer(Path.Combine(repository, "config", "lan", "s3.json"));
        var pins = DemoJson.Read<Dictionary<int, string>>(Path.Combine(repository, "config", "lan", "secrets-client-pins.json"));
        var id = Guid.NewGuid().ToString("N")[..12]; var root = Path.Combine(EvidenceRoot, "monitor", id);
        var accounts = new Dictionary<string, string>();
        var nodes = config.Nodes.Select(n => new DemoNode(n.NodeId, n.Host, n.ClientPort, n.PeerPort, 9200, "existing-lan", Path.Combine(repository, "config", "lan", $"s{n.NodeId}.json"), Path.Combine(repository, "config", "lan", $"c{n.NodeId}.json"), "", "", pins[n.NodeId])).ToArray();
        var p = new DemoProfile(config.DatasetId, id, root, repository, @"lpc:.\SQLEXPRESS", "", "", "", accounts, nodes, false, "LAN_MONITOR");
        Validate(p, p.Path); DemoJson.Save(p.Path, p); DemoJson.Save(Path.Combine(root, "client-pins.json"), pins); return p;
    }
    public static void WriteConfigs(DemoProfile p)
    {
        var endpoints = p.Nodes.Select(n => new NodeEndpoint(n.Id, n.Host, n.ClientPort, n.PeerPort,
            p.Mode is "LAN" or "LAN_NODE" ? $"de6-lan-s{n.Id}" : null)).ToArray();
        foreach (var n in p.Nodes)
        {
            DemoJson.Save(n.ServerConfig, new ServerOptions(n.Id, p.DatasetId, endpoints, $"data/servers/s{n.Id}", new(p.SqlServer, n.Database, DemoProfile.SqlConnectTimeoutSeconds)));
            DemoJson.Save(n.ClientConfig, new ClientOptions(n.Id, ((char)('A' + n.Id - 1)).ToString(), p.DatasetId, endpoints, $"data/clients/c{n.Id}"));
        }
        DemoJson.Save(Path.Combine(p.Root, "client-pins.json"), p.Nodes.ToDictionary(n => n.Id, n => n.Pin));
    }
    private static string Certificate(string name, string path, string password, string? host)
    {
        using var key = RSA.Create(2048); var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (host is not null) { var san = new SubjectAlternativeNameBuilder(); san.AddDnsName(name); san.AddIpAddress(IPAddress.Parse(host)); request.CertificateExtensions.Add(san.Build()); }
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(180));
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password)); return certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }
}
