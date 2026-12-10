using De6.Demo;
using De6.Contracts;
if (args.Length == 3 && args[0] is "secrets-export" or "secrets-import")
{
    Console.Write("Transfer password (not echoed): ");
    var password = new System.Text.StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace) { if (password.Length > 0) password.Length--; }
        else if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
    }
    Console.WriteLine();
    try
    {
        if (args[0] == "secrets-export") DemoSecrets.Export(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), password.ToString());
        else DemoSecrets.Import(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), password.ToString());
        Console.WriteLine("Secret transfer completed. No database or identity changed."); return 0;
    }
    catch (Exception) { Console.Error.WriteLine("Secret transfer failed. Check password, dataset and node key; existing store preserved."); return 1; }
    finally { password.Clear(); }
}
if (args.Length is 2 or 3 && args[0] == "lan-export")
{
    var repository = Path.GetFullPath(args[1]);
    var membership = ConfigurationFile.ReadServer(Path.Combine(repository, "config", "lan", "s3.json"));
    var profile = DemoLan.Export(repository, args.Length == 3 ? Path.GetFullPath(args[2]) : DemoLan.EvidenceRoot, membership.Nodes);
    Console.WriteLine("LAN controller: " + profile.Path);
    Console.WriteLine("Copy each sibling S1/S2/S3 folder ONLY to its assigned machine; operator.pfx stays on controller."); return 0;
}
if (args.Length < 3 || args[0] != "run" || args[1] != "--case" || !args.Contains("--approve-primary"))
{ Console.Error.WriteLine("Usage: De6.Demo.Tool run --case T07|ALL --approve-primary [--repository <repo>] [--evidence <directory>]"); return 2; }
string Option(string key, string fallback) { int i = Array.IndexOf(args, key); return i < 0 ? fallback : i + 1 < args.Length ? args[i + 1] : throw new ArgumentException("Missing option value."); }
var repo = Path.GetFullPath(Option("--repository", Directory.GetCurrentDirectory()));
var evidence = Path.GetFullPath(Option("--evidence", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChatGPT", "Phân tán", "LocalDemo")));
var selected = args[2] == "ALL" ? DemoScenario.CaseIds : new[] { args[2] };
if (selected.Any(c => !DemoScenario.CaseIds.Contains(c))) return 2;
var results = new List<object>(); bool failed = false;
foreach (var id in selected)
{
    DemoEnvironment? env = null; DemoScenario? scenario = null;
    try
    {
        DemoEnvironment.EnsurePortsFree(); var p = await DemoProfile.CreateAsync(repo, evidence); env = new(p); await env.Start(); scenario = new(env, id);
        Console.WriteLine($"PROFILE {p.ProfileId} CASE {id} EVIDENCE {scenario.Folder}");
        scenario.Changed += Console.WriteLine;
        while (scenario.NextStep < scenario.Steps.Count) await scenario.Advance(authorityApproved: true);
        results.Add(new { caseId = id, scenario.Verdict, evidence = scenario.Folder }); Console.WriteLine(id + " " + scenario.Verdict);
    }
    catch (Exception ex) { failed = true; Console.Error.WriteLine(id + " " + (scenario?.Verdict ?? "BLOCKED") + " " + ex); results.Add(new { caseId = id, verdict = scenario?.Verdict ?? "BLOCKED", error = ex.Message, evidence = scenario?.Folder }); }
    finally
    {
        if (scenario is not null) await scenario.DisposeAsync();
        if (env is not null)
        {
            try { await env.Stop(); scenario?.MarkCleanup("STOPPED_VERIFIED"); }
            catch (Exception e) { failed = true; scenario?.MarkCleanup("STOP_FAILED: " + e.Message); Console.Error.WriteLine("Cleanup failed: " + e.Message); }
        }
    }
}
DemoJson.Save(Path.Combine(evidence, "suite-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".json"), new { mode = "LOCAL", operatorApproval = "Explicit --approve-primary for isolated test profiles only", results });
return failed ? 1 : 0;
