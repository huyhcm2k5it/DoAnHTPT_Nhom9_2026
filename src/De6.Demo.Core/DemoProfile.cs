using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Booking.Persistence;
using De6.Contracts;
using Microsoft.Data.SqlClient;

namespace De6.Demo;

public sealed record DemoNode(int Id, string Host, int ClientPort, int PeerPort, int AgentPort, string Database,
    string ServerConfig, string ClientConfig, string TlsConfig, string Certificate, string Pin);
public sealed record DemoProfile(Guid DatasetId, string ProfileId, string Root, string Repository, string SqlServer,
    string Password, string AdminCertificate, string AdminPin, Dictionary<string, string> Accounts, DemoNode[] Nodes,
    bool EnableFaults = true, string Mode = "LOCAL", int? LocalNodeId = null, string? LanSessionId = null, Guid? AgentDatasetId = null)
{
    public const int SqlConnectTimeoutSeconds = 15;
    public string Path => System.IO.Path.Combine(Root, "profile.json");
    public string Dll(string project) => System.IO.Path.Combine(Repository, "src", project, "bin", "Release", "net10.0", project + ".dll");
    public static DemoProfile Load(string path)
    {
        var p = DemoJson.Read<DemoProfile>(path);
        DemoLan.Validate(p, path);
        return p;
    }
    public static async Task<DemoProfile> CreateAsync(string repository, string evidenceRoot, CancellationToken token = default)
    {
        var id = Guid.NewGuid().ToString("N")[..12]; var dataset = Guid.NewGuid();
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(evidenceRoot, id));
        Directory.CreateDirectory(root);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var accounts = new[] { "A", "B", "C", "D" }.ToDictionary(x => x, _ => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)));
        var pins = new Dictionary<int, string>(); var certs = new Dictionary<int, string>();
        for (int i = 1; i <= 3; i++)
        {
            certs[i] = System.IO.Path.Combine(root, $"s{i}.pfx");
            pins[i] = Certificate($"de6-demo-s{i}", certs[i], password, true);
        }
        var admin = System.IO.Path.Combine(root, "operator.pfx"); var adminPin = Certificate("de6-demo-operator", admin, password, false);
        var nodes = Enumerable.Range(1, 3).Select(i => new DemoNode(i, "127.0.0.1", 9000 + i, 9100 + i, 9200 + i,
            $"De6_DemoCtl_{id}_S{i}", System.IO.Path.Combine(root, $"s{i}.json"), System.IO.Path.Combine(root, $"c{i}.json"),
            System.IO.Path.Combine(root, $"tls-s{i}.json"), certs[i], pins[i])).ToArray();
        var p = new DemoProfile(dataset, id, root, System.IO.Path.GetFullPath(repository), @"lpc:.\SQLEXPRESS", password, admin, adminPin, accounts, nodes);
        DemoJson.Save(p.Path, p);
        var endpoints = nodes.Select(n => new NodeEndpoint(n.Id, n.Host, n.ClientPort, n.PeerPort)).ToArray();
        var hashed = accounts.Select(pair =>
        {
            var salt = RandomNumberGenerator.GetBytes(16); return new
            {
                username = pair.Key,
                ownerId = pair.Key,
                salt = Convert.ToBase64String(salt),
                passwordHash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(pair.Value, salt, 600000, HashAlgorithmName.SHA256, 32))
            };
        }).ToArray();
        foreach (var n in nodes)
        {
            DemoJson.Save(n.ServerConfig, new ServerOptions(n.Id, dataset, endpoints, $"data/servers/s{n.Id}", new(p.SqlServer, n.Database, SqlConnectTimeoutSeconds)));
            DemoJson.Save(n.ClientConfig, new ClientOptions(n.Id, ((char)('A' + n.Id - 1)).ToString(), dataset, endpoints, $"data/clients/c{n.Id}"));
            DemoJson.Save(n.TlsConfig, new
            {
                certificatePath = n.Certificate,
                peerPins = pins.Where(x => x.Key != n.Id).ToDictionary(),
                accounts = hashed,
                adminPins = new Dictionary<string, string> { { "demo-operator", adminPin } }
            });
            await using var master = new SqlConnection(Connection(p.SqlServer, "master")); await master.OpenAsync(token);
            using (var check = new SqlCommand("SELECT DB_ID(@name)", master))
            { check.Parameters.AddWithValue("@name", n.Database); if (await check.ExecuteScalarAsync(token) != DBNull.Value) throw new InvalidOperationException("Refusing to reuse an existing database."); }
            using (var create = new SqlCommand($"CREATE DATABASE [{n.Database}]", master)) await create.ExecuteNonQueryAsync(token);
            await new SqlDatabaseBootstrap(Connection(p.SqlServer, n.Database)).InitializeAsync(dataset, n.Id, token);
        }
        DemoJson.Save(System.IO.Path.Combine(root, "client-pins.json"), pins);
        DemoJson.Save(System.IO.Path.Combine(root, "environment.json"), new
        {
            mode = "LOCAL",
            sameMachine = true,
            sameSqlInstance = true,
            p.DatasetId,
            p.ProfileId,
            databases = nodes.Select(n => n.Database),
            createdUtc = DateTimeOffset.UtcNow
        });
        DemoSourceVersion.Capture(p.Repository, System.IO.Path.Combine(root, "source-manifest.json"));
        return p;
    }
    public static string Connection(string server, string database) => new SqlConnectionStringBuilder
    {
        DataSource = server,
        InitialCatalog = database,
        IntegratedSecurity = true,
        Encrypt = true,
        TrustServerCertificate = true,
        ConnectTimeout = SqlConnectTimeoutSeconds,
        Pooling = false
    }.ConnectionString;
    private static string Certificate(string name, string path, string password, bool server)
    {
        using var key = RSA.Create(2048); var req = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (server) { var san = new SubjectAlternativeNameBuilder(); san.AddIpAddress(IPAddress.Loopback); req.CertificateExtensions.Add(san.Build()); }
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password)); return cert.GetCertHashString(HashAlgorithmName.SHA256);
    }
}
public static class DemoJson
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true };
    public static T Read<T>(string path)
    {
        var value = JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Options) ?? throw new InvalidDataException("Empty JSON document.");
        return value is DemoProfile p ? (T)(object)DemoSecrets.Restore(path, p) : value;
    }
    public static void Save(string path, object value)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        if (value is DemoProfile profile)
        {
            if (!string.IsNullOrEmpty(profile.Password) || profile.Accounts.Count > 0) DemoSecrets.Store(path, profile);
            value = profile with { Password = "", Accounts = [] };
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { JsonSerializer.Serialize(stream, value, Options); stream.Flush(true); }
        File.Move(temp, path, true);
    }
    public static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value is DemoProfile p ? p with { Password = "", Accounts = [] } : value, Options);
}
