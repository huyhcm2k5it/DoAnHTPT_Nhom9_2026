#:property PublishAot=false

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: dotnet run --file scripts/PrepareDe6Tls.cs -- <new-output-directory> [server-config.json]");
    return 2;
}

var directory = Path.GetFullPath(args[0]);
if (Directory.Exists(directory) || File.Exists(directory))
{
    Console.Error.WriteLine("Choose a new output directory to keep existing certificates and accounts intact.");
    return 2;
}

var nodeHosts = args.Length == 2
    ? JsonDocument.Parse(File.ReadAllBytes(args[1])).RootElement.GetProperty("nodes").EnumerateArray()
        .ToDictionary(node => node.GetProperty("nodeId").GetInt32(), node => node.GetProperty("host").GetString() ?? "")
    : new Dictionary<int, string> { [1] = "127.0.0.1", [2] = "127.0.0.1", [3] = "127.0.0.1" };
if (!nodeHosts.Keys.Order().SequenceEqual(new[] { 1, 2, 3 }))
    throw new InvalidDataException("TLS membership must contain nodes 1, 2 and 3.");
var pfxPassword = Secret("DE6_PROVISION_PFX_PASSWORD", "PFX password");
var accounts = new[] { "A", "B", "C" }.Select(owner =>
{
    var password = Secret($"DE6_PROVISION_ACCOUNT_{owner}", $"Counter {owner} password");
    var salt = RandomNumberGenerator.GetBytes(16);
    var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);
    return new { username = owner, ownerId = owner, salt = Convert.ToBase64String(salt), passwordHash = Convert.ToBase64String(hash) };
}).ToArray();

Directory.CreateDirectory(directory);
var pins = new Dictionary<int, string>();
for (var id = 1; id <= 3; id++)
{
    using var key = RSA.Create(2048);
    var host = nodeHosts[id];
    var request = new CertificateRequest($"CN=de6-s{id}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var names = new SubjectAlternativeNameBuilder();
    if (!string.IsNullOrWhiteSpace(host))
    {
        if (IPAddress.TryParse(host, out var address)) names.AddIpAddress(address);
        else names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
    }
    else Console.WriteLine($"S{id} has no address yet. Its certificate needs reissuing before LAN use; update all pins after reissuing.");
    using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
    pins.Add(id, certificate.GetCertHashString(HashAlgorithmName.SHA256));
    using var file = File.Open(Path.Combine(directory, $"s{id}.pfx"), FileMode.CreateNew);
    file.Write(certificate.Export(X509ContentType.Pfx, pfxPassword));
}

using var adminKey = RSA.Create(2048);
var adminRequest = new CertificateRequest("CN=de6-group-operator", adminKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
using var adminCertificate = adminRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
File.WriteAllBytes(Path.Combine(directory, "admin.pfx"), adminCertificate.Export(X509ContentType.Pfx, pfxPassword));
var adminPins = new Dictionary<string, string> { ["group-operator"] = adminCertificate.GetCertHashString(HashAlgorithmName.SHA256) };
var json = new JsonSerializerOptions { WriteIndented = true };
for (var id = 1; id <= 3; id++)
{
    var config = new
    {
        certificatePath = Path.Combine(directory, $"s{id}.pfx"),
        peerPins = pins.Where(pair => pair.Key != id).ToDictionary(),
        accounts,
        adminPins
    };
    SaveJson($"tls-s{id}.json", config);
}
SaveJson("client-pins.json", pins);
SaveJson("admin-bootstrap.json", new { runId = Guid.NewGuid(), kind = "Bootstrap", participants = new[] { 1, 2, 3 },
    adminCertificatePath = Path.Combine(directory, "admin.pfx"), operatorId = "group-operator", serverPins = pins });
Console.WriteLine($"TLS certificates, hashed accounts and bootstrap request written to: {directory}");
return 0;

void SaveJson<T>(string fileName, T value)
{
    using var file = File.Open(Path.Combine(directory, fileName), FileMode.CreateNew);
    JsonSerializer.Serialize(file, value, json);
}

static string ReadSecret(string prompt)
{
    Console.Write($"{prompt}: ");
    var secret = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter && secret.Length != 0)
        {
            Console.WriteLine();
            return secret.ToString();
        }
        if (key.Key == ConsoleKey.Backspace && secret.Length != 0)
            secret.Length--;
        else if (!char.IsControl(key.KeyChar))
            secret.Append(key.KeyChar);
    }
}

static string Secret(string variable, string prompt) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value
    ? value : ReadSecret(prompt);
