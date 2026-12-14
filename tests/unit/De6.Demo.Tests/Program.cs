using System.Text.Json;
using De6.Contracts;
using De6.Demo;
if (args.Contains("--process-identity"))
{
    string root = Path.Combine(Path.GetTempPath(), "de6-process-identity-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
    for (int i = 0; i < 40; i++)
    {
        using var child = new DemoProcess(executable, new[] { "/d", "/c", "for /L %i in (1,1,1000000000) do @rem" },
            root, Path.Combine(root, i.ToString()));
        try
        {
            if (!string.Equals(child.Record.Executable, executable, StringComparison.OrdinalIgnoreCase))
                throw new Exception("Loader module recorded instead of executable.");
            await Task.WhenAll(child.Stop(), child.Stop());
            if (child.Alive) throw new Exception("Owned process did not stop.");
        }
        finally { await child.Stop(); }
    }
    Console.WriteLine("PASS 40 verified launch/concurrent-stop cycles"); return 0;
}
int checks = 0;
void Assert(bool condition, string name) { if (!condition) throw new Exception(name); checks++; }
void Reject(Action action, string name) { try { action(); } catch (Exception e) when (e is ArgumentException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException) { checks++; return; } throw new Exception(name); }
var request = Guid.NewGuid(); var reservation = Guid.NewGuid(); var run = Guid.NewGuid(); var dataset = Guid.NewGuid();
JsonElement Result(string id, string code = "OK_HELD") => DemoJson.Element(new { code, tripId = 1, seatNo = 1, reservationId = id, ticketId = (string?)null });
Assert(DemoEvidence.SameBusinessResult(Result(reservation.ToString("D")), Result(reservation.ToString("N"))), "GUID representation is not identity");
Assert(!DemoEvidence.SameBusinessResult(Result(reservation.ToString("N")), Result(Guid.NewGuid().ToString("N"))), "Different reservation must fail");
Assert(!DemoEvidence.SameBusinessResult(Result(reservation.ToString("N")), Result(reservation.ToString("N"), "ALREADY_SOLD")), "Different business code must fail");
Assert(!DemoFaults.Enabled, "Faults disabled by default");
Assert(!await DemoFaults.HitAsync("Append", request, 1, default), "Normal execution does not drop frames");
Reject(() => DemoFaults.Control(DemoJson.Element(new { type = "ADMIN_DEMO_ARM", runId = run })), "Disabled control rejected");
var previous = Environment.GetEnvironmentVariable("DE6_DEMO_PROFILE");
var folder = Path.Combine(Path.GetTempPath(), "de6-demo-unit-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
var path = Path.Combine(folder, "profile.json"); DemoJson.Save(path, new { datasetId = dataset, enableFaults = true });
try
{
    Environment.SetEnvironmentVariable("DE6_DEMO_PROFILE", path);
    Reject(() => DemoFaults.Configure(Guid.NewGuid()), "Dataset mismatch rejected"); DemoFaults.Configure(dataset);
    JsonElement Command(string type, DemoFaults.Rule? rule = null, string? point = null, int leaseSeconds = 60) => DemoJson.Element(new { type, runId = run, rule, point, leaseSeconds });
    var append = new DemoFaults.Rule(run, "Append", request, 1);
    DemoFaults.Control(Command("ADMIN_DEMO_ARM", append));
    Assert(!await DemoFaults.HitAsync("Append", Guid.NewGuid(), 1, default), "Wrong request cannot consume hook");
    Assert(!await DemoFaults.HitAsync("Append", request, 2, default), "Wrong peer cannot consume hook");
    Assert(await DemoFaults.HitAsync("Append", request, 1, default), "Bound frame is dropped");
    Reject(() => DemoFaults.Control(DemoJson.Element(new { type = "ADMIN_DEMO_ARM", runId = Guid.NewGuid(), rule = append })), "Foreign run cannot arm");
    Reject(() => DemoFaults.Control(Command("ADMIN_DEMO_ARM", new(run, "BeforeReplication", request))), "Unsupported mode rejected");
    DemoFaults.Control(Command("ADMIN_DEMO_ARM", new(run, "BeforeReplication", request, Mode: "Pause")));
    var pause = DemoFaults.HitAsync("BeforeReplication", request, null, default); Assert(!pause.IsCompleted, "Pause waits for release");
    DemoFaults.Control(Command("ADMIN_DEMO_RELEASE", point: "BeforeReplication")); await pause;
    Assert(await DemoFaults.HitAsync("Append", request, 1, default), "Releasing pause preserves replication filter");
    DemoFaults.Control(Command("ADMIN_DEMO_RELEASE")); Assert(!await DemoFaults.HitAsync("Append", request, 1, default), "All rules released");
    DemoFaults.Control(Command("ADMIN_DEMO_ARM", append, leaseSeconds: 1)); await Task.Delay(1150);
    Assert(!await DemoFaults.HitAsync("Append", request, 1, default), "Expired lease releases fault");
    var status = DemoFaults.Control(Command("ADMIN_DEMO_STATUS"));
    Assert(status.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("category").GetString() == "demo_lease_expired"), "Expiration evidence retained");
    Reject(() => DemoFaults.Control(Command("ADMIN_DEMO_ARM", append, leaseSeconds: 0)), "Unbounded/invalid lease rejected");
}
finally { Environment.SetEnvironmentVariable("DE6_DEMO_PROFILE", previous); File.Delete(path); Directory.Delete(folder); }
var durableReply = DemoJson.Element(new { status = "FINAL", result = Result(reservation.ToString("D")) });
DemoEvidence.RequireDuplicateReplies([durableReply, DemoJson.Element(new { status = "UNKNOWN" })], durableReply); checks++;
try { DemoEvidence.RequireDuplicateReplies([DemoJson.Element(new { status = "FINAL", result = Result(Guid.NewGuid().ToString()) })], durableReply); throw new Exception("Mismatch escaped"); } catch (DemoAssertionException) { checks++; }
checks += CaseReplayChecks.Run();
checks += await HandoverChecks.Run();
checks += await ManualHostChecks.Run();
checks += BenchmarkChecks.Run();
checks += await HardeningChecks.Run();
checks += await RegressionChecks.Run();
checks += LanChecks.Run();
checks += await StatusObservationChecks.Run();
Console.WriteLine($"Demo safeguards: {checks} checks passed."); return 0;
