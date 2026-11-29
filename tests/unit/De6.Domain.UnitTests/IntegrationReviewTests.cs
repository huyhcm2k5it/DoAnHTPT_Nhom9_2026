using System.Diagnostics;
using System.Text.Json;
using De6.Booking.Domain;
using De6.Cluster.Replication;
using De6.Contracts;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static async Task RunIntegrationReviewTests()
    {
        await RunTestAsync("G2 detailed GAP preserves the receiver's expected index", async () =>
        {
            var pair = await CreateLoopbackChannelPairAsync();
            await using var client = pair.ClientChannel;
            await using var server = pair.ServerChannel;
            var node = new NetworkPeerChannel(2, 1, Fixtures.SampleDatasetId, client);
            var response = Task.Run(async () =>
            {
                var request = WireCodec.DeserializeEnvelope(await server.ReadFrameAsync(CancellationToken.None));
                using var json = JsonDocument.Parse(WireCodec.CreateAckAppliedPayloadJson("GAP", error: "Gap", expectedIndex: 2));
                var reply = new ClientEnvelope(1, request.DatasetId, Guid.NewGuid(), request.CorrelationId, 2, json.RootElement.Clone());
                await server.WriteFrameAsync(WireCodec.SerializeEnvelope(reply), CancellationToken.None);
            });
            var result = await node.SendAppendApplyDetailedAsync(Fixtures.CreateSamplePersistedEvent(3), TimeSpan.FromSeconds(2), CancellationToken.None);
            await response;
            AssertEqual("GAP", result.Status);
            AssertEqual(2L, result.ExpectedIndex);
            AssertNull(result.Receipt);
        });
        await RunTestAsync("G2 a peer ignoring cancellation cannot hold the sender beyond its deadline", async () =>
        {
            var watch = Stopwatch.StartNew();
            var sender = new SynchronousReplicaSender([new NeverCompletesPeer()]);
            var result = await sender.EnsureOneBackupAsync(Fixtures.CreateSamplePersistedEvent(1),
                TimeSpan.FromMilliseconds(50), CancellationToken.None);
            AssertTrue(result.IsUncertain && watch.Elapsed < TimeSpan.FromSeconds(2));
        });
        await RunTestAsync("G2 healthy slower backup receives the event before the bounded attempt completes", async () =>
        {
            var fast = new DelayedPeer(2, 0); var slow = new DelayedPeer(3, 150);
            var sender = new SynchronousReplicaSender([fast, slow]);
            var result = await sender.EnsureOneBackupAsync(Fixtures.CreateSamplePersistedEvent(1), TimeSpan.FromSeconds(1), default);
            AssertTrue(!result.IsUncertain && fast.Index == 1 && slow.Index == 1);
            fast.Down = true;
            var next = await sender.EnsureOneBackupAsync(Fixtures.CreateSamplePersistedEvent(2), TimeSpan.FromSeconds(1), default);
            AssertTrue(next.MatchingReceipt?.NodeId == 3 && slow.Index == 2);
        });
        await RunTestAsync("G2 a stalled second peer cannot discard the first durable ACK", async () =>
        {
            var sender = new SynchronousReplicaSender([new DelayedPeer(2, 0), new NeverCompletesPeer(3)]);
            var clock = Stopwatch.StartNew();
            var result = await sender.EnsureOneBackupAsync(Fixtures.CreateSamplePersistedEvent(1), TimeSpan.FromMilliseconds(80), default);
            AssertTrue(!result.IsUncertain && clock.Elapsed < TimeSpan.FromSeconds(2));
        });
        RunTest("G4 6000 history checkpoints cross page boundaries within the frame budget", () =>
        {
            var points = new List<RecoveryHistoryCheckpoint>();
            byte[] previous = [];
            for (int i = 0; i <= 6000; i++)
            {
                byte[] head = System.Security.Cryptography.SHA256.HashData(BitConverter.GetBytes(i));
                points.Add(new(i, previous, head, new byte[32])); previous = head;
            }
            var summary = new RecoveryHistorySummary(Guid.NewGuid(), 3, Fixtures.SampleDatasetId, 2,
                new AcceptedAuthority(1, 3), 6000, previous, new byte[32], true, true, points.Count);
            var assembler = new RecoveryHistoryAssembler(summary);
            while (!assembler.Complete)
            {
                var page = new RecoveryCheckpointPage(summary.RunId, 3, summary.DatasetId, 6000, assembler.Count,
                    points.Skip(assembler.Count).Take(PagingLimits.RecoveryCheckpoints).ToArray());
                var json = JsonSerializer.SerializeToElement(new { status = "OK", page });
                var frame = WireCodec.SerializeEnvelope(new ClientEnvelope(1, summary.DatasetId, Guid.NewGuid(), Guid.NewGuid(), 3, json));
                AssertTrue(frame.Length < PagingLimits.TargetPayloadBytes);
                De6.Transport.Tcp.FrameCodec.Encode(frame.Span);
                var wirePage = json.GetProperty("page").Deserialize<RecoveryCheckpointPage>()!;
                int before = assembler.Count;
                try { assembler.Add(wirePage with { RunId = Guid.NewGuid() }); throw new Exception("Wrong run accepted"); }
                catch (InvalidDataException) { }
                try { assembler.Add(wirePage with { FrozenIndex = 6001 }); throw new Exception("Wrong K accepted"); }
                catch (InvalidDataException) { }
                try { assembler.Add(wirePage with { StartIndex = before + 1 }); throw new Exception("Skipped range accepted"); }
                catch (InvalidDataException) { }
                assembler.Add(wirePage);
                try { assembler.Add(wirePage); throw new Exception("Duplicate page accepted"); }
                catch (InvalidDataException) { }
            }
            AssertEqual(6001, assembler.Count);
        });
        await RunTestAsync("G1 no verified backup blocks all three authoritative read APIs", async () =>
        {
            var gate = new FakeAuthorityGate();
            var store = new FakeBookingStore();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, gate, store,
                new SynchronousReplicaSender([]), backupPreflight: (_, _, _) => Task.FromResult(false));
            try { await coordinator.GetSeatsAsync(); throw new Exception("Read succeeded without backup."); }
            catch (InvalidOperationException) { }
            try { await coordinator.GetMyReservationsAsync("A"); throw new Exception("Read succeeded without backup."); }
            catch (InvalidOperationException) { }
            AssertEqual(TransportStatus.ClusterNotReady, (await coordinator.GetResultAsync(Guid.NewGuid(), "A")).Status);
            AssertEqual(0, store.AppliedEvents.Count);
        });
    }

    private sealed class DelayedPeer(int id, int delay) : IPeerChannel
    {
        public int TargetNodeId => id;
        public long Index;
        public bool Down;
        public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry, TimeSpan timeout, CancellationToken token)
        {
            if (Down) return null;
            await Task.Delay(delay, token);
            if (entry.LogIndex != Index + 1) return null;
            Index = entry.LogIndex;
            return new(id, entry.Epoch, entry.Epoch, entry.LogIndex, entry.EventId, entry.EventHash, null);
        }
    }

    private sealed class NeverCompletesPeer(int nodeId = 2) : IPeerChannel
    {
        public int TargetNodeId => nodeId;
        public Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry, TimeSpan timeout, CancellationToken token) =>
            new TaskCompletionSource<AppliedReceipt?>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
    }
}
