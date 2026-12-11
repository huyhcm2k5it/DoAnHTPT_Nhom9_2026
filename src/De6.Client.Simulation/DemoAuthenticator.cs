using System.Security.Cryptography;
using De6.Client.Sdk;

namespace De6.Client.Simulation;

/// <summary>Offline simulation login only. Real clients authenticate through the TLS login protocol.</summary>
public static class DemoAuthenticator
{
    public const string DemoPassword = "demo";

    public static ClientSession Login(string username, string password, Guid datasetId)
    {
        string owner = (username ?? "").Trim().ToUpperInvariant();
        if (owner is not ("A" or "B" or "C" or "D") || !CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(password ?? ""), System.Text.Encoding.UTF8.GetBytes(DemoPassword)))
            throw new UnauthorizedAccessException("Sai tài khoản hoặc mật khẩu quầy.");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new ClientSession(owner, datasetId, Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)), now, now.AddHours(8));
    }
}
