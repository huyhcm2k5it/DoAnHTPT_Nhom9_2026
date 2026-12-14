namespace De6.Demo;

// Discover only the fixed <cases or LocalDemo>/<profile>/<case>/<run>/observations.jsonl layout.
// Never follow links to other folders or trust a path embedded in the JSON.
public sealed record CaseRecording(string CaseId, string Path, Guid? RunId, string? Mode = null)
{
    public CaseFrame Read()
    {
        var frame = CaseReplay.Read(Path);
        if (Mode != null && frame.Mode != Mode || frame.CaseId != CaseId || RunId is Guid run && frame.Run != run)
            throw new InvalidDataException("Bản ghi đã đổi hoặc không khớp mã ca và lượt chạy.");
        return frame;
    }

    public static CaseRecording[] Find(string file, CaseFrame selected)
    {
        var current = new CaseRecording(selected.CaseId, System.IO.Path.GetFullPath(file), selected.Run, selected.Mode);
        var run = Directory.GetParent(current.Path);
        string rootName = selected.Mode == "LOCAL" ? "LocalDemo" : "cases";
        if (run?.Parent?.Parent?.Parent is not { } root || !root.Name.Equals(rootName, StringComparison.OrdinalIgnoreCase)
            || run.Parent.Name != selected.CaseId || !Guid.TryParse(run.Name, out var id) || id != selected.Run)
            return [current];

        return Discover(root, selected.Mode, current);
    }

    public static CaseRecording[] LatestLocal(string directory)
    {
        var root = new DirectoryInfo(directory);
        return root.Exists && root.Name.Equals("LocalDemo", StringComparison.OrdinalIgnoreCase)
            ? Discover(root, "LOCAL", null) : [];
    }

    private static CaseRecording[] Discover(DirectoryInfo root, string mode, CaseRecording? current)
    {
        if (root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return current == null ? [] : [current];
        var latest = new Dictionary<string, (CaseRecording Item, DateTime Modified)>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var profile in root.EnumerateDirectories("*", options))
        foreach (var test in profile.EnumerateDirectories("*", options))
        {
            if (test.Name == current?.CaseId || !DemoScenario.CaseIds.Contains(test.Name)) continue;
            foreach (var folder in test.EnumerateDirectories("*", options))
            {
                if (!Guid.TryParse(folder.Name, out var other)) continue;
                var log = folder.EnumerateFiles("observations.jsonl", options).FirstOrDefault();
                if (log == null) continue;
                if (!latest.TryGetValue(test.Name, out var old) || log.LastWriteTimeUtc > old.Modified)
                    latest[test.Name] = (new(test.Name, log.FullName, other, mode), log.LastWriteTimeUtc);
            }
        }
        if (current != null) latest[current.CaseId] = (current, DateTime.MinValue);
        return DemoScenario.CaseIds.Where(latest.ContainsKey).Select(key => latest[key].Item).ToArray();
    }
}
