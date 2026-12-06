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
        Console.WriteLine("LAN safeguards: " + checks + " passed."); return checks;
    }
}
