using System.Text.Json;
using De6.Demo;

internal static class HandoverChecks
{
    // Deterministic protocol doubles. They never run processes or grant actual authority.
    private sealed class Cluster : IHandoverCluster
    {
        public readonly DemoProcessRecord Process = new(345, 1234567, "dotnet", "host");
        public DemoProfile Profile { get; }
        public bool IsRunning => true;
        public bool HasPendingRecovery { get; private set; }
        public bool WrongProfile, BadFence, Restarted, FailPromotion, FailRejoin, MissingAgent;
        public List<string> Actions { get; } = [];
        private bool crashed, promoted, started, rejoined;

        public Cluster(string folder, bool local)
        {
            var nodes = Enumerable.Range(1, 3).Select(id =>
                new DemoNode(id, local ? "127.0.0.1" : $"192.0.2.{id}", local ? 9000 + id : 9001, local ? 9100 + id : 9100, local ? 9200 + id : 9200, "", "", "", "", "", "demo")).ToArray();
            Profile = new(Guid.NewGuid(), "121212121212", folder, "", "", "", "", "", [], nodes,
                Mode: local ? "LOCAL" : "LAN", LanSessionId: local ? null : "101010101010",
                AgentDatasetId: local ? null : Guid.NewGuid());
            DemoJson.Save(Path.Combine(folder, "manual-sale.json"), new { mode = $"MANUAL_{Profile.Mode}", Profile.DatasetId });
        }

        public Task<JsonElement> Status(int node, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            int leader = promoted ? 2 : 3;
            return Task.FromResult(DemoJson.Element(new
            {
                nodeId = node, Profile.DatasetId, sqlHealthy = true, epoch = promoted ? 2 : 1,
                acceptedLeaderId = leader, electionCandidateId = crashed && !promoted ? 2 : 0,
                role = node == 3 && started && !rejoined ? "RECOVERING" : node == leader ? "PRIMARYREADY" : "BACKUPREADY"
            }));
        }

        public Task<JsonElement> Agent(int node, object payload, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var message = DemoJson.Element(payload);
            switch (message.GetProperty("type").GetString())
            {
                case "STATUS":
                    if (node == 3 && crashed && MissingAgent) throw new IOException("Agent offline");
                    return Task.FromResult(DemoJson.Element(new
                    {
                        status = "OK", nodeId = node, Profile.LanSessionId, networkSha256 = DemoLan.NetworkFingerprint(Profile),
                        activeProfileId = WrongProfile ? "other" : Profile.ProfileId,
                        hostAlive = node != 3 || !crashed || started || Restarted,
                        host = crashed && Restarted ? Process with { StartUtcTicks = 456 } : Process
                    }));
                case "CRASH_HOST":
                    if (node != 3 || crashed || message.GetProperty("expectedHost").Deserialize<DemoProcessRecord>(DemoJson.Options) != Process)
                        throw new Exception("Stopped the wrong process");
                    crashed = true;
                    Actions.Add("crash");
                    return Task.FromResult(DemoJson.Element(new
                    {
                        status = "OK", nodeId = node, Profile.DatasetId, caseProfileId = Profile.ProfileId,
                        process = Process, fenced = !BadFence
                    }));
                case "START_HOST":
                    if (node != 3 || !promoted) throw new Exception("Premature restart");
                    started = true;
                    Actions.Add("start");
                    return Task.FromResult(DemoJson.Element(new { status = "OK" }));
                default: throw new Exception("Unexpected agent command");
            }
        }

        public Task Promote(string key, int former, int candidate, string fence, CancellationToken token)
        {
            if (former != 3 || candidate != 2 || !crashed || !fence.StartsWith("sha256:")) throw new Exception("Invalid fence");
            Actions.Add("promote");
            if (FailPromotion) { HasPendingRecovery = true; throw new IOException("Interrupted promotion"); }
            HasPendingRecovery = false;
            promoted = true;
            return Task.CompletedTask;
        }

        public Task Rejoin(string key, int source, int target, CancellationToken token)
        {
            if (source != 2 || target != 3 || !started) throw new Exception("Missing restart");
            Actions.Add("rejoin");
            if (FailRejoin) { HasPendingRecovery = true; throw new IOException("Interrupted rejoin"); }
            HasPendingRecovery = false;
            rejoined = true;
            return Task.CompletedTask;
        }
    }

    public static async Task<int> Run()
    {
        int count = 0;
        void Check(bool condition)
        {
            if (!condition) throw new Exception($"S3 handover check {count + 1} failed.");
            count++;
        }
        async Task Reject<T>(Func<Task> action) where T : Exception
        {
            try { await action(); }
            catch (T) { count++; return; }
            throw new Exception($"Expected {typeof(T).Name}");
        }
        string root = Directory.CreateTempSubdirectory("de6-handover-").FullName;
        try
        {
            (Cluster cluster, DemoS3Handover flow) New(bool local = false)
            {
                var fake = new Cluster(Path.Combine(root, Guid.NewGuid().ToString("N")), local);
                return (fake, new DemoS3Handover(fake, fake.Profile.Root, _ => { }));
            }
            var (cluster, flow) = New(local: true);
            await Reject<UnauthorizedAccessException>(() => flow.RunManual(false, default));
            Check(cluster.Actions.Count == 0);
            await flow.RunManual(true, default);
            Check(cluster.Actions.SequenceEqual(["crash", "promote", "start", "rejoin"]));
            Check(!flow.CanStart && !flow.CanResume);

            (cluster, flow) = New(local: true);
            DemoJson.Save(Path.Combine(cluster.Profile.Root, "manual-sale.json"),
                new { mode = "MANUAL_LAN", cluster.Profile.DatasetId });
            await Reject<InvalidDataException>(() => flow.RunManual(true, default));
            Check(cluster.Actions.Count == 0);

            (cluster, flow) = New();
            await Reject<UnauthorizedAccessException>(() => flow.RunManual(false, default));
            await Reject<InvalidOperationException>(() => flow.Crash(default, () => false));
            Check(cluster.Actions.Count == 0);
            cluster.WrongProfile = true;
            await Reject<InvalidOperationException>(() => flow.RunManual(true, default));
            Check(cluster.Actions.Count == 0);
            cluster.WrongProfile = false;
            await flow.RunManual(true, default);
            Check(cluster.Actions.SequenceEqual(["crash", "promote", "start", "rejoin"]) && !flow.CanResume);
            await Reject<InvalidOperationException>(() => flow.RunManual(true, default));

            (cluster, flow) = New();
            cluster.BadFence = true;
            await Reject<InvalidDataException>(() => flow.RunManual(true, default));
            Check(cluster.Actions.SequenceEqual(["crash"]) && !flow.CanResume);

            (cluster, flow) = New();
            cluster.Restarted = true;
            await Reject<InvalidDataException>(() => flow.RunManual(true, default));
            Check(cluster.Actions.SequenceEqual(["crash"]));

            (cluster, flow) = New();
            cluster.MissingAgent = true;
            await Reject<IOException>(() => flow.RunManual(true, default));
            Check(cluster.Actions.SequenceEqual(["crash"]) && flow.CanResume);
            cluster.MissingAgent = false;
            File.AppendAllText(Path.Combine(cluster.Profile.Root, "fence.json"), " ");
            await Reject<InvalidDataException>(() => flow.RunManual(true, default));
            Check(cluster.Actions.SequenceEqual(["crash"]));

            (cluster, flow) = New();
            cluster.FailPromotion = true;
            await Reject<IOException>(() => flow.RunManual(true, default));
            Check(flow.CanResume);
            cluster.FailPromotion = false;
            cluster.FailRejoin = true;
            await Reject<IOException>(() => flow.RunManual(true, default));
            Check(flow.CanResume);
            cluster.FailRejoin = false;
            await flow.RunManual(true, default);
            Check(cluster.Actions.SequenceEqual(["crash", "promote", "promote", "start", "rejoin", "rejoin"]));

            (cluster, flow) = New();
            await Reject<OperationCanceledException>(() => flow.RunManual(true, new CancellationToken(true)));
            Check(cluster.Actions.Count == 0);
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine($"S3 handover (fake cluster): {count} checks passed.");
        return count;
    }
}
