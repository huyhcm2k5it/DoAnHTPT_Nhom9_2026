using System.Text.Json;
using De6.Demo;
internal static class BenchmarkLiveCase
{
    public static async Task<int> Run(string repo,string root)
    {
        Directory.CreateDirectory(root);
        int checks=0;
        void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
        var results=new List<object>();
        foreach(var spec in new[]{("ReadSeats",1,12,false),("ReadSeats",3,12,false),("SeatRace",3,1,false),("ReadSeats",3,500,true)}.Where(s=>Environment.GetEnvironmentVariable("DE6_BENCH_CANCEL_ONLY")!="1"||s.Item4))
        {
            DemoEnvironment.EnsurePortsFree();
            var profile=await DemoProfile.CreateAsync(repo,root);
            await using var environment=new DemoEnvironment(profile);
            try
            {
                await environment.Start();await environment.Recover("benchmark-bootstrap","Bootstrap");
                await DemoEnvironment.Wait(async()=>
                {
                    var states=await Task.WhenAll(profile.Nodes.Select(n=>environment.Rpc.Status(n.Id)));
                    return states.Count(s=>s.GetProperty("role").GetString()=="PRIMARYREADY")==1 &&
                        states.Count(s=>s.GetProperty("role").GetString()=="BACKUPREADY")==2;
                },"Benchmark serving");
                using var cancel=new CancellationTokenSource();
                var run=new BenchmarkRun(profile,spec.Item1,spec.Item2,spec.Item3);
                var progress=new InlineProgress<BenchmarkRun>(value=>
                {if(spec.Item4&&value.Phase=="RUNNING"&&value.States.Sum(s=>s.Samples.Length)>=3)cancel.Cancel();});
                await run.Run(progress,cancel.Token);
                Check(run.Phase==(spec.Item4?"CANCELLED":"COMPLETED"),spec.Item1+" final state "+run.Phase+" "+run.Error);
                if(!spec.Item4)
                {
                    Check(run.AuditVerified,"Final SQL verified without Rejoin");
                    Check(run.States.Sum(s=>s.Samples.Length)==spec.Item2*spec.Item3,"Every requested sample recorded");
                }
                else Check(!run.AuditVerified,"Cancelled run never reports completed SQL verification");
                Check(File.Exists(Path.Combine(run.Folder,"samples.csv"))&&File.Exists(Path.Combine(run.Folder,"report.json")),"Export evidence exists");
                foreach(var n in profile.Nodes)
                {
                    var state=await environment.Rpc.Agent(n.Id,new {type="STATUS"});
                    Check(!state.GetProperty("workerAlive").GetBoolean()&&state.GetProperty("hostAlive").GetBoolean(),"Worker stopped and Host retained S"+n.Id);
                }
                results.Add(new{spec,run.Phase,run.AuditVerified,run.Folder});
            }
            finally {await environment.Stop();}
        }
        DemoJson.Save(Path.Combine(root,"benchmark-live-summary.json"),new{mode="LOCAL_REAL_SQL_TLS",sameMachine=true,checks,results});
        return 0;
    }
    private sealed class InlineProgress<T>(Action<T> action):IProgress<T>{public void Report(T value)=>action(value);}
}
