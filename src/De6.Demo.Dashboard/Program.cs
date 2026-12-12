namespace De6.Demo.Dashboard;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        int repoIndex = Array.IndexOf(args, "--repository");
        string repo = repoIndex >= 0 && repoIndex + 1 < args.Length ? Path.GetFullPath(args[repoIndex + 1]) : Directory.GetCurrentDirectory();
        if (!File.Exists(Path.Combine(repo, "DoAnHTPT_Nhom9_2026.sln"))) { MessageBox.Show("Mở dashboard bằng scripts/start-dashboard.ps1 hoặc truyền --repository <repo>."); return; }
        int profileIndex=Array.IndexOf(args,"--lan-profile");
        string? lanProfile=profileIndex>=0 && profileIndex+1<args.Length ? args[profileIndex+1] : null;
        int replay = Array.IndexOf(args, "--lan-replay");
        if (replay >= 0)
        {
            if (replay + 1 >= args.Length || profileIndex >= 0 || args.Any(a => a.EndsWith("ui-smoke", StringComparison.Ordinal)))
            {
                MessageBox.Show("Chọn riêng --lan-replay và đường dẫn observations.jsonl để xem lại.");
                return;
            }
            Application.Run(new DashboardForm(repo, recording: args[replay + 1]));
            return;
        }
        var form = new DashboardForm(repo,lanProfile,args.Contains("--lan"));
        int lanSmoke = Array.IndexOf(args, "--lan-ui-smoke");
        if (lanSmoke >= 0)
        {
            int evidence = Array.IndexOf(args, "--ui-evidence");
            if (lanSmoke + 1 >= args.Length || evidence < 0 || evidence + 1 >= args.Length || !args.Contains("--approve-primary")) return;
            var folder = Path.GetFullPath(args[evidence + 1]); Directory.CreateDirectory(folder);
            form.Shown += async (_, _) => { try { await form.RunLanSmoke(args[lanSmoke + 1], folder); } catch (Exception ex) { Environment.ExitCode = 1; De6.Demo.DemoJson.Save(Path.Combine(folder, "ui-error.json"), new { error = ex.ToString() }); } finally { form.Close(); } };
        }
        int benchmarkSmoke = Array.IndexOf(args, "--benchmark-ui-smoke");
        if(benchmarkSmoke >= 0)
        {
            int evidence = Array.IndexOf(args, "--ui-evidence");
            if(benchmarkSmoke+1>=args.Length || evidence<0 || evidence+1>=args.Length || !args.Contains("--approve-primary")) return;
            var folder=Path.GetFullPath(args[evidence+1]); Directory.CreateDirectory(folder);
            form.Shown += async (_,_) => {try {await form.RunLanBenchmarkSmoke(args[benchmarkSmoke+1],folder);}
                catch(Exception ex){Environment.ExitCode=1;DemoJson.Save(Path.Combine(folder,"ui-error.json"),new {error=ex.ToString()});}
                finally {form.Close();}};
        }
        int smoke = Array.IndexOf(args, "--ui-smoke");
        if (smoke >= 0)
        {
            if (smoke + 1 >= args.Length || !args.Contains("--approve-primary")) return;
            form.Shown += async (_, _) => { try { await form.RunSmoke(args[smoke + 1]); } catch (Exception ex) { Environment.ExitCode = 1; De6.Demo.DemoJson.Save(Path.Combine(args[smoke + 1], "ui-error.json"), new { error = ex.ToString() }); } finally { form.Close(); } };
        }
        Application.Run(form);
    }
}
