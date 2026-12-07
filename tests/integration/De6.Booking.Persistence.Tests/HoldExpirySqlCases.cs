using De6.Booking.Domain;
using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Cluster.Replication;
using De6.Contracts;
using De6.Server.Host;
using Microsoft.Data.SqlClient;

internal static class HoldExpirySqlCases
{
    private static readonly Guid Dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
    private static readonly DateTime Start = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    internal static async Task Run(string server)
    {
        await using (var f = await Fixture.Create(server))
        {
            var holdCommand = AdvancedCases.Cmd();
            var held = await f.Apply(holdCommand);
            var row = BookingEventCodec.Decode(held.Event).Decision.ReservationAfter!;
            var expiry = Expiry(row);
            SqlTest.Require(BookingEventCodec.Decode(held.Event).ProtocolVersion == 2 &&
                (await f.Store.ReadMyReservationsAsync("A", f.Index)).Reservations.Single().ExpiresAtUtc == Start.AddSeconds(60),
                "Fresh SQL HOLD did not persist its original 60-second deadline.");
            f.Clock.Set(Start.AddSeconds(59));
            await NotApplicable(() => f.Apply(expiry.ToCommand().Identity), "EXPIRY_NOT_DUE");
            SqlTest.Require(!f.Gate.Blocked && await f.Count("OperationLog") == 1 &&
                await f.Store.InspectLocalRequestAsync(expiry.RequestId) is null &&
                (await f.Store.ReadDueExpiriesAsync(f.Index, f.Clock.GetUtcNow().UtcDateTime)).Count == 0,
                "Early expiry blocked serving, consumed its identity, or appeared due too early.");
            f.Clock.Set(Start.AddSeconds(60));
            var rejectedConfirm = await f.Apply(AdvancedCases.Cmd(BookingAction.Confirm, reservation: row.ReservationId));
            SqlTest.Require(BookingEventCodec.Decode(rejectedConfirm.Event).Result.Code == ResultCodes.ReservationExpired &&
                await f.Count("Tickets") == 0 && (await f.Store.ReadStableSnapshotAsync(f.Index)).Seats[0].Status == SeatStatus.Held,
                "Boundary CONFIRM issued a ticket or released a seat outside expiry.");
            var due = await f.Store.ReadDueExpiriesAsync(f.Index, f.Clock.GetUtcNow().UtcDateTime);
            SqlTest.Require(due.Count == 1 && due[0] == expiry, "Due scan changed its persisted expiry identity.");
            var expired = await f.Apply(expiry.ToCommand().Identity);
            var duplicate = await f.Apply(expiry.ToCommand().Identity);
            var original = await f.Store.ReadStableResultAsync(holdCommand.RequestId, "A", f.Index);
            SqlTest.Require(duplicate.ExistingResult && duplicate.Event.EventId == expired.Event.EventId &&
                await f.Count("OperationLog") == 3 && (await f.Store.ReadStableSnapshotAsync(f.Index)).Seats[0].Status == SeatStatus.Available &&
                CanonicalProtocol.DeserializeBusinessResult(original!.ResultPayload.Span).Code == ResultCodes.OkHeld,
                "Expiry duplicated an event, changed HOLD's historical result, or failed to release its own seat.");
            Console.WriteLine("PASS real SQL TTL at 59/60s rejects late CONFIRM, keeps original IDs and expires once through an event");

            f.Clock.Set(Start.AddSeconds(61));
            var fresh = await f.Apply(AdvancedCases.Cmd());
            var freshRow = BookingEventCodec.Decode(fresh.Event).Decision.ReservationAfter!;
            await f.Apply(expiry.ToCommand().Identity); // Historical expiry retry returns its original result only.
            SqlTest.Require((await f.Store.ReadStableSnapshotAsync(f.Index)).Seats[0].ReservationId == freshRow.ReservationId,
                "Retry of an expired old reservation released the new hold.");
            await f.Apply(AdvancedCases.Cmd(BookingAction.Cancel, reservation: freshRow.ReservationId));
            f.Clock.Set(Start.AddSeconds(63));
            var freshAgain = BookingEventCodec.Decode((await f.Apply(AdvancedCases.Cmd())).Event).Decision.ReservationAfter!;
            await NotApplicable(() => f.Apply(Expiry(freshRow).ToCommand().Identity), "EXPIRY_OBSOLETE");
            f.Clock.Set(Start.AddSeconds(122)); // One second before the new hold's deadline.
            var sold = BookingEventCodec.Decode((await f.Apply(AdvancedCases.Cmd(BookingAction.Confirm, reservation: freshAgain.ReservationId))).Event);
            f.Clock.Set(Start.AddSeconds(200));
            await NotApplicable(() => f.Apply(Expiry(freshAgain).ToCommand().Identity), "EXPIRY_OBSOLETE");
            var again = BookingEventCodec.Decode((await f.Apply(AdvancedCases.Cmd(BookingAction.Confirm, reservation: freshAgain.ReservationId))).Event);
            SqlTest.Require(!f.Gate.Blocked && sold.Result.Code == ResultCodes.OkSold && again.Result.Code == ResultCodes.AlreadyConfirmed &&
                sold.Result.TicketId == again.Result.TicketId && await f.Count("Tickets") == 1 &&
                (await f.Store.ReadDueExpiriesAsync(f.Index, f.Clock.GetUtcNow().UtcDateTime)).Count == 0,
                "A stale expiry changed a fresh hold or invalidated an already issued ticket.");
            var audit = await f.Store.AuditLocalAsync();
            SqlTest.Require(audit.MatchesHistory, "TTL projection differs from replay/oracle.");
            Console.WriteLine("PASS stale/cancelled expiry cannot touch a new hold; SOLD stays sold and keeps the same ticket");

            await using var backupDb = await TestDatabase.Create(server, 2);
            var backup = new SqlBookingStore(new(backupDb.ConnectionString, Dataset, 2), new TestGate(),
                new ExpiringBookingDecisionEngine(), timeProvider: new Clock(Start.AddYears(1)));
            foreach (var entry in f.Entries) await backup.AppendAndApplyAsync(entry, new(1, new(1, 1)));
            var replayed = await backup.AuditLocalAsync();
            SqlTest.Require(replayed.MatchesHistory && replayed.HeadHash.Span.SequenceEqual(audit.HeadHash.Span) &&
                replayed.BusinessDigest.Span.SequenceEqual(audit.BusinessDigest.Span),
                "A follower re-evaluated recorded decisions using its own later clock.");
            Console.WriteLine("PASS real SQL v2 replica applies recorded decision time despite a one-year clock difference");
        }

        await using (var f = await Fixture.Create(server, legacy: true))
        {
            var command = AdvancedCases.Cmd();
            var original = await f.Apply(command);
            SqlTest.Require(BookingEventCodec.Decode(original.Event).ProtocolVersion == 1, "Legacy fixture is not v1.");
            f.Store = new(new(f.Database.ConnectionString, Dataset, 1), f.Gate, new ExpiringBookingDecisionEngine(), timeProvider: f.Clock);
            f.Clock.Set(Start.AddDays(1));
            var res = BookingEventCodec.Decode(original.Event).Result.ReservationId;
            var sold = BookingEventCodec.Decode((await f.Apply(AdvancedCases.Cmd(BookingAction.Confirm, reservation: res))).Event);
            var preserved = await f.Store.FindStableRequestAsync(command.RequestId, f.Index);
            SqlTest.Require(sold.ProtocolVersion == 2 && sold.Result.Code == ResultCodes.OkSold &&
                sold.Decision.ReservationAfter!.ExpiresAtUtc is null && sold.Decision.ReservationAfter.ExpiryRequestId is null &&
                preserved!.PayloadBytes.Span.SequenceEqual(original.Event.PayloadBytes.Span) &&
                preserved.EventHash.Span.SequenceEqual(original.Event.EventHash.Span) && (await f.Store.AuditLocalAsync()).MatchesHistory,
                "Mixed v1/v2 history reset, retimed or rewrote a legacy hold/event.");
            Console.WriteLine("PASS schema3/v2 writer preserves legacy NULL holds and exact v1 event/result/hash bytes");
        }

        await using (var f = await Fixture.Create(server))
        {
            var hold = BookingEventCodec.Decode((await f.Apply(AdvancedCases.Cmd())).Event).Result.ReservationId;
            f.Clock.Set(Start.AddSeconds(59));
            await using var blocker = new SqlConnection(f.Database.ConnectionString);
            await blocker.OpenAsync();
            await using var tx = (SqlTransaction)await blocker.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            using (var command = new SqlCommand("SELECT LastAppliedIndex FROM dbo.NodeState WITH(UPDLOCK,HOLDLOCK) WHERE RowId=1", blocker, tx))
                await command.ExecuteScalarAsync();
            int captured = f.Clock.Reads;
            var waiting = f.Apply(AdvancedCases.Cmd(BookingAction.Confirm, reservation: hold));
            await Task.Delay(250);
            SqlTest.Require(!waiting.IsCompleted && f.Clock.Reads == captured, "Decision clock was read before acquiring the state lock.");
            f.Clock.Set(Start.AddSeconds(60));
            await tx.CommitAsync();
            var result = BookingEventCodec.Decode((await waiting.WaitAsync(TimeSpan.FromSeconds(15))).Event);
            SqlTest.Require(result.Result.Code == ResultCodes.ReservationExpired && result.DecisionUtc == Start.AddSeconds(60),
                "Lock-delayed CONFIRM used enqueue time instead of the post-lock decision time.");
            Console.WriteLine("PASS real SQL lock wait crosses deadline: decision UTC is captured only after the locked state is read");
        }

        await RunReplicatedWorker(server);
    }

    private static async Task RunReplicatedWorker(string server)
    {
        await using var one = await TestDatabase.Create(server, 1, activate: false);
        await using var two = await TestDatabase.Create(server, 2, activate: false);
        await using var three = await TestDatabase.Create(server, 3, activate: false);
        var databases = new[] { one, two, three };
        var nodes = new Dictionary<int, HostPersistence>();
        var histories = new List<VerifiedRecoveryHistory>();
        var clock = new Clock(Start);
        for (int id = 1; id <= 3; id++)
        {
            var options = new SqlStoreOptions(databases[id - 1].ConnectionString, Dataset, id);
            var node = HostPersistence.Compose(options, await new SqlStorageHealth().ProbeAsync(options), clock);
            await node.Control.BeginMaintenanceAsync(0);
            histories.Add(await node.Store.GetVerifiedRecoveryHistoryAsync(0));
            nodes.Add(id, node);
        }
        var manifest = ClusterRecoveryPlanner.PlanBootstrap(Guid.NewGuid(), histories);
        var activation = await RecoveryManifestCoordinator.CommitAsync(manifest,
            nodes.ToDictionary(p => p.Key, p => (IRecoveryManifestStore)p.Value.Store));
        foreach (var node in nodes.Values) node.Control.ApplyVerifiedActivation(activation);
        var primary = nodes[3];
        var peers = new[] { new Peer(1, nodes[1].Receiver), new Peer(2, nodes[2].Receiver) };
        await using var coordinator = primary.CreateCoordinator(peers);
        var worker = new HoldExpiryWorker(primary.Control, coordinator, clock);
        var backupWorker = new HoldExpiryWorker(nodes[2].Control, coordinator, clock);
        var hold = AdvancedCases.Cmd();
        var held = await coordinator.SubmitAsync(new(hold), default);
        SqlTest.Require(held.Status == TransportStatus.Final, "Replicated HOLD did not reach FINAL.");
        clock.Set(Start.AddSeconds(59));
        SqlTest.Require(await worker.ScanOnceAsync() == 0 && await backupWorker.ScanOnceAsync() == 0,
            "Worker expired early or a backup submitted an expiry.");
        clock.Set(Start.AddSeconds(60));
        SqlTest.Require(await worker.ScanOnceAsync() == 1 && primary.Control.Snapshot.StableIndex == 2 &&
            (await coordinator.GetSeatsAsync()).Seats[0].Status == SeatStatus.Available &&
            (await coordinator.GetResultAsync(hold.RequestId, "A")).Result?.Code == ResultCodes.OkHeld,
            "Primary worker did not replicate expiry or overwrote the original hold result.");
        clock.Set(Start.AddSeconds(61));
        var freshCommand = AdvancedCases.Cmd();
        var fresh = await coordinator.SubmitAsync(new(freshCommand), default);
        var row = BookingEventCodec.Decode((await primary.Store.FindStableRequestAsync(freshCommand.RequestId, 3))!).Decision.ReservationAfter!;
        clock.Set(Start.AddSeconds(121));
        var both = await Task.WhenAll(
            coordinator.SubmitAsync(new(AdvancedCases.Cmd(BookingAction.Confirm, reservation: fresh.Result!.ReservationId)), default),
            coordinator.SubmitExpiryAsync(Expiry(row)));
        SqlTest.Require(both.All(r => r.Status == TransportStatus.Final) &&
            both.Count(r => r.Result?.Code == ResultCodes.OkExpired) == 1 &&
            both.Count(r => r.Result?.Code == ResultCodes.ReservationExpired) == 1 &&
            await Number(three, "SELECT COUNT(*) FROM dbo.Tickets") == 0,
            "Concurrent boundary CONFIRM/EXPIRE issued a ticket or lost a command.");

        clock.Set(Start.AddSeconds(130));
        var lastHold = AdvancedCases.Cmd(seat: 2);
        await coordinator.SubmitAsync(new(lastHold), default);
        var lastRow = BookingEventCodec.Decode((await primary.Store.FindStableRequestAsync(lastHold.RequestId,
            primary.Control.Snapshot.StableIndex))!).Decision.ReservationAfter!;
        foreach (var peer in peers) peer.DropNextExpiry = true;
        clock.Set(Start.AddSeconds(190));
        await worker.ScanOnceAsync();
        using var settle = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!primary.Control.CanServe) await Task.Delay(25, settle.Token);
        var retry = await coordinator.SubmitExpiryAsync(Expiry(lastRow), settle.Token);
        SqlTest.Require(retry.Status == TransportStatus.Final && retry.Result?.Code == ResultCodes.OkExpired &&
            await worker.ScanOnceAsync() == 0, "UNKNOWN expiry did not settle using its original persisted identity.");
        foreach (var db in databases)
            SqlTest.Require(await Number(db, $"SELECT COUNT(*) FROM dbo.OperationLog WHERE RequestId='{lastRow.ExpiryRequestId:D}'") == 1,
                "Lost expiry ACK created a duplicate event.");
        var reports = new List<FrozenPrefixReport>();
        foreach (var node in nodes.Values)
        {
            await node.Control.BeginMaintenanceAsync(node.Control.Snapshot.LastAppliedIndex);
            reports.Add(await node.Store.GetFrozenPrefixAsync(node.Control.Snapshot.LastAppliedIndex));
        }
        SqlTest.Require(reports.All(r => r.Index == reports[0].Index && r.HeadHash.Span.SequenceEqual(reports[0].HeadHash.Span) &&
            r.BusinessDigest.Span.SequenceEqual(reports[0].BusinessDigest.Span)), "Worker expiry left SQL replicas inconsistent.");
        Console.WriteLine("PASS actual primary worker, coordinator and three SQL replicas: expiry, boundary race and lost-ACK retry keep one event/identity and equal audited hashes");
    }

    private static InternalExpiryCommand Expiry(ReservationData row) => new(Dataset, row.ExpiryRequestId!.Value,
        row.OwnerId, row.TripId, row.SeatNo, row.ReservationId, row.ExpiresAtUtc!.Value);
    private static async Task<long> Number(TestDatabase db, string sql) => Convert.ToInt64(await SqlTest.Scalar(db.ConnectionString, sql));
    private static async Task NotApplicable(Func<Task<StoreApplyResult>> run, string code)
    {
        try { await run(); throw new Exception("Expected " + code); }
        catch (BookingCommandNotApplicableException error) when (error.Code == code) { }
    }

    private sealed class Clock(DateTime initial) : TimeProvider
    {
        private long ticks = initial.Ticks;
        private int reads;
        internal int Reads => Volatile.Read(ref reads);
        internal void Set(DateTime value) => Interlocked.Exchange(ref ticks, value.Ticks);
        public override DateTimeOffset GetUtcNow() { Interlocked.Increment(ref reads); return new(Interlocked.Read(ref ticks), TimeSpan.Zero); }
    }

    private sealed class Fixture(TestDatabase database, Clock clock) : IAsyncDisposable
    {
        internal TestDatabase Database { get; } = database;
        internal Clock Clock { get; } = clock;
        internal TestGate Gate { get; } = new();
        internal SqlBookingStore Store = null!;
        internal long Index;
        internal List<PersistedEvent> Entries { get; } = [];
        internal static async Task<Fixture> Create(string server, bool legacy = false)
        {
            var f = new Fixture(await TestDatabase.Create(server, 1), new Clock(Start));
            f.Store = new(new(f.Database.ConnectionString, Dataset, 1), f.Gate,
                legacy ? new HoldFixture() : new ExpiringBookingDecisionEngine(), timeProvider: f.Clock);
            return f;
        }
        internal async Task<StoreApplyResult> Apply(CommandIdentity command)
        {
            var result = await Store.DecideAndApplyAsync(command, new AcceptedAuthority(1, 1), Index + 1);
            if (!result.ExistingResult) { Index = result.Event.LogIndex; Gate.StableIndex = Index; Entries.Add(result.Event); }
            return result;
        }
        internal Task<long> Count(string table) => Number(Database, "SELECT COUNT(*) FROM dbo." + table);
        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class Peer(int id, ReplicaReceiver receiver) : IPeerChannel
    {
        private readonly AuthenticatedPeerIdentity identity = TestPeerIdentityFactory.Create(id, 3);
        internal bool DropNextExpiry;
        public int TargetNodeId => id;
        public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry, TimeSpan timeout, CancellationToken token)
        {
            var receipt = await receiver.AppendAsync(1, identity, entry.Epoch, entry, token);
            if (DropNextExpiry && BookingEventCodec.Decode(entry).CommandData.Action == BookingAction.Expire)
            { DropNextExpiry = false; return null; }
            return receipt;
        }
    }
}
