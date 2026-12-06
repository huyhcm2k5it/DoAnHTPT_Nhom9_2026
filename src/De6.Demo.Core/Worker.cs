using System.Text.Json;
using De6.Client.Sdk;
using De6.Contracts;

namespace De6.Demo;

public sealed record WorkerJob(Guid RunId, Guid RequestId, string Action, int Seat = 1);
public static class Worker
{
    public static async Task Run(DemoProfile p, WorkerJob job, CancellationToken token)
    {
        var folder = Path.Combine(p.Root, "workers", job.RunId.ToString("N"));
        await using var store = new FileClientPendingStore(Path.Combine(folder, "pending"), p.DatasetId, "C");
        if (job.Action == "Send")
        {
            var command = new CommandData(BookingAction.Hold, 1, job.Seat, null);
            var identity = new CommandIdentity(p.DatasetId, job.RequestId, "C", BookingCanonical.CommandHash(p.DatasetId, "C", command), command);
            await store.SaveBeforeSendAsync(identity, BookingCommandCodec.Write(command), token);
            DemoJson.Save(Path.Combine(folder, "pending-saved.json"), new { job.RequestId, identity.CommandHash });
            var reply = await new DemoRpc(p).Client(3, new { type = "HOLD", tripId = 1, seatNo = job.Seat, reservationId = (Guid?)null }, job.RequestId, token, 60);
            DemoJson.Save(Path.Combine(folder, "send-reply.json"), reply);
            if (reply.GetProperty("status").GetString() == "FINAL")
            {
                DemoRpc.Require(reply.GetProperty("commandHash").GetString() == identity.CommandHash, "Worker FINAL hash mismatch.");
                await store.SaveResolvedAsync(job.RequestId, JsonSerializer.SerializeToUtf8Bytes(reply.GetProperty("result")), token);
            }
        }
        else if (job.Action == "Resolve")
        {
            var options = ConfigurationFile.ReadClient(p.Nodes[2].ClientConfig);
            var factory = new TlsClientNodeConnectionFactory(n => p.Nodes.Single(x => x.Id == n.NodeId).Pin,
                new ClientLoginRequest("C", p.Accounts["C"], p.DatasetId), "C");
            await using var routes = new ClientRouteManager(options, factory);
            var executor = new ClientCommandExecutor(store, routes, p.DatasetId, "C");
            var pending = await executor.RestorePendingAsync(token);
            DemoRpc.Require(pending.Any(x => x.Identity.RequestId == job.RequestId), "Expected durable pending command is missing.");
            var result = await executor.ResolvePendingAsync(job.RequestId, token);
            DemoRpc.Require(result.IsFinal, "Pending did not resolve to FINAL.");
            DemoJson.Save(Path.Combine(folder, "resolved.json"), new { job.RequestId, result.IsFinal, result = result.ResultPayload is { } bytes ? JsonDocument.Parse(bytes).RootElement.Clone() : default(JsonElement) });
        }
        else throw new InvalidDataException("Unsupported worker action.");
    }
}
