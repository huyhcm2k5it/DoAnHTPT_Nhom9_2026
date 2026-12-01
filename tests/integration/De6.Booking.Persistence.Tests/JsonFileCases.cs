using System.Text;
using System.Text.Json;
using De6.Contracts;
using De6.Server.Host;

internal static class JsonFileCases
{
    internal static async Task Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "de6-json-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var cluster = ConfigurationFile.ReadServer(Path.Combine(FindRoot(), "tests", "fixtures", "config", "s1.json"));
            foreach (var encoding in new Encoding[] { new UTF8Encoding(false), new UTF8Encoding(true), Encoding.Unicode })
            {
                string file = Path.Combine(directory, "request.json");
                var invalid = new RecoveryOperatorRequest(Guid.Empty, "Rejoin", [3, 1], "unused.pfx", "fixture", []);
                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(invalid, RecoveryWire.Json), encoding);
                try
                {
                    await RecoveryOperator.RunAsync(cluster, file, CancellationToken.None);
                    throw new Exception("Invalid request passed validation.");
                }
                catch (InvalidDataException e) when (e.Message == "Invalid recovery participants or pins.") { }
                string tlsFile = Path.Combine(directory, "tls.json");
                await File.WriteAllTextAsync(tlsFile, "{\"certificatePath\":\"fixture.pfx\",\"peerPins\":{},\"accounts\":[]}", encoding);
                if (HostTlsOptions.Load(tlsFile).CertificatePath != "fixture.pfx")
                    throw new Exception("TLS JSON file was not decoded correctly.");
                Console.WriteLine($"PASS recovery request and Host TLS JSON: {encoding.WebName}, preamble={encoding.GetPreamble().Length}");
            }
            string malformed = Path.Combine(directory, "invalid.json");
            await File.WriteAllTextAsync(malformed, "{invalid", new UTF8Encoding(true));
            try { await RecoveryOperator.RunAsync(cluster, malformed, CancellationToken.None); throw new Exception("Malformed JSON accepted."); }
            catch (JsonException) { }
            Console.WriteLine("PASS malformed JSON is still rejected after BOM handling");
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    private static string FindRoot()
    {
        if (File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "DoAnHTPT_Nhom9_2026.sln")))
            return Directory.GetCurrentDirectory();
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "DoAnHTPT_Nhom9_2026.sln")))
            current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException("Repository not found.");
    }
}
