using De6.Demo;
if (args.Length != 4 || args[0] != "--profile" || args[2] != "--job") return 2;
try { await Worker.Run(DemoProfile.Load(args[1]), DemoJson.Read<WorkerJob>(args[3]), CancellationToken.None); return 0; }
catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message); return 1; }
