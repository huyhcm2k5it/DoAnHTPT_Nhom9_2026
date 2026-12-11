using System.Text.Json;
using De6.Demo;
internal static class BenchmarkLanCase
{
    public static async Task Run(DemoProfile session, Action<bool,string> check)
    {
        // Production LAN messages and per-node package directories; runner records loopback topology.
        foreach(var spec in new[]{("SeatRace",1,false),("ReadSeats",500,true)})
        {
            var profile=DemoLan.CreateCase(session);
            await using var environment=new DemoEnvironment(profile);
            try
            {
                await environment.Start(); await environment.Recover("benchmark-bootstrap","Bootstrap");
                await DemoEnvironment.Wait(async()=>
                {
                    var states=await Task.WhenAll(profile.Nodes.Select(n=>environment.Rpc.Status(n.Id)));
                    return states.Count(s=>s.GetProperty("role").GetString()=="PRIMARYREADY")==1 &&
                        states.Count(s=>s.GetProperty("role").GetString()=="BACKUPREADY")==2;
                },"Benchmark LAN ready");
                using var cancel=new CancellationTokenSource();
                var run=new BenchmarkRun(profile,spec.Item1,3,spec.Item2);
                await run.Run(new InlineProgress<BenchmarkRun>(value=>
                {if(spec.Item3 && value.Phase=="RUNNING" && value.States.Sum(s=>s.Samples.Length)>=3)cancel.Cancel();}),cancel.Token);
                check(run.Phase==(spec.Item3?"CANCELLED":"COMPLETED"),"LAN benchmark "+spec.Item1+" "+run.Phase+" "+run.Error);
                check(run.AuditVerified!=spec.Item3,"SQL audit verdict is honest for completed/cancelled run");
                check(File.Exists(Path.Combine(run.Folder,"samples.csv")),"Raw timing samples exported");
                foreach(int id in Enumerable.Range(1,3))
                {
                    var state=await environment.Rpc.Agent(id,new {type="STATUS"});
                    check(!state.GetProperty("workerAlive").GetBoolean()&&state.GetProperty("hostAlive").GetBoolean(),"Benchmark retains Host and stops worker S"+id);
                }
            }
            finally{await environment.Stop();}
        }
        string folder=Path.Combine(session.Root,"benchmark-ui");
        using var ui=new DemoProcess("dotnet",new[]{Path.Combine(session.Repository,"src","De6.Demo.Dashboard","bin","Release","net10.0-windows","De6.Demo.Dashboard.dll"),"--repository",session.Repository,
            "--benchmark-ui-smoke",session.Path,"--ui-evidence",folder,"--approve-primary"},session.Root,Path.Combine(folder,"dashboard"));
        try
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            int code=await ui.Wait(deadline.Token);
            check(code==0,"Real WinForms benchmark handlers and 300-read SQL audit");
        }
        finally{await ui.Stop();}
    }
    private sealed class InlineProgress<T>(Action<T> action):IProgress<T>{public void Report(T value)=>action(value);}
}
