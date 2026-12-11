using De6.Demo;
internal static class BenchmarkChecks
{
    public static int Run()
    {
        int checks=0;
        void Check(bool ok){if(!ok)throw new Exception("Benchmark regression");checks++;}
        BenchmarkSample Sample(int n,double ms)=>new(n,null,n,ms,"READ_OK");
        var empty=BenchmarkMath.Summarize([]);
        Check(empty.Count==0&&empty.MedianMs is null&&empty.P95Ms is null);
        var stats=BenchmarkMath.Summarize(Enumerable.Range(1,100).Select(i=>Sample(i,i)));
        Check(stats.MedianMs==50.5&&stats.P95Ms==95&&stats.MaxMs==100&&stats.Completed==100);
        var mixed=BenchmarkMath.Summarize([new(1,null,0,1,"FINAL","OK_HELD"),new(2,null,0,2,"FINAL","SEAT_BUSY"),new(3,null,0,3,"UNKNOWN"),new(4,null,0,4,"TIMEOUT")]);
        Check(mixed.Completed==2&&mixed.BusinessRejected==1&&mixed.Unknown==1&&mixed.Errors==1);
        foreach(var job in new[]{new BenchmarkJob(Guid.Empty,1,"ReadSeats",10),new BenchmarkJob(Guid.NewGuid(),4,"ReadSeats",10),new BenchmarkJob(Guid.NewGuid(),1,"SeatRace",2),new BenchmarkJob(Guid.NewGuid(),1,"ReadSeats",501)})
        {try{job.Validate();throw new Exception("Invalid job accepted");}catch(InvalidDataException){checks++;}}
        new BenchmarkJob(Guid.NewGuid(),3,"SeatRace",1).Validate();checks++;
        try{BenchmarkMath.Summarize([Sample(1,double.NaN)]);throw new Exception("NaN accepted");}catch(InvalidDataException){checks++;}
        var folder=Path.Combine(Path.GetTempPath(),"de6-atomic-state-"+Guid.NewGuid().ToString("N"));
        var path=Path.Combine(folder,"state.json");
        var state=new BenchmarkState(Guid.NewGuid(),Guid.NewGuid(),1,"ReadSeats",500,"RUNNING",0,[]);
        try
        {
            BenchmarkFiles.Save(path,state);
            var writer=Task.Run(()=>{for(int i=0;i<500;i++)BenchmarkFiles.Save(path,state with {ElapsedMs=i});});
            var reader=Task.Run(()=>
            {
                int reads=0;
                do
                {
                    var observed=BenchmarkFiles.ReadState(path);
                    if(observed.RunId!=state.RunId || observed.ElapsedMs<0 || observed.ElapsedMs>=500)
                        throw new Exception("Torn benchmark state");
                    reads++;
                } while(!writer.IsCompleted || reads<50);
            });
            Task.WhenAll(writer,reader).GetAwaiter().GetResult();
            Check(BenchmarkFiles.ReadState(path).ElapsedMs==499);
        }
        finally {if(Directory.Exists(folder))Directory.Delete(folder,true);}
        return checks;
    }
}
