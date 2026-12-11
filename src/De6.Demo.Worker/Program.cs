using De6.Demo;
if (args.Length != 4 || args[0] != "--profile" || args[2] is not ("--job" or "--benchmark")) return 2;
try
{
    if (args[2] == "--benchmark") await BenchmarkWorker.Run(DemoProfile.Load(args[1]), DemoJson.Read<BenchmarkJob>(args[3]));
    else await Worker.Run(DemoProfile.Load(args[1]), DemoJson.Read<WorkerJob>(args[3]), CancellationToken.None);
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message); return 1; }
