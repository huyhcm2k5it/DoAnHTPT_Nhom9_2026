using System.Diagnostics;
using De6.Client.Sdk;
using De6.Contracts;
namespace De6.Demo;

public static class BenchmarkWorker
{
    public static async Task Run(DemoProfile profile, BenchmarkJob job)
    {
        job.Validate();
        var folder = BenchmarkFiles.WorkerFolder(profile, job.RunId, job.NodeId);
        var samples = new List<BenchmarkSample>();
        string phase = "PREPARING"; string? error = null;
        var runWatch = new Stopwatch();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        using var monitorStop = new CancellationTokenSource();
        var monitor = Task.Run(async () =>
        {
            try
            {
                while (!monitorStop.IsCancellationRequested)
                {
                    if (File.Exists(Path.Combine(folder, "stop"))) { stop.Cancel(); return; }
                    await Task.Delay(100, monitorStop.Token);
                }
            }
            catch (OperationCanceledException) { }
        });
        void Save() => BenchmarkFiles.Save(Path.Combine(folder, "state.json"),
            new BenchmarkState(job.RunId, profile.DatasetId, job.NodeId, job.Workload, job.Requests,
                phase, runWatch.Elapsed.TotalMilliseconds, samples.ToArray(), error));
        Save();
        try
        {
            string owner = ((char)('A' + job.NodeId - 1)).ToString();
            var options = ConfigurationFile.ReadClient(profile.Nodes.Single(n => n.Id == job.NodeId).ClientConfig);
            var store = new FileClientPendingStore(Path.Combine(folder, "pending"), profile.DatasetId, owner);
            var factory = new TlsClientNodeConnectionFactory(n => profile.Nodes.Single(x => x.Id == n.NodeId).Pin,
                new ClientLoginRequest(owner, profile.Accounts[owner], profile.DatasetId), owner);
            var routes = new ClientRouteManager(options, factory);
            await using var gateway = new SdkBookingGateway(options, owner, store, routes);
            using (var warmup = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                warmup.CancelAfter(TimeSpan.FromSeconds(20));
                for (int attempt=0;;attempt++)
                {
                    try
                    {
                        var board = await gateway.ReadSeatsAsync(warmup.Token);
                        if (board.DatasetId != profile.DatasetId || board.Seats.Count != 10)
                            throw new InvalidDataException("Warmup returned another dataset.");
                        break;
                    }
                    catch (ClientRouteException) when (attempt<2 && !warmup.IsCancellationRequested)
                    { await Task.Delay(300,warmup.Token); }
                }
            }
            phase = "READY"; Save();
            using (var ready = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                ready.CancelAfter(TimeSpan.FromSeconds(90));
                while (!File.Exists(Path.Combine(folder, "go"))) await Task.Delay(50, ready.Token);
            }
            phase = "RUNNING"; runWatch.Start();
            for (int i = 1; i <= job.Requests; i++)
            {
                stop.Token.ThrowIfCancellationRequested();
                Guid? request = job.Workload == "SeatRace" ? Guid.NewGuid() : null;
                double offset = runWatch.Elapsed.TotalMilliseconds;
                var watch = Stopwatch.StartNew();
                string outcome, code = ""; Guid? reservation = null;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                try
                {
                    if (job.Workload == "ReadSeats")
                    {
                        var board = await gateway.ReadSeatsAsync(deadline.Token);
                        if (board.DatasetId != profile.DatasetId || board.Seats.Count != 10)
                            throw new InvalidDataException("Read returned another dataset.");
                        outcome = "READ_OK";
                    }
                    else
                    {
                        var command = new CommandData(BookingAction.Hold, 1, 1, null);
                        var identity = new CommandIdentity(profile.DatasetId, request!.Value, owner,
                            BookingCanonical.CommandHash(profile.DatasetId, owner, command), command);
                        var reply = await gateway.ExecuteAsync(identity, BookingCommandCodec.Write(command), deadline.Token);
                        outcome = reply.Kind switch { CommandOutcomeKind.Final => "FINAL", CommandOutcomeKind.Unresolved => "UNKNOWN", _ => "ERROR" };
                        code = reply.Result?.Code ?? reply.Kind.ToString(); reservation = reply.Result?.ReservationId;
                    }
                }
                catch (OperationCanceledException) { outcome = job.Workload == "SeatRace" ? "UNKNOWN" : "TIMEOUT"; }
                catch (Exception ex) { outcome = "ERROR"; code = ex.GetType().Name; }
                watch.Stop();
                samples.Add(new(i, request, offset, watch.Elapsed.TotalMilliseconds, outcome, code, reservation));
                Save();
                if (outcome is not ("READ_OK" or "FINAL"))
                    throw new IOException("Benchmark stopped after " + outcome + "; pending identity is retained.");
            }
            phase = "DONE";
        }
        catch (Exception ex)
        {
            phase = stop.IsCancellationRequested ? "CANCELLED" : "BLOCKED";
            error = ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            runWatch.Stop(); Save(); monitorStop.Cancel(); await monitor;
        }
    }
}
