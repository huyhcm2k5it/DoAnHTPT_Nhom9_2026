namespace De6.Demo;

// Discover only the fixed controller/cases/<profile>/<case>/<run>/observations.jsonl layout.
// Never follow links to other folders or trust a path embedded in the JSON.
public sealed record CaseRecording(string CaseId, string Path, Guid? RunId)
{
    public CaseFrame Read()
    {
        var frame = CaseReplay.Read(Path);
        if (frame.CaseId != CaseId || RunId is Guid run && frame.Run != run)
            throw new InvalidDataException("Bản ghi đã đổi hoặc không khớp mã ca và lượt chạy.");
        return frame;
    }

    public static CaseRecording[] Find(string file, CaseFrame selected)
    {
        var current = new CaseRecording(selected.CaseId, System.IO.Path.GetFullPath(file), selected.Run);
        var run = Directory.GetParent(current.Path);
        if (run?.Parent?.Parent?.Parent is not { } root || !root.Name.Equals("cases", StringComparison.OrdinalIgnoreCase)
            || run.Parent.Name != selected.CaseId || !Guid.TryParse(run.Name, out var id) || id != selected.Run)
            return [current];

        var latest = new Dictionary<string, (CaseRecording Item, DateTime Modified)>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var profile in root.EnumerateDirectories("*", options))
        foreach (var test in profile.EnumerateDirectories("*", options))
        {
            if (test.Name == selected.CaseId || !DemoScenario.CaseIds.Contains(test.Name)) continue;
            foreach (var folder in test.EnumerateDirectories("*", options))
            {
                if (!Guid.TryParse(folder.Name, out var other)) continue;
                var log = folder.EnumerateFiles("observations.jsonl", options).FirstOrDefault();
                if (log == null) continue;
                if (!latest.TryGetValue(test.Name, out var old) || log.LastWriteTimeUtc > old.Modified)
                    latest[test.Name] = (new(test.Name, log.FullName, other), log.LastWriteTimeUtc);
            }
        }
        latest[selected.CaseId] = (current, DateTime.MinValue);
        return DemoScenario.CaseIds.Where(latest.ContainsKey).Select(key => latest[key].Item).ToArray();
    }
}
