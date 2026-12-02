using System.Text.Json;
using De6.Booking.Domain;
using De6.Cluster.Replication;
using De6.Contracts;
using De6.Server.Host;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static async Task RunShutdownAndBackupReviewTests()
    {
        await RunTestAsync("Shutdown after local commit keeps UNKNOWN and rejects queued work before Apply", async () =>
        {
            var store = new FakeBookingStore();
            var gate = new FakeAuthorityGate();
            var sender = new ShutdownReplicaSender();
            var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, gate, store, sender);
            var first = coordinator.SubmitAsync(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 1), default);
            await sender.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var queued = coordinator.SubmitAsync(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "B", 2), default);
            await coordinator.DisposeAsync();
            AssertEqual(TransportStatus.Unknown, (await first).Status);
            AssertEqual(TransportStatus.ClusterNotReady, (await queued).Status);
            AssertEqual(1, store.AppliedEvents.Count);
            AssertEqual(0L, store.StableIndex);
            AssertTrue(!gate.CanServe);
        });

        await RunTestAsync("Shutdown during backup preflight leaves SQL untouched", async () =>
        {
            var store = new FakeBookingStore();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, new FakeAuthorityGate(), store,
                new ShutdownReplicaSender(), backupPreflight: async (_, _, token) =>
                {
                    started.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    return true;
                });
            var reply = coordinator.SubmitAsync(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 1), default);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await coordinator.DisposeAsync();
            AssertEqual(TransportStatus.ClusterNotReady, (await reply).Status);
            AssertEqual(0, store.AppliedEvents.Count);
        });

        var payloads = new (string Json, bool Ready)[]
        {
            ("{\"status\":\"OK\",\"epoch\":2,\"acceptedLeaderId\":3,\"localAppliedIndex\":10}", true),
            ("{\"status\":\"OK\"}", false),
            ("{\"status\":\"OK\",\"epoch\":1,\"acceptedLeaderId\":3,\"localAppliedIndex\":10}", false),
            ("{\"status\":\"OK\",\"epoch\":2,\"acceptedLeaderId\":1,\"localAppliedIndex\":10}", false),
            ("{\"status\":\"OK\",\"epoch\":2,\"acceptedLeaderId\":3,\"localAppliedIndex\":9}", false),
            ("{\"status\":\"OK\",\"epoch\":2,\"acceptedLeaderId\":3,\"localAppliedIndex\":11}", false),
            ("{\"status\":\"CLUSTER_NOT_READY\",\"epoch\":2,\"acceptedLeaderId\":3,\"localAppliedIndex\":10}", false),
            ("{\"status\":\"OK\",\"epoch\":\"2\",\"acceptedLeaderId\":3,\"localAppliedIndex\":10}", false),
            ("null", false)
        };
        foreach (var (json, ready) in payloads)
            RunTest($"Backup readiness validates authority and exact prefix: {json}", () =>
            {
                using var document = JsonDocument.Parse(json);
                AssertEqual(ready, HostTlsRuntime.ObserveBackupResponse(document.RootElement, 1,
                    new AcceptedAuthority(2, 3), 10, new FollowerProgressTracker([1, 2])));
            });
    }

    private sealed class ShutdownReplicaSender : IReplicaSender
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ReplicationOutcome> EnsureOneBackupAsync(PersistedEvent entry, TimeSpan deadline, CancellationToken shutdown)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, shutdown);
            return new(null);
        }
    }
}
