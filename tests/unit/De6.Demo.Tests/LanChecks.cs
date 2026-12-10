using De6.Demo;

internal static class LanChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
        void Reject(DemoProfile p, string name) { try { DemoLan.Validate(p, p.Path); } catch (InvalidDataException) { checks++; return; } throw new Exception(name); }
        var root = Path.Combine(Path.GetTempPath(), "de6-lan-validation-" + Guid.NewGuid().ToString("N"));
        var id = "0123456789ab"; var nodes = Enumerable.Range(1, 3).Select(i => new DemoNode(i, "127.0.0." + (20 + i), 19001, 19100, 19200, $"De6_DemoLan_{id}_S{i}", "s" + i, "c" + i, "tls" + i, "s" + i + ".pfx", new string((char)('0' + i), 64))).ToArray();
        var profile = new DemoProfile(Guid.NewGuid(), id, root, root, @"lpc:.\SQLEXPRESS", "pw", "operator.pfx", new string('A', 64), new() { { "C", "test" } }, nodes, true, "LAN", null, id);
        DemoLan.Validate(profile, profile.Path); Check(true, "LAN permits the same port numbers on distinct IPs");
        Reject(profile with { Nodes = nodes.Select(n => n with { Host = "127.0.0.21" }).ToArray() }, "Overlapping LAN sockets rejected");
        Reject(profile with { Nodes = nodes.Select(n => n with { Host = "0.0.0.0" }).ToArray() }, "Wildcard LAN addresses rejected");
        Reject(profile with { Nodes = nodes.Select(n => n with { Database = "De6_Lan_S3" }).ToArray() }, "Controlled mode cannot target existing LAN DBs");
        Reject(profile with { LanSessionId = null }, "Missing session identity rejected");
        Reject(profile with { Mode = "LAN_NODE" }, "Node package must bind a NodeId");
        Reject(profile with { Mode = "LAN_NODE", LocalNodeId = 3, SqlServer = "other-machine" }, "Node package cannot use remote SQL");
        Reject(profile with { AdminPin = nodes[0].Pin }, "Operator pin cannot equal a node pin");
        Reject(profile with { EnableFaults = false }, "Control requires explicit fault authorization");
        Reject(profile with { Mode = "LAN_MONITOR" }, "Monitor cannot enable faults");
        var monitor = profile with { Mode = "LAN_MONITOR", EnableFaults = false }; DemoLan.Validate(monitor, monitor.Path); Check(true, "Monitor is a separate non-fault mode");
        try { _ = new DemoScenario(new DemoEnvironment(monitor), "T10"); throw new Exception("Monitor started a scenario"); } catch (InvalidOperationException) { checks++; }
        var file = Path.Combine(root, "receipt.json"); DemoJson.Save(file, new { status = "OK", fenced = true, process = new { pid = 123 } });
        try
        {
            var reference = DemoEvidence.FenceReference(file); Check(reference.Length <= 128 && reference.StartsWith("sha256:"), "Fence reference obeys wire length independent of path");
            DemoJson.Save(file, new { status = "OK", fenced = true, process = new { pid = 456 } }); Check(reference != DemoEvidence.FenceReference(file), "Fence reference binds actual receipt bytes");
        }
        finally { File.Delete(file); Directory.Delete(root); }
        var fixture = Path.Combine(Path.GetTempPath(), "de6-lan-ip-" + Guid.NewGuid().ToString("N"));
        var repository = Path.Combine(fixture, "repo");
        var sessions = Path.Combine(fixture, "sessions");
        try
        {
            foreach (var folder in new[] { "src", "tools", "scripts", "tests", "database" })
                Directory.CreateDirectory(Path.Combine(repository, folder));
            foreach (var name in new[] { "Directory.Build.props", "global.json", "DoAnHTPT_Nhom9_2026.sln" })
                File.WriteAllText(Path.Combine(repository, name), "fixture");
            var originalEndpoints = Enumerable.Range(1,3).Select(i => new De6.Contracts.NodeEndpoint(i,$"127.0.0.{20+i}",9001,9100)).ToArray();
            var session = DemoLan.Export(repository, sessions, originalEndpoints);
            var sessionDir = Directory.GetParent(session.Root)!.FullName;
            foreach (var node in session.Nodes)
            {
                var package = Path.Combine(sessionDir,$"S{node.Id}");
                Check(File.ReadAllBytes(Path.Combine(package,"source-manifest.json")).SequenceEqual(
                    File.ReadAllBytes(Path.Combine(session.Root,"source-manifest.json"))), "S3 manifest reaches each node package");
                Check(De6.Contracts.ConfigurationFile.ReadServer(node.ServerConfig).Nodes.All(n => n.TlsName == $"de6-lan-s{n.NodeId}"),
                    "LAN endpoint uses stable TLS identity");
            }
            var beforePins = session.Nodes.Select(n => n.Pin).ToArray();
            var beforeDataset = session.DatasetId;
            var newIps = new[] { "127.0.0.31", "127.0.0.32", "127.0.0.33" };
            var updated = DemoLan.Readdress(session.Path,newIps);
            Check(updated.DatasetId == beforeDataset && updated.Nodes.Select(n => n.Pin).SequenceEqual(beforePins),
                "IP change preserves dataset and certificate pins");
            Check(De6.Contracts.ConfigurationFile.ReadServer(updated.Nodes[0].ServerConfig).Nodes.Select(n => n.Host).SequenceEqual(newIps),
                "Server membership follows new IP table");
            Check(De6.Contracts.ConfigurationFile.ReadClient(updated.Nodes[2].ClientConfig).Servers.Select(n => n.Host).SequenceEqual(newIps),
                "Client membership follows new IP table");
            var nodeProfile = Path.Combine(sessionDir,"S1","profile.json");
            var updatedNode = DemoLan.Readdress(nodeProfile,newIps);
            Check(updatedNode.DatasetId == beforeDataset && updatedNode.Nodes.Select(n => n.Host).SequenceEqual(newIps),
                "S1 package updates without a new session");
            var agentStatus=DemoJson.Element(new {lanSessionId=updated.LanSessionId,networkSha256=DemoLan.NetworkFingerprint(updated)});
            DemoLan.RequireAgentMatch(updated,1,agentStatus);Check(true,"Matching node membership accepted");
            try { DemoLan.RequireAgentMatch(session,1,agentStatus);throw new Exception("Expected stale membership rejection"); }
            catch(InvalidDataException){Check(true,"Stale peer IP table rejected before case preparation");}
            var nodeBefore=File.ReadAllBytes(nodeProfile);
            var configBefore=File.ReadAllBytes(updatedNode.Nodes[0].ServerConfig);
            try { DemoLan.Install(nodeProfile,repository,1,["127.0.0.31","127.0.0.31","127.0.0.33"]);throw new Exception("Expected bad install rejection"); }
            catch(InvalidDataException){Check(File.ReadAllBytes(nodeProfile).SequenceEqual(nodeBefore) && File.ReadAllBytes(updatedNode.Nodes[0].ServerConfig).SequenceEqual(configBefore),"Invalid node IP install preserves profile and config bytes");}
            var snapshot = File.ReadAllBytes(updated.Path);
            try { DemoLan.Readdress(updated.Path, ["127.0.0.31","127.0.0.31","127.0.0.33"]); throw new Exception("Expected duplicate IP rejection"); }
            catch (InvalidDataException) { Check(File.ReadAllBytes(updated.Path).SequenceEqual(snapshot), "Invalid IP table leaves session untouched"); }
        }
        finally { if (Directory.Exists(fixture)) Directory.Delete(fixture,true); }
        Console.WriteLine("LAN safeguards: " + checks + " passed."); return checks;
    }
}
