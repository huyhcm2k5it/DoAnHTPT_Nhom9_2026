using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
namespace De6.Demo;

public static class DemoSourceVersion
{
    public static void Capture(string repository, string output)
    {
        var files = new[] { "src", "tools", "scripts", "tests" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(repository, folder), "*", SearchOption.AllDirectories))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj") && new[] { ".cs", ".csproj", ".ps1" }.Contains(Path.GetExtension(path)))
            .Concat(new[] { "Directory.Build.props", "global.json", "DoAnHTPT_Nhom9_2026.sln" }.Select(f => Path.Combine(repository, f))).Order(StringComparer.Ordinal).ToArray();
        var hashes = files.Select(file => new { path = Path.GetRelativePath(repository, file).Replace('\\', '/'), sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) }).ToArray();
        string commit = "unknown";
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = repository };
        foreach (var a in new[] { "-c", "safe.directory=" + repository.Replace('\\', '/'), "rev-parse", "HEAD" }) info.ArgumentList.Add(a);
        using (var git = Process.Start(info)) if (git is not null) { commit = git.StandardOutput.ReadToEnd().Trim(); git.WaitForExit(); }
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', hashes.Select(h => h.path + "|" + h.sha256)))));
        DemoJson.Save(output, new { baseCommit = commit, sourceSha256 = digest, note = "Working tree may contain uncommitted implementation; file hashes identify tested sources", files = hashes });
    }
}
