using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using De6.Booking.Domain;
using De6.Client.Sdk;
using De6.Cluster.Control;
using De6.Cluster.Replication;
using De6.Contracts;
using De6.Server.Host;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static async Task RunArchitectureReviewTests()
    {
        RunTest("Shared command codec accepts type/action and N/D UUID without changing meaning", () =>
        {
            var command = new CommandData(BookingAction.Confirm, 1, 2, Guid.NewGuid());
            foreach (string field in new[] { "type", "action" })
            foreach (string format in new[] { "N", "D" })
            {
                var json = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                { [field] = "CONFIRM", ["tripId"] = 1, ["seatNo"] = 2, ["reservationId"] = command.ReservationId!.Value.ToString(format) });
                AssertTrue(BookingCommandCodec.TryRead(json, out var actual, out _));
                AssertEqual(command, actual);
            }
            foreach (string json in new[] {
                "{\"type\":\"HOLD\",\"action\":\"CANCEL\",\"tripId\":1,\"seatNo\":2}",
                "{\"action\":\"HOLD\",\"tripId\":1,\"seatNo\":2,\"seatNo\":9}",
                "{\"action\":\"HOLD\",\"tripId\":\"1\",\"seatNo\":2}" })
            {
                using var document = JsonDocument.Parse(json);
                AssertTrue(!BookingCommandCodec.TryRead(document.RootElement, out _, out _));
            }
        });

        await RunTestAsync("Pending rejects identity/payload mismatch and refuses corrupt v1 pending after restart", async () =>
        {
            string root = ReviewRoot();
            try
            {
                var identity = Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 2).Identity;
                byte[] good = BookingCommandCodec.Write(identity.Command);
                byte[] wrong = BookingCommandCodec.Write(identity.Command with { SeatNo = 9 });
                await using (var store = new FileClientPendingStore(root, identity.DatasetId, "A"))
                {
                    try { await store.SaveBeforeSendAsync(identity, wrong, default); throw new Exception("Mismatch was accepted"); }
                    catch (InvalidDataException) { }
                    AssertEqual(0, (await store.ReadUnresolvedCommandsAsync(default)).Count);
                    await store.SaveBeforeSendAsync(identity, good, default);
                }
                string path = Directory.GetFiles(root, "pending.json", SearchOption.AllDirectories).Single();
                var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
                document["pending"]![0]!["canonicalCommandBase64"] = Convert.ToBase64String(wrong);
                string corrupt = document.ToJsonString();
                await File.WriteAllTextAsync(path, corrupt);
                try { await using var invalid = new FileClientPendingStore(root, identity.DatasetId, "A"); throw new Exception("Corrupt pending was accepted"); }
                catch (InvalidDataException) { }
                AssertEqual(corrupt, await File.ReadAllTextAsync(path));
            }
            finally { Directory.Delete(root, true); }
        });

        await RunTestAsync("SDK/dispatcher/coordinator reject GET_RESULT for reused ID with different command", async () =>
        {
            string root = ReviewRoot();
            try
            {
                var dataset = Fixtures.SampleDatasetId;
                var storage = new FakeBookingStore();
                await using var coordinator = new CommandCoordinator(dataset, new FakeAuthorityGate { LeaderId = 3 }, storage,
                    new FakeReplicationPipeline { AckNodeId = 2 });
                var original = Fixtures.CreateHoldCommand(dataset, Guid.NewGuid(), "A", 1);
                AssertEqual(TransportStatus.Final, (await coordinator.SubmitAsync(original, default)).Status);
                var changed = Fixtures.CreateHoldCommand(dataset, original.Identity.RequestId, "A", 2).Identity;
                var factory = new ReviewConnections(dataset, coordinator) { DropMutations = true };
                await using var store = new FileClientPendingStore(root, dataset, "A");
                await using var routes = new ClientRouteManager(ReviewOptions(dataset), factory);
                var executor = new ClientCommandExecutor(store, routes, dataset, "A");
                var response = await executor.ExecuteAsync(changed, BookingCommandCodec.Write(changed.Command), _ => null);
                AssertEqual("REQUEST_CONFLICT", response.Payload.GetProperty("error").GetString());
                var pending = (await store.ReadUnresolvedCommandsAsync(default)).Single();
                AssertEqual(ResultCodes.RequestConflict, pending.RejectionCode);
                AssertEqual(0, (await store.ReadResolvedAsync(default)).Count);
                int calls = factory.Calls;
                await executor.ResolvePendingAsync(changed.RequestId);
                AssertEqual(calls, factory.Calls);
                AssertEqual(1, storage.AppliedEvents.Count);
                AssertEqual(SeatStatus.Available, storage.Seats[2].Status);
            }
            finally { Directory.Delete(root, true); }
        });

        foreach (string? substitutedHash in new string?[] { null, new('f', 64), "valid" })
        await RunTestAsync($"GET_RESULT verifies server command hash before saving FINAL: {substitutedHash ?? "missing"}", async () =>
        {
            string root = ReviewRoot();
            try
            {
                var dataset = Fixtures.SampleDatasetId;
                await using var coordinator = new CommandCoordinator(dataset, new FakeAuthorityGate { LeaderId = 3 }, new FakeBookingStore(),
                    new FakeReplicationPipeline { AckNodeId = 2 });
                var command = Fixtures.CreateHoldCommand(dataset, Guid.NewGuid(), "A", 2);
                AssertEqual(TransportStatus.Final, (await coordinator.SubmitAsync(command, default)).Status);
                var factory = new ReviewConnections(dataset, coordinator) { ReplaceLookupHash = true, LookupHash = substitutedHash };
                await using var store = new FileClientPendingStore(root, dataset, "A");
                await store.SaveBeforeSendAsync(command.Identity, BookingCommandCodec.Write(command.Identity.Command), default);
                await using var routes = new ClientRouteManager(ReviewOptions(dataset), factory);
                var resolver = new ClientResultResolver(store, routes, dataset, "A");
                var pending = (await store.ReadUnresolvedCommandsAsync(default)).Single();
                if (substitutedHash == "valid")
                {
                    AssertTrue((await resolver.ResolveAsync(pending)).IsFinal);
                    AssertEqual(0, (await store.ReadUnresolvedCommandsAsync(default)).Count);
                }
                else
                {
                    try { await resolver.ResolveAsync(pending); throw new Exception("Unbound FINAL was accepted"); }
                    catch (InvalidDataException) { }
                    AssertEqual(1, (await store.ReadUnresolvedCommandsAsync(default)).Count);
                    AssertEqual(0, (await store.ReadResolvedAsync(default)).Count);
                }
            }
            finally { Directory.Delete(root, true); }
        });

        foreach (bool stopAuthority in new[] { false, true })
        await RunTestAsync($"Replication reconciliation survives old retry limit; authority stop={stopAuthority}", async () =>
        {
            var control = ReviewReadyControl(3);
            var storage = new ReviewStore(control);
            var sender = new ReviewReplicaSender();
            var clock = new RetryStepClock();
            var logs = new ConcurrentQueue<string>();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, storage, sender,
                timeProvider: clock, diagnostic: logs.Enqueue);
            var command = Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 2);
            AssertEqual(TransportStatus.Unknown, (await coordinator.SubmitAsync(command, default)).Status);
            for (int i = 0; i < 5; i++)
            {
                await ReviewUntil(() => clock.HasTimer);
                clock.Step();
                int expected = i + 2;
                await ReviewUntil(() => sender.Calls >= expected);
            }
            AssertEqual(6, sender.Calls); // The former implementation stopped at four total calls.
            AssertTrue(!control.CanServe);
            AssertEqual(command.Identity.RequestId, coordinator.RuntimeStatus.PendingRequestId);
            AssertEqual(1, storage.Inner.AppliedEvents.Count);
            await ReviewUntil(() => clock.HasTimer);
            if (stopAuthority) control.BlockUncertain();
            sender.Online = true;
            clock.Step();
            await ReviewUntil(() => stopAuthority ? coordinator.RuntimeStatus.PendingRequestId is null : control.CanServe);
            AssertEqual(stopAuthority ? 6 : 7, sender.Calls);
            AssertEqual(stopAuthority ? 0L : 1L, control.Snapshot.StableIndex);
            AssertTrue(sender.Entries.All(entry => ReferenceEquals(entry, sender.Entries.First())));
            AssertTrue(clock.Delays.All(delay => delay <= TimeSpan.FromMilliseconds(15250)));
            AssertEqual(1, storage.Inner.AppliedEvents.Count);
            if (!stopAuthority)
            {
                var reply = await coordinator.GetResultAsync(command.Identity.RequestId, "A");
                AssertEqual(TransportStatus.Final, reply.Status);
                AssertEqual(command.Identity.CommandHash, reply.CommandHash);
                AssertTrue(logs.Any(line => line.Contains("replication_resumed")));
            }
        });

        await RunTestAsync("Reconciliation retains pending through transient failure and rejects a mismatched receipt", async () =>
        {
            var control = ReviewReadyControl(3); var sender = new ReviewReplicaSender(); var clock = new RetryStepClock();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, new ReviewStore(control), sender,
                timeProvider: clock, diagnostic: _ => { });
            AssertEqual(TransportStatus.Unknown, (await coordinator.SubmitAsync(
                Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 2), default)).Status);
            sender.ThrowTransient = true;
            await ReviewUntil(() => clock.HasTimer); clock.Step();
            await ReviewUntil(() => sender.Calls == 2 && clock.HasTimer);
            sender.ThrowTransient = false; sender.Online = true; sender.WrongReceipt = true;
            clock.Step(); await ReviewUntil(() => sender.Calls == 3 && clock.HasTimer);
            AssertTrue(!control.CanServe); AssertEqual(0L, control.Snapshot.StableIndex);
            sender.WrongReceipt = false; clock.Step();
            await ReviewUntil(() => control.CanServe);
            AssertEqual(1L, control.Snapshot.StableIndex);
        });

        await RunTestAsync("Cluster status exposes blocked reason and retry telemetry through the wire codec", async () =>
        {
            var dataset = Fixtures.SampleDatasetId; var control = ReviewReadyControl(3);
            var sender = new ReviewReplicaSender(); var clock = new RetryStepClock();
            await using var coordinator = new CommandCoordinator(dataset, control, new ReviewStore(control), sender,
                timeProvider: clock, diagnostic: _ => { });
            AssertEqual(TransportStatus.Unknown, (await coordinator.SubmitAsync(
                Fixtures.CreateHoldCommand(dataset, Guid.NewGuid(), "A", 2), default)).Status);
            var dispatcher = new ClientRequestDispatcher(dataset, 3, control, coordinator, new ClientSessionManager([]), sqlHealthy: () => true);
            async Task<ClientNodeStatus> ReadStatus()
            {
                var request = new ClientEnvelope(1, dataset, Guid.NewGuid(), Guid.NewGuid(), 1,
                    JsonSerializer.SerializeToElement(new { type = "GET_CLUSTER_STATUS" }));
                using var payload = JsonDocument.Parse(await dispatcher.DispatchAsync(request, null, _ => { }, default));
                return new ClientNodeWireProtocol().ParseGetClusterStatusResponse(
                    WireCodec.SerializeEnvelope(request with { SenderId = 3, Payload = payload.RootElement.Clone() }), dataset, 3, request.CorrelationId);
            }
            var blocked = await ReadStatus();
            AssertEqual("REPLICATION_UNCERTAIN", blocked.BlockReason);
            AssertEqual<int?>(0, blocked.QueueDepth);
            AssertEqual<long?>(0, blocked.ReplicationRetryCount);
            await ReviewUntil(() => clock.HasTimer); clock.Step();
            await ReviewUntil(() => sender.Calls == 2 && clock.HasTimer);
            AssertEqual<long?>(1, (await ReadStatus()).ReplicationRetryCount);
            sender.Online = true; clock.Step(); await ReviewUntil(() => control.CanServe);
            var ready = await ReadStatus();
            AssertEqual<string?>(null, ready.BlockReason);
            AssertEqual(1L, ready.StableIndex);
        });

        foreach (bool frozen in new[] { false, true })
        await RunTestAsync($"Fatal replication reply cannot reopen pending or change a frozen recovery, frozen={frozen}", async () =>
        {
            var control = ReviewReadyControl(3); var sender = new ReviewReplicaSender(); var clock = new RetryStepClock();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, new ReviewStore(control), sender,
                timeProvider: clock, diagnostic: _ => { });
            AssertEqual(TransportStatus.Unknown, (await coordinator.SubmitAsync(
                Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 2), default)).Status);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource<ReplicationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            sender.Override = _ => { started.TrySetResult(); return finish.Task; };
            await ReviewUntil(() => clock.HasTimer); clock.Step();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (frozen) await control.BeginMaintenanceAsync(1);
            finish.SetResult(new ReplicationOutcome(null) { PeerResponses = [new(2, "PREFIX_CONFLICT", null)] });
            await ReviewUntil(() => coordinator.RuntimeStatus.PendingRequestId is null);
            AssertEqual(frozen ? ServingRole.Maintenance : ServingRole.BlockedUncertain, control.Snapshot.Role);
            AssertTrue(!control.CanServe); AssertEqual(0L, control.Snapshot.StableIndex);
            AssertTrue(!clock.HasTimer);
        });

        await RunTestAsync("Freeze between the pending check and conflict handling preserves maintenance", async () =>
        {
            var control = ReviewReadyControl(3); var sender = new ReviewReplicaSender(); var clock = new RetryStepClock();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, new ReviewStore(control), sender,
                timeProvider: clock, diagnostic: _ => { });
            AssertEqual(TransportStatus.Unknown, (await coordinator.SubmitAsync(
                Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 2), default)).Status);
            // Force the legal interleaving after IsPendingReplication has returned true,
            // before the coordinator acts on a fatal reply. The response itself is immutable.
            sender.Override = _ => Task.FromResult(new ReplicationOutcome(null)
            {
                PeerResponses = new FreezeBeforeConflict(() => control.BeginMaintenanceAsync(1).GetAwaiter().GetResult())
            });
            await ReviewUntil(() => clock.HasTimer); clock.Step();
            await ReviewUntil(() => coordinator.RuntimeStatus.PendingRequestId is null);
            AssertEqual(ServingRole.Maintenance, control.Snapshot.Role);
            AssertEqual(0L, control.Snapshot.StableIndex);
            AssertTrue(!control.CanServe);
        });

        await RunTestAsync("Shutdown cancels a paused reconciliation without requiring its retry timer to fire", async () =>
        {
            var control = ReviewReadyControl(3); var clock = new RetryStepClock();
            var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId, control, new ReviewStore(control), new ReviewReplicaSender(),
                timeProvider: clock, diagnostic: _ => { });
            AssertEqual(TransportStatus.Unknown, (await coordinator.SubmitAsync(
                Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId, Guid.NewGuid(), "A", 2), default)).Status);
            await ReviewUntil(() => clock.HasTimer);
            await coordinator.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
            AssertTrue(!control.CanServe); AssertTrue(!clock.HasTimer);
        });

        await RunTestAsync("One blackholed peer cannot stall healthy heartbeats; actual leader loss still elects only a candidate", async () =>
        {
            var controls = new Dictionary<int, ClusterControl> { [2] = ReviewReadyControl(2), [3] = ReviewReadyControl(3) };
            var workers = new Dictionary<int, HostElectionWorker>();
            int healthyHeartbeats = 0, activeToDeadPeer = 0, maximumToDeadPeer = 0;
            bool primaryLost = false;
            var membership = ReviewOptions(Fixtures.SampleDatasetId).Servers;
            foreach (int id in new[] { 2, 3 })
            {
                int source = id;
                workers[id] = new HostElectionWorker(controls[id], membership, async (target, payload, token) =>
                {
                    if (target == 1 || Volatile.Read(ref primaryLost) && source == 3)
                    {
                        if (target == 1 && source == 2)
                        {
                            int active = Interlocked.Increment(ref activeToDeadPeer);
                            maximumToDeadPeer = Math.Max(maximumToDeadPeer, active);
                        }
                        try { await Task.Delay(TimeSpan.FromSeconds(5), token); throw new IOException("blackhole"); }
                        finally { if (target == 1 && source == 2) Interlocked.Decrement(ref activeToDeadPeer); }
                    }
                    if (source == 3 && target == 2) Interlocked.Increment(ref healthyHeartbeats);
                    var envelope = new ClientEnvelope(1, Fixtures.SampleDatasetId, Guid.NewGuid(), Guid.NewGuid(), source,
                        JsonSerializer.SerializeToElement(payload));
                    await workers[target].HandleAsync(envelope.Payload.GetProperty("type").GetString()!, envelope,
                        new AuthenticatedPeerIdentity(source, new string((char)('0' + source), 64)), token);
                });
            }
            using var stop = new CancellationTokenSource();
            Task first = workers[2].RunAsync(stop.Token), second = workers[3].RunAsync(stop.Token);
            try
            {
                await Task.Delay(6300);
                AssertTrue(healthyHeartbeats >= 5);
                AssertEqual<int?>(null, controls[2].Snapshot.ElectionCandidateId);
                AssertEqual(1, maximumToDeadPeer);
                Volatile.Write(ref primaryLost, true);
                await ReviewUntil(() => controls[2].Snapshot.ElectionCandidateId == 2, TimeSpan.FromSeconds(6));
                AssertTrue(!controls[2].CanServe);
            }
            finally { stop.Cancel(); await Task.WhenAll(first, second); }
        });
    }

    private static string ReviewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "de6-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); return root;
    }

    private static ClientOptions ReviewOptions(Guid dataset) => new(1, "A", dataset,
        Enumerable.Range(1, 3).Select(id => new NodeEndpoint(id, "127.0.0.1", 9000 + id, 9100 + id)).ToArray(), "data/clients/c1");

    private static ClusterControl ReviewReadyControl(int node)
    {
        var dataset = Fixtures.SampleDatasetId; var authority = new AcceptedAuthority(1, 3);
        var manifest = new RecoveryManifest(Guid.NewGuid(), dataset, RecoveryRunKind.Bootstrap, null, authority,
            new[] { 1, 2, 3 }, StorageSchema.CurrentVersion, 0, ClusterRecoveryPlanner.SeedHash(dataset), new byte[32]);
        var reports = new[] { 1, 2, 3 }.Select(id => new RecoveryManifestReadback(id, manifest, authority, StorageSchema.CurrentVersion, 0,
            manifest.HeadHash, manifest.BusinessDigest, true, true));
        var control = new ClusterControl(node, dataset);
        control.ApplyVerifiedActivation(RecoveryManifestReadbackVerifier.Verify(manifest, reports));
        return control;
    }

    private static async Task ReviewUntil(Func<bool> condition, TimeSpan? timeout = null)
    {
        using var limit = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(5, limit.Token);
    }

    private sealed class ReviewStore(ClusterControl control) : De6.Booking.Domain.IBookingStore
    {
        internal readonly FakeBookingStore Inner = new();
        public long GetStableIndex() => control.Snapshot.StableIndex;
        public async ValueTask<ExistingRequestRecord?> FindByRequestIdAsync(Guid id, CancellationToken token = default)
        {
            var record = await Inner.FindByRequestIdAsync(id, token);
            return record is null ? null : record with { IsStable = record.LogIndex <= GetStableIndex() };
        }
        public ValueTask<StableSnapshot> ReadSeatsSnapshotAsync(long index, CancellationToken token = default) => Inner.ReadSeatsSnapshotAsync(index, token);
        public ValueTask<StableReservationsSnapshot> ReadReservationsSnapshotAsync(string owner, long index, CancellationToken token = default) => Inner.ReadReservationsSnapshotAsync(owner, index, token);
        public Task MarkStableAsync(long index, ServingAuthorityStamp authority, CancellationToken token = default) { control.PublishStableIndex(authority, index); return Task.CompletedTask; }
        public async Task<StoreApplyResult> DecideAndApplyAsync(AuthenticatedCommand command, ServingAuthorityStamp authority, long index, CancellationToken token = default)
        {
            using var lease = control.EnterAdmittedPrimary(authority, index);
            var result = await Inner.DecideAndApplyAsync(command, authority, index, token);
            control.RecordLocalAppliedIndex(index); return result;
        }
    }

    private sealed class ReviewReplicaSender : IReplicaSender
    {
        internal int Calls;
        internal bool Online, ThrowTransient, WrongReceipt;
        internal Func<PersistedEvent, Task<ReplicationOutcome>>? Override;
        internal readonly ConcurrentQueue<PersistedEvent> Entries = new();
        public Task<ReplicationOutcome> EnsureOneBackupAsync(PersistedEvent entry, TimeSpan deadline, CancellationToken token)
        {
            Entries.Enqueue(entry); Interlocked.Increment(ref Calls);
            if (Override is not null) return Override(entry);
            if (ThrowTransient) throw new IOException("temporary disconnect");
            return Task.FromResult(new ReplicationOutcome(Online ? new AppliedReceipt(2, entry.Epoch, entry.Epoch,
                entry.LogIndex, WrongReceipt ? Guid.NewGuid() : entry.EventId, entry.EventHash, null) : null));
        }
    }

    private sealed class RetryStepClock : TimeProvider
    {
        private readonly ConcurrentQueue<StepTimer> _timers = new();
        internal readonly List<TimeSpan> Delays = [];
        internal bool HasTimer => _timers.Any(timer => !timer.Disposed);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new StepTimer(callback, state);
            lock (Delays) Delays.Add(dueTime);
            _timers.Enqueue(timer); return timer;
        }
        internal void Step()
        {
            while (_timers.TryDequeue(out var timer))
                if (!timer.Disposed) { timer.Callback(timer.State); return; }
            throw new InvalidOperationException("No retry timer is pending");
        }
        private sealed class StepTimer(TimerCallback callback, object? state) : ITimer
        {
            internal readonly TimerCallback Callback = callback;
            internal readonly object? State = state;
            internal volatile bool Disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period) => !Disposed;
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private sealed class FreezeBeforeConflict(Action freeze) : IReadOnlyList<PeerAppendResponse>
    {
        public int Count => 1;
        public PeerAppendResponse this[int index] => index == 0 ? new(2, "PREFIX_CONFLICT", null) : throw new IndexOutOfRangeException();
        public IEnumerator<PeerAppendResponse> GetEnumerator()
        {
            freeze();
            yield return this[0];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ReviewConnections(Guid dataset, ICommandCoordinator coordinator) : IClientNodeConnectionFactory
    {
        internal bool DropMutations, ReplaceLookupHash;
        internal string? LookupHash;
        internal int Calls;
        public Task<IClientNodeConnection> ConnectAsync(NodeEndpoint endpoint, CancellationToken token) =>
            Task.FromResult<IClientNodeConnection>(new Connection(endpoint.NodeId, this, dataset, coordinator));
        private sealed class Connection(int node, ReviewConnections owner, Guid dataset, ICommandCoordinator coordinator) : IClientNodeConnection
        {
            public int NodeId => node;
            public Task<ClientNodeStatus> GetClusterStatusAsync(Guid _, CancellationToken token) => Task.FromResult(
                new ClientNodeStatus(node, dataset, node == 3 ? ClientNodeRole.PrimaryReady : ClientNodeRole.BackupReady, 1, 3, true, 1, 1, 0));
            public async Task<ClientEnvelope> SendAsync(ClientEnvelope request, CancellationToken token)
            {
                Interlocked.Increment(ref owner.Calls);
                bool lookup = request.Payload.TryGetProperty("type", out var type) && type.GetString() == "GET_RESULT";
                if (!lookup && owner.DropMutations) throw new IOException("Dropped before delivery");
                var dispatcher = new ClientRequestDispatcher(dataset, node, ReviewReadyControl(node), coordinator, new ClientSessionManager([]));
                var session = new ClientSessionRecord("fixture", "A", dataset, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1));
                string json = await dispatcher.DispatchAsync(request, session, _ => { }, token);
                if (lookup && owner.ReplaceLookupHash && owner.LookupHash != "valid")
                {
                    var payload = JsonNode.Parse(json)!;
                    if (owner.LookupHash is null) payload.AsObject().Remove("commandHash"); else payload["commandHash"] = owner.LookupHash;
                    json = payload.ToJsonString();
                }
                using var document = JsonDocument.Parse(json);
                return new(1, dataset, Guid.NewGuid(), request.CorrelationId, node, document.RootElement.Clone(), request.RequestId);
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
