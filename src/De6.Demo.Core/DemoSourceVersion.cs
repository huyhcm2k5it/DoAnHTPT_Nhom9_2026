using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
namespace De6.Demo;

public static class DemoSourceVersion
{
    public static IReadOnlyList<string> Differences(System.Text.Json.JsonElement expected, System.Text.Json.JsonElement actual)
    {
        Dictionary<string,string> Files(System.Text.Json.JsonElement doc) => new[] { "files", "artifacts" }
            .Where(name => doc.TryGetProperty(name, out _))
            .SelectMany(name => doc.GetProperty(name).EnumerateArray())
            .ToDictionary(f => f.GetProperty("path").GetString()!, f => f.GetProperty("sha256").GetString()!, StringComparer.Ordinal);
        var left=Files(expected); var right=Files(actual);
        return left.Keys.Union(right.Keys).Order(StringComparer.Ordinal)
            .Where(path => !left.TryGetValue(path,out var a) || !right.TryGetValue(path,out var b) || a!=b).ToArray();
    }
    public static void Capture(string repository, string output)
    {
        var files = new[] { "src", "tools", "scripts", "tests", "database" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(repository, folder), "*", SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj") && new[] { ".cs", ".csproj", ".ps1", ".sql", ".resx", ".props", ".targets" }.Contains(Path.GetExtension(path)))
            .Concat(new[] { "Directory.Build.props", "global.json", "DoAnHTPT_Nhom9_2026.sln" }.Select(f => Path.Combine(repository, f)))
            .Concat(File.Exists(Path.Combine(repository, "lan-release.json")) ? new[] { Path.Combine(repository, "lan-release.json") } : [])
            .Order(StringComparer.Ordinal).ToArray();
        var hashes = files.Select(file => new { path = Path.GetRelativePath(repository, file).Replace('\\', '/'), sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) }).ToArray();
        string commit = "unknown";
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = repository };
        foreach (var a in new[] { "-c", "safe.directory=" + repository.Replace('\\', '/'), "rev-parse", "HEAD" }) info.ArgumentList.Add(a);
        using (var git = Process.Start(info)) if (git is not null) { commit = git.StandardOutput.ReadToEnd().Trim(); git.WaitForExit(); }
        var releaseMarker = Path.Combine(repository, "lan-release.json");
        if (File.Exists(releaseMarker))
        {
            var marked = DemoJson.Read<System.Text.Json.JsonElement>(releaseMarker).GetProperty("commit").GetString();
            if (marked is null || marked.Length != 40 || !marked.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid LAN release commit marker.");
            commit = marked;
        }
        var artifacts = new[] { "src", "tools" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(repository, folder), "*", SearchOption.AllDirectories))
            .Where(f => f.Replace('\\', '/').Contains("/bin/Release/") && new[] { ".dll", ".exe", ".json" }.Contains(Path.GetExtension(f)))
            .Order(StringComparer.Ordinal).Select(file => new { path = Path.GetRelativePath(repository, file).Replace('\\', '/'), sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) }).ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', hashes.Select(h => h.path + "|" + h.sha256).Concat(artifacts.Select(h => h.path + "|" + h.sha256))))));
        DemoJson.Save(output, new { manifestVersion = 2, artifacts, baseCommit = commit, sourceSha256 = digest, note = "Working tree may contain uncommitted implementation; file hashes identify tested sources", files = hashes });
    }
}
