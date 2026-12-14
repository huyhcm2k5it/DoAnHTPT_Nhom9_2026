using System.Text.Json;
using De6.Demo;

internal static class ManualHostChecks
{
    // Agent and Host doubles are independent. No SQL authority or real processes are involved.
    private sealed class Cluster : IHandoverCluster
    {
        public DemoProfile Profile { get; }
        public bool IsRunning => true;
        public bool HasPendingRecovery { get; private set; }
        public int Leader = 3, Epoch = 1, Stops, Starts, Promotions;
        public int WrongOwner, WrongEpoch, ChangedProcess;
        public bool LoseStopResponse, FailRejoin, LoseStartResponse, LoseAgentAfterStop, WrongDataset;
        public readonly List<string> Keys = [];
        public readonly HashSet<int> Down = [], Recovering = [];
        private readonly Dictionary<int, DemoProcessRecord> processes = [];
        public Cluster(string folder, bool local)
        {
            var nodes = Enumerable.Range(1, 3).Select(id => new DemoNode(id, local ? "127.0.0.1" : $"192.0.2.{id}",
                9000 + id, 9100 + id, 9200 + id, "", "", "", "", "", "demo")).ToArray();
            Profile = new(Guid.NewGuid(), "121212121212", folder, "", "", "", "", "", [], nodes,
                Mode: local ? "LOCAL" : "LAN", LanSessionId: local ? null : "343434343434", AgentDatasetId: local ? null : Guid.NewGuid());
            foreach (var n in nodes) processes[n.Id] = new(n.Id, n.Id + 100, "dotnet", "host");
            DemoJson.Save(Path.Combine(folder, "manual-sale.json"), new { mode = $"MANUAL_{Profile.Mode}", Profile.DatasetId });
        }

        public Task<JsonElement> Status(int node, CancellationToken token)
        {
            if (Down.Contains(node)) throw new IOException("Offline");
            var role = Recovering.Contains(node) ? "RECOVERING" : node == Leader ? "PRIMARYREADY" : "BACKUPREADY";
            if (node == Leader && Down.Count == 2) role = "BACKUPUNAVAILABLE";
            return Task.FromResult(DemoJson.Element(new { nodeId = node, datasetId = WrongDataset ? Guid.Empty : Profile.DatasetId, role, sqlHealthy = true,
                epoch = Epoch + (WrongEpoch == node ? 1 : 0), acceptedLeaderId = Leader,
                electionCandidateId = Down.Contains(Leader) ? (Leader == 3 ? 2 : 3) : 0 }));
        }

        public Task<JsonElement> Agent(int node, object payload, CancellationToken token)
        {
            var p = DemoJson.Element(payload);
            var process = processes[node];
            switch (p.GetProperty("type").GetString())
            {
                case "STATUS":
                    if (LoseAgentAfterStop && Down.Contains(node)) throw new IOException("Agent unreachable");
                    return Task.FromResult(DemoJson.Element(new { status = "OK", nodeId = node, Profile.LanSessionId,
                        networkSha256 = DemoLan.NetworkFingerprint(Profile), activeProfileId = WrongOwner == node ? "other" : Profile.ProfileId,
                        host = process, hostAlive = !Down.Contains(node) }));
                case "CRASH_HOST":
                    if (ChangedProcess == node || p.GetProperty("expectedHost").Deserialize<DemoProcessRecord>(DemoJson.Options) != process ||
                        !Down.Add(node)) throw new InvalidOperationException("PID changed");
                    Stops++;
                    if (LoseStopResponse) throw new IOException("Missing stop reply");
                    return Task.FromResult(DemoJson.Element(new { status = "OK", nodeId = node, caseProfileId = Profile.ProfileId,
                        Profile.DatasetId, process, fenced = true }));
                case "START_HOST":
                    if (p.GetProperty("expectedStoppedHost").Deserialize<DemoProcessRecord>(DemoJson.Options) != process ||
                        !Down.Remove(node) || node == Leader) throw new Exception("Wrong Host start");
                    processes[node] = process with { StartUtcTicks = process.StartUtcTicks + 1 };
                    Starts++;
                    Recovering.Add(node);
                    if (LoseStartResponse) throw new IOException("Missing start reply");
                    return Task.FromResult(DemoJson.Element(new { status = "OK" }));
                default: throw new Exception("Unexpected Agent command");
            }
        }

        public Task Promote(string key, int former, int candidate, string fence, CancellationToken token)
        {
            if (former != Leader || !Down.SetEquals([Leader]) || candidate != (Leader == 3 ? 2 : 3) ||
                !fence.StartsWith("sha256:") || Keys.Contains(key)) throw new Exception("Unsafe handover");
            Keys.Add(key);
            Leader = candidate;
            Promotions++;
            Epoch++;
            return Task.CompletedTask;
        }

        public Task Rejoin(string key, int source, int target, CancellationToken token)
        {
            if (source != Leader || !Recovering.Contains(target) || Down.Contains(source)) throw new Exception("Invalid Rejoin");
            if (HasPendingRecovery && Keys.Last() != key) throw new Exception("Replaced pending recovery");
            Keys.Add(key);
            if (FailRejoin) { HasPendingRecovery = true; throw new IOException("Interrupted Rejoin"); }
            HasPendingRecovery = false;
            Recovering.Remove(target);
            return Task.CompletedTask;
        }
    }

    public static async Task<int> Run()
    {
        int checks = 0;
        void Check(bool result)
        {
            if (!result) throw new Exception($"Manual Host check {checks + 1} failed.");
            checks++;
        }
        async Task Reject<T>(Func<Task> action) where T : Exception
        {
            try { await action(); }
            catch (T) { checks++; return; }
            throw new Exception($"Expected {typeof(T).Name}");
        }

        var root = Directory.CreateTempSubdirectory("de6-manual-hosts-");
        try
        {
            foreach (bool local in new[] { true, false })
            {
                var fake = new Cluster(Path.Combine(root.FullName, local ? "local" : "lan"), local);
                var hosts = new DemoManualHosts(fake, _ => { });
                Task Stop(int node, bool both = false) => hosts.StopBackup(node, true, both, default);
                Task Restore(int node) => hosts.RestoreBackup(node, true, default);
                Task Transfer() => hosts.Transfer(true, false, default);

                await Reject<UnauthorizedAccessException>(() => hosts.StopBackup(1, false, false, default));
                await Reject<OperationCanceledException>(() => hosts.StopBackup(1, true, false, new CancellationToken(true)));
                await Reject<InvalidOperationException>(() => Stop(3));
                await Reject<InvalidOperationException>(() => Restore(1));
                fake.WrongOwner = 1;
                await Reject<InvalidOperationException>(() => Stop(1));
                fake.WrongOwner = 0;
                fake.WrongEpoch = 2;
                await Reject<InvalidOperationException>(() => Stop(1));
                fake.WrongEpoch = 0;
                fake.ChangedProcess = 1;
                await Reject<InvalidOperationException>(() => Stop(1));
                fake.ChangedProcess = 0;
                Check(fake.Stops == 0 && hosts.CanTransfer);
                await Stop(1);
                Check(fake.Down.SetEquals([1]) && !hosts.CanTransfer && hosts.CanRestore(1));
                await Reject<InvalidOperationException>(Transfer);
                await Reject<InvalidOperationException>(() => Stop(2));
                await Stop(2, true);
                Check(fake.Down.SetEquals([1, 2]) && hosts.StoppedCount == 2 && fake.Promotions == 0);
                var isolated = await fake.Status(3, default);
                Check(DemoManualHosts.IsIsolatedPrimary(isolated, fake.Profile.DatasetId, 3));
                Check(!DemoManualHosts.IsReady(isolated, fake.Profile.DatasetId, 3, 3));
                fake.WrongDataset = true;
                await Reject<InvalidOperationException>(() => Restore(2));
                fake.WrongDataset = false;
                fake.WrongEpoch = 3;
                await Reject<InvalidOperationException>(() => Restore(2));
                fake.WrongEpoch = 0;
                Check(fake.Starts == 0);
                await Reject<UnauthorizedAccessException>(() => hosts.RestoreBackup(2, false, default));
                fake.FailRejoin = true;
                await Reject<IOException>(() => Restore(2));
                await Reject<InvalidOperationException>(() => Restore(1));
                Check(hosts.CanRestore(2) && !hosts.CanRestore(1));
                fake.FailRejoin = false;
                await Restore(2);
                Check(fake.Starts == 1 && fake.Keys[0] == fake.Keys[1]);
                await Restore(1);
                Check(hosts.CanTransfer && fake.Down.Count == 0 && fake.Recovering.Count == 0);
                fake.LoseStopResponse = true;
                await Reject<IOException>(() => Stop(1));
                Check(hosts.CanRestore(1));
                fake.LoseStopResponse = false;
                fake.LoseStartResponse = true;
                await Reject<IOException>(() => Restore(1));
                fake.LoseStartResponse = false;
                await Restore(1);
                Check(fake.Starts == 3 && fake.Keys.Last() != fake.Keys[2]);
                await Reject<UnauthorizedAccessException>(() => hosts.Transfer(false, false, default));
                await Transfer();
                Check(hosts.Primary == 2 && hosts.CanStop(3) && !hosts.CanStop(2));
                await Stop(3);
                await Restore(3);
                Check(hosts.Primary == 2 && fake.Promotions == 1);
                await Transfer();
                Check(hosts.Primary == 3 && fake.Leader == 3 && fake.Epoch == 3 && fake.Promotions == 2);
                await Transfer();
                Check(hosts.Primary == 2 && fake.Promotions == 3 && fake.Down.Count == 0);
                Check(fake.Keys.Distinct().Count() == fake.Keys.Count - 1);
                fake.LoseAgentAfterStop = true;
                await Reject<IOException>(() => Stop(3));
                Check(!hosts.CanTransfer && hosts.CanRestore(3) && !hosts.CanStop(1));
                fake.LoseAgentAfterStop = false;
                await Restore(3);
                Check(hosts.CanTransfer && fake.Promotions == 3);
                DemoJson.Save(Path.Combine(fake.Profile.Root, "manual-sale.json"), new { mode = $"MANUAL_{fake.Profile.Mode}", datasetId = Guid.NewGuid() });
                await Reject<InvalidDataException>(() => Stop(1));
            }
        }
        finally { root.Delete(true); }
        Console.WriteLine($"Manual Hosts (fake Local/LAN): {checks} checks passed.");
        return checks;
    }
}
