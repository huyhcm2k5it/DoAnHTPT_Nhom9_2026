using System.Security.Cryptography;
using System.Text.Json;
using System.Security.AccessControl;
using System.Security.Principal;

namespace De6.Demo;

// Profiles and evidence are public metadata. Secret material is local to the Windows account.
public static class DemoSecrets
{
    private sealed record Values(string Password, Dictionary<string, string> Accounts);
    private sealed record Transfer(int Version, string Salt, string Nonce, string Tag, string Ciphertext);
    private static string SecretPath(string profile) => profile + ".secrets.dpapi";
    public static void Store(string path, DemoProfile profile)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows DPAPI required.");
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new Values(profile.Password, profile.Accounts));
        try
        {
            var protectedBytes = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            AtomicSecret(SecretPath(path), protectedBytes);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public static DemoProfile Restore(string path, DemoProfile profile)
    {
        if (!string.IsNullOrEmpty(profile.Password) || profile.Accounts.Count > 0)
        {
            // Write the protected secret first, then atomically remove plaintext. Identity is unchanged.
            DemoJson.Save(path, profile);
            return profile;
        }
        if (profile.Mode == "LAN_MONITOR") return profile;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows DPAPI required.");
        if (!File.Exists(SecretPath(path))) throw new InvalidDataException("Missing local secret store. Import secrets-transfer.json on this Windows account before starting the agent.");
        byte[] plain;
        try { plain = ProtectedData.Unprotect(File.ReadAllBytes(SecretPath(path)), null, DataProtectionScope.CurrentUser); }
        catch (CryptographicException) { throw new InvalidDataException("Secret store belongs to another Windows account/machine. Import the encrypted transfer package."); }
        try
        {
            var values = JsonSerializer.Deserialize<Values>(plain) ?? throw new InvalidDataException("Empty secret store.");
            return profile with { Password = values.Password, Accounts = values.Accounts };
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public static void Export(string profilePath, string transferPath, string passphrase)
    {
        if (passphrase.Length < 12) throw new ArgumentException("Use a transfer password of at least 12 characters.");
        var p = DemoJson.Read<DemoProfile>(profilePath);
        var salt = RandomNumberGenerator.GetBytes(16); var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, 600000, HashAlgorithmName.SHA256, 32);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new Values(p.Password, p.Accounts));
        try
        {
            var cipher = new byte[plain.Length]; var tag = new byte[16];
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plain, cipher, tag, p.DatasetId.ToByteArray());
            DemoJson.Save(transferPath, new Transfer(1, Convert.ToBase64String(salt), Convert.ToBase64String(nonce), Convert.ToBase64String(tag), Convert.ToBase64String(cipher)));
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }
    public static void Import(string profilePath, string transferPath, string passphrase)
    {
        // Read public metadata without requiring a store on the recipient machine.
        var p = JsonSerializer.Deserialize<DemoProfile>(File.ReadAllBytes(profilePath), DemoJson.Options) ?? throw new InvalidDataException("Empty profile.");
        var transfer = DemoJson.Read<Transfer>(transferPath);
        if (transfer.Version != 1) throw new InvalidDataException("Unsupported secret transfer version.");
        var key = Rfc2898DeriveBytes.Pbkdf2(passphrase, Convert.FromBase64String(transfer.Salt), 600000, HashAlgorithmName.SHA256, 32);
        var cipher = Convert.FromBase64String(transfer.Ciphertext); var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(Convert.FromBase64String(transfer.Nonce), cipher, Convert.FromBase64String(transfer.Tag), plain, p.DatasetId.ToByteArray());
            var values = JsonSerializer.Deserialize<Values>(plain) ?? throw new InvalidDataException("Empty transfer.");
            // Authenticate the local node key before replacing a working secret store.
            if (p.LocalNodeId is { } id)
            {
                var node = p.Nodes.Single(n => n.Id == id);
                var certPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profilePath))!, $"s{id}.pfx");
                using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(certPath, values.Password);
                if (cert.GetCertHashString(HashAlgorithmName.SHA256) != node.Pin) throw new InvalidDataException("Transferred secret does not match the node certificate.");
            }
            Store(profilePath, p with { Password = values.Password, Accounts = values.Accounts });
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }
    private static void AtomicSecret(string path, byte[] bytes)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows DPAPI required.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (OperatingSystem.IsWindows())
                {
                    var acl = new FileSecurity(); acl.SetAccessRuleProtection(true, false);
                    acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
                    new FileInfo(temp).SetAccessControl(acl);
                }
                stream.Write(bytes); stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
