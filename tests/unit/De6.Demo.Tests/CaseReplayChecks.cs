using System.Text.Json;
using De6.Contracts;
using De6.Demo;

internal static class CaseReplayChecks
{
    internal static int Run()
    {
        int count = 0;
        void Check(bool ok) { if (!ok) throw new Exception($"T07 replay check {count+1} failed."); count++; }
        void Reject(Action read)
        {
            try { read(); }
            catch (InvalidDataException) { count++; return; }
            throw new Exception("Invalid T07 recording accepted.");
        }
        var run = Guid.NewGuid(); var request = Guid.NewGuid(); var dataset = Guid.NewGuid();
        string Event(string name, object value) => JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, name, value });
        string Report(string verdict, string id = "T07") => Event("report", new {
            mode = "LAN", DatasetId = dataset, ProfileId = "profile", caseId = id,
            steps = new[] { new { Title = "Bước", Expected = "Kiểm tra" } }, events = Array.Empty<object>(), nextStep = 0, runId = run, requestId = request, verdict, error = (string?)null });
        string Send(Guid key) => Event("submitted-command", new { RequestId = key, owner = "C", tripId = 1, seatNo = 1,
            commandHash = BookingCanonical.CommandHash(dataset, "C", new(BookingAction.Hold, 1, 1, null)) });
        var start = Report("RUNNING");
        var send = Send(request);
        var replies = Event("concurrent-replies", new[] { new { status = "UNKNOWN" }, new { status = "UNKNOWN" } });
        var lookup = Event("final-result", new { status = "FINAL", result = new { code = "OK_HELD", reservationId = Guid.NewGuid().ToString("N") } });
        Check(DemoScenario.CaseIds.SequenceEqual(new[] { "T07","T08","T10","T11","T16","T17","T18","T20","T22","T29" }));
        string[] technical = ["T01","T02","T03","T04","T09","T07","T08","T10","T11","T16","T17","T18","T20","T22","T29"];
        Check(DemoCase.All.Select(c => c.TechnicalId).SequenceEqual(technical));
        for (int i = 0; i < technical.Length; i++)
        {
            var item = DemoCase.FromTechnicalId(technical[i]);
            Check(item.DisplayId == $"T{i+1:00}" && item.Manual == (i < 5));
            Check(item.ToString().StartsWith($"{item.DisplayId} · "));
            if (!item.Manual)
            {
                Check(DemoCase.Automated[i-5].TechnicalId == technical[i]);
                var replay = CaseReplay.Parse([Report("READY", technical[i])]);
                Check(replay.DisplayId == item.DisplayId && replay.CaseId == technical[i]);
            }
        }
        foreach (var id in DemoScenario.CaseIds)
        {
            var partial = CaseReplay.Parse([Report("RUNNING", id)]);
            Check(partial.CaseId == id && !partial.Verified && !partial.Steps[0].Done);
            Reject(() => CaseReplay.Parse([Report("PASS", id)]));
        }
        Check(CaseReplay.Parse([start]).Stage == 0);
        Check(CaseReplay.Parse([start, send]).Sends.Length == 1);
        var pending = CaseReplay.Parse([start, send, send, replies, lookup, Report("BLOCKED")]);
        Check(!pending.Verified && pending.Stage == 4 && pending.Lookup?.Reservation != null);
        Check(pending.Replies.All(r => r.Status == "UNKNOWN" && r.Reservation == null));
        Reject(() => CaseReplay.Parse([start], Guid.NewGuid()));
        Reject(() => CaseReplay.Parse([start, Report("READY", "T08")]));
        Reject(() => CaseReplay.Parse([start, send, Send(Guid.NewGuid())]));
        Reject(() => CaseReplay.Parse([start, send, send, send]));
        Reject(() => CaseReplay.Parse([start, send, replies]));
        Reject(() => CaseReplay.Parse([start, send, send, replies, lookup, Report("PASS")]));
        Reject(() => CaseReplay.Parse([start, start.Replace(dataset.ToString(), Guid.NewGuid().ToString())]));
        Reject(() => CaseReplay.Parse([]));
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, start + "\n" + send + "\n{");
            Reject(() => CaseReplay.Read(path));
            Check(CaseReplay.Read(path, run).Sends.Length == 1);
        }
        finally { File.Delete(path); }
        string temp = Directory.CreateTempSubdirectory("de6-recordings-").FullName;
        try
        {
            string Save(string profile, string key, Guid id, DateTime when)
            {
                string folder = Directory.CreateDirectory(Path.Combine(temp, "cases", profile, key, id.ToString("N"))).FullName;
                string file = Path.Combine(folder, "observations.jsonl");
                File.WriteAllText(file, Report("READY", key).Replace(run.ToString(), id.ToString()) + "\n");
                File.SetLastWriteTimeUtc(file, when);
                return file;
            }
            var now = DateTime.UtcNow;
            string chosen = Save("p1", "T07", run, now.AddHours(-2));
            Save("p2", "T07", Guid.NewGuid(), now);
            Save("p3", "T18", Guid.NewGuid(), now.AddHours(-1));
            string recent = Save("p4", "T18", Guid.NewGuid(), now);
            var list = CaseRecording.Find(chosen, CaseReplay.Read(chosen));
            Check(list.Length == 2 && list[0].Path == chosen && list[1].Path == recent);
            Check(list[0].Read().Run == run && list[1].Read().CaseId == "T18");
            Check(list[0].Read().DisplayId == "T06" && list[1].Read().DisplayId == "T12");
            File.WriteAllText(recent, start + "\n");
            Reject(() => list[1].Read());
            string localRoot = Path.Combine(temp, "LocalDemo");
            Check(CaseRecording.LatestLocal(localRoot).Length == 0);
            string localFolder = Directory.CreateDirectory(Path.Combine(localRoot, "l1", "T16", run.ToString("N"))).FullName;
            string localFile = Path.Combine(localFolder, "observations.jsonl");
            File.WriteAllText(localFile, Report("READY", "T16").Replace("\"LAN\"", "\"LOCAL\"") + "\n");
            var local = CaseRecording.LatestLocal(localRoot).Single();
            Check(local.Read().DisplayId == "T10" && local.Mode == "LOCAL");
            Check(CaseRecording.Find(localFile, local.Read()).Single().Path == localFile);
            Check(CaseRecording.LatestLocal(Path.Combine(temp, "cases")).Length == 0);
            File.WriteAllText(localFile, Report("READY", "T16") + "\n");
            Reject(() => local.Read());

            string standalone = Path.Combine(temp, "observations.jsonl");
            File.WriteAllText(standalone, start + "\n");
            Check(CaseRecording.Find(standalone, CaseReplay.Read(standalone)).Length == 1);
        }
        finally { Directory.Delete(temp, true); }
        return count;
    }
}
