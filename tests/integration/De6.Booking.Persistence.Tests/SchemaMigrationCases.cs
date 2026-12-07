using System.Data;
using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Contracts;
using Microsoft.Data.SqlClient;

internal static class SchemaMigrationCases
{
    private static readonly Guid Dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");

    internal static async Task Run(string server)
    {
        var schema = await SqlSchemaDefinition.LoadAsync(default);
        await using (var db = await TestDatabase.Create(server, 1, activate: false, initialize: false))
        {
            await CreateLegacy(db.ConnectionString, schema, 1);
            var before = await Snapshot(db.ConnectionString, includeManifest: false);
            await new SqlDatabaseBootstrap(db.ConnectionString).InitializeAsync(Dataset, 1);
            SqlTest.Require(before == await Snapshot(db.ConnectionString, includeManifest: false), "Version-1 upgrade changed identity/authority/seed/business data.");
            await RequireCurrent(db.ConnectionString, schema);
            Console.WriteLine("PASS schema3 version1 upgrades transactionally through version2 without reseeding or authority grant");
        }

        await using (var db = await TestDatabase.Create(server, 1, activate: false, initialize: false))
        {
            await CreateLegacy(db.ConnectionString, schema, 2);
            var entry = await ImportLegacyHold(db.ConnectionString);
            var value = BookingEventCodec.Decode(entry);
            var reservation = value.Decision.ReservationAfter!;
            var seats = Enumerable.Range(1,10).Select(i => i == reservation.SeatNo ? value.Decision.SeatAfter! :
                new SeatView(1,i,SeatStatus.Available,null,null,0)).ToArray();
            var projection = new StorageProjection(seats, new[] { reservation }, Array.Empty<TicketData>(),
                new[] { new DurableResultView(value.RequestId,value.OwnerId,value.CommandHash,1,entry.ResultPayload) });
            var manifest = new RecoveryManifest(Guid.NewGuid(),Dataset,RecoveryRunKind.Rejoin,
                new(value.Epoch,value.WriterId),new(value.Epoch,value.WriterId),new[] {1,2},2,1,
                entry.EventHash,ProjectionDigest.Compute(Dataset,1,projection));
            await InsertLegacyManifest(db.ConnectionString,manifest,active:false);
            var before = await Snapshot(db.ConnectionString);
            await ExpectInvalid(() => new SqlStorageHealth().ProbeStartupAsync(new(db.ConnectionString,Dataset,1)),
                "Existing SQL schema version/checksum/tables do not match");
            SqlTest.Require(before == await Snapshot(db.ConnectionString), "Read-only startup changed a legacy database.");

            var bootstrap = new SqlDatabaseBootstrap(db.ConnectionString);
            await bootstrap.InitializeAsync(Dataset,1);
            await RequireCurrent(db.ConnectionString,schema);
            SqlTest.Require(before == await Snapshot(db.ConnectionString), "Migration rewrote legacy history/results/reservations/tickets/authority/manifest.");
            SqlTest.Require(Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,
                "SELECT COUNT(*) FROM dbo.Reservations WHERE Status='HELD' AND ExpiresAtUtc IS NULL AND ExpiryRequestId IS NULL")) == 1,
                "Migration assigned a new deadline/identity to a legacy hold.");
            var gate = new TestGate { Maintenance = true };
            var store = new SqlBookingStore(new(db.ConnectionString,Dataset,1),gate);
            var audit = await store.AuditLocalAsync();
            SqlTest.Require(audit.MatchesHistory && audit.BusinessDigest.Span.SequenceEqual(manifest.BusinessDigest.Span),
                "Legacy projection digest/history changed after schema upgrade.");
            var stored = await store.ReadStoredRecoveryManifestAsync(manifest.RunId);
            SqlTest.Require(stored is not null && stored.HasSameContents(manifest) &&
                stored.ComputeHash().AsSpan().SequenceEqual(manifest.ComputeHash()), "Historical manifest content/hash was lost.");
            await ExpectInvalid(() => store.PersistRecoveryManifestAsync(manifest), "Historical schema manifests");
            await bootstrap.InitializeAsync(Dataset,1);
            SqlTest.Require(before == await Snapshot(db.ConnectionString), "Idempotent schema3 init changed immutable data.");
            Console.WriteLine("PASS schema3 retains legacy v1 event/result bytes, NULL hold expiry, authority and completed schema2 manifest/hash/digest");
        }

        await using (var db = await TestDatabase.Create(server,1,activate:false,initialize:false))
        {
            await CreateLegacy(db.ConnectionString,schema,2);
            var seats = Enumerable.Range(1,10).Select(i => new SeatView(1,i,SeatStatus.Available,null,null,0)).ToArray();
            var digest = ProjectionDigest.Compute(Dataset,0,new(seats,Array.Empty<ReservationData>(),Array.Empty<TicketData>(),Array.Empty<DurableResultView>()));
            var manifest = new RecoveryManifest(Guid.NewGuid(),Dataset,RecoveryRunKind.Bootstrap,null,new(1,3),
                new[] {1,2,3},2,0,ClusterRecoveryPlanner.SeedHash(Dataset),digest);
            await InsertLegacyManifest(db.ConnectionString,manifest,active:true);
            var before = await Snapshot(db.ConnectionString);
            await ExpectInvalid(() => new SqlDatabaseBootstrap(db.ConnectionString).InitializeAsync(Dataset,1), "Complete the existing recovery run");
            SqlTest.Require(before == await Snapshot(db.ConnectionString) &&
                Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,"SELECT SchemaVersion FROM dbo.NodeState")) == 2 &&
                await SqlTest.Scalar(db.ConnectionString,"SELECT COL_LENGTH(N'dbo.Reservations',N'ExpiresAtUtc')") is DBNull,
                "Refused migration partially modified an unfinished schema2 run.");
            Console.WriteLine("PASS schema3 refuses unfinished old recovery run without partial DDL or authority changes");
        }

        foreach (bool wrongDataset in new[] {true,false})
        {
            await using var db = await TestDatabase.Create(server,1,activate:false,initialize:false);
            await CreateLegacy(db.ConnectionString,schema,2);
            var before = await Snapshot(db.ConnectionString);
            await ExpectInvalid(() => new SqlDatabaseBootstrap(db.ConnectionString)
                .InitializeAsync(wrongDataset ? Guid.NewGuid() : Dataset,wrongDataset ? 1 : 2), "DatasetId/NodeId/schema mismatch");
            SqlTest.Require(before == await Snapshot(db.ConnectionString) &&
                Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,"SELECT SchemaVersion FROM dbo.NodeState")) == 2,
                "Mismatched identity changed a legacy database.");
        }
        Console.WriteLine("PASS schema3 refuses another DatasetId/NodeId before applying migration");

        await using (var db = await TestDatabase.Create(server,1,activate:false))
        {
            await SqlTest.Execute(db.ConnectionString,"ALTER TABLE dbo.Reservations DROP CONSTRAINT CK_Reservations_Expiry");
            await ExpectInvalid(() => new SqlDatabaseBootstrap(db.ConnectionString).InitializeAsync(Dataset,1), "Expiry schema columns/index/constraints");
            await ExpectInvalid(() => new SqlStorageHealth().ProbeStartupAsync(new(db.ConnectionString,Dataset,1)), "Expiry schema columns/index/constraints");
            SqlTest.Require(Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,
                "SELECT COUNT(*) FROM sys.check_constraints WHERE name=N'CK_Reservations_Expiry'")) == 0,
                "Probe/init silently repaired altered expiry constraints.");
            Console.WriteLine("PASS schema3 detects altered expiry schema and never silently repairs it");
        }
    }

    private static async Task CreateLegacy(string connectionString,SqlSchemaDefinition schema,int version)
    {
        await Execute(connectionString,schema.MigrationOne);
        await Execute(connectionString,schema.Seed,("@node",1),("@dataset",Dataset),("@hash",ClusterRecoveryPlanner.SeedHash(Dataset)));
        if (version == 2) await Execute(connectionString,schema.MigrationTwo);
        await Execute(connectionString,"EXEC sys.sp_addextendedproperty @name=N'De6.SchemaVersion',@value=@version; EXEC sys.sp_addextendedproperty @name=N'De6.SchemaChecksum',@value=@hash;",
            ("@version",version),("@hash",version == 1 ? schema.VersionOneChecksum : schema.VersionTwoChecksum));
    }

    private static async Task<PersistedEvent> ImportLegacyHold(string connectionString)
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName,"DoAnHTPT_Nhom9_2026.sln"))) repo = repo.Parent;
        var value = BookingEventCodec.Read(await File.ReadAllBytesAsync(Path.Combine(repo!.FullName,"tests/unit/De6.Persistence.Contracts.Tests/event-v1.json")));
        var entry = BookingEventCodec.Encode(value);
        var r = value.Decision.ReservationAfter!;
        // Test setup imports a known old canonical event into a newly owned schema-2 fixture.
        // No business test writes around the coordinator and no production database is used.
        await Execute(connectionString,"""
            INSERT dbo.Reservations(ReservationId,TripId,SeatNo,OwnerId,Status,CreatedUtc,UpdatedIndex)
                VALUES(@res,1,@seat,@owner,'HELD',@created,1);
            UPDATE dbo.Seats SET Status='HELD',CurrentReservationId=@res,CurrentOwnerId=@owner,VersionIndex=1 WHERE SeatNo=@seat;
            INSERT dbo.OperationLog(LogIndex,EventId,Epoch,WriterId,RequestId,PreviousHash,EventHash,PayloadBytes)
                VALUES(1,@event,@epoch,@writer,@request,@previous,@head,@payload);
            INSERT dbo.RequestResults(RequestId,OwnerId,CommandHash,LogIndex,ResultPayloadBytes)
                VALUES(@request,@owner,@commandHash,1,@result);
            UPDATE dbo.NodeState SET AcceptedEpoch=@epoch,AcceptedLeader=@writer,LastAppliedIndex=1,HeadHash=@head WHERE RowId=1;
            """,("@res",r.ReservationId),("@seat",r.SeatNo),("@owner",r.OwnerId),("@created",r.CreatedUtc),
            ("@event",entry.EventId),("@epoch",entry.Epoch),("@writer",entry.WriterId),("@request",value.RequestId),
            ("@previous",Convert.FromHexString(value.PreviousHash)),("@head",entry.EventHash.ToArray()),
            ("@payload",entry.PayloadBytes.ToArray()),("@commandHash",Convert.FromHexString(value.CommandHash)),("@result",entry.ResultPayload.ToArray()));
        return entry;
    }

    private static async Task InsertLegacyManifest(string cs,RecoveryManifest m,bool active)
    {
        var p = m.ParticipantNodeIds.Order().ToArray();
        await Execute(cs,"""
            INSERT dbo.RecoveryManifest(RunId,DatasetId,Kind,PreviousEpoch,PreviousLeaderId,NewEpoch,NewLeaderId,
                ParticipantCount,Participant1,Participant2,Participant3,SchemaVersion,TargetIndex,HeadHash,BusinessDigest,
                FenceEvidenceReference,FenceOperatorId,ManifestHash,Status,IsActive,CreatedUtc,CompletedUtc)
            VALUES(@run,@dataset,@kind,@oldEpoch,@oldLeader,@epoch,@leader,@count,@p1,@p2,@p3,2,@index,@head,@digest,
                NULL,NULL,@hash,@status,@active,@now,@completed);
            UPDATE dbo.NodeState SET AcceptedEpoch=@epoch,AcceptedLeader=@leader WHERE RowId=1;
            """,("@run",m.RunId),("@dataset",m.DatasetId),("@kind",m.Kind == RecoveryRunKind.Bootstrap ? "BOOTSTRAP" : "REJOIN"),
            ("@oldEpoch",m.PreviousAuthority?.Epoch),("@oldLeader",m.PreviousAuthority?.LeaderId),
            ("@epoch",m.NewAuthority.Epoch),("@leader",m.NewAuthority.LeaderId),("@count",p.Length),
            ("@p1",p[0]),("@p2",p[1]),("@p3",p.Length == 3 ? p[2] : null),("@index",m.TargetIndex),
            ("@head",m.HeadHash.ToArray()),("@digest",m.BusinessDigest.ToArray()),("@hash",m.ComputeHash()),
            ("@status",active ? "STAGED" : "COMPLETED"),("@active",active),("@now",DateTime.UtcNow),
            ("@completed",active ? null : DateTime.UtcNow));
    }

    private static async Task RequireCurrent(string cs,SqlSchemaDefinition schema)
    {
        SqlTest.Require(Convert.ToInt32(await SqlTest.Scalar(cs,"SELECT SchemaVersion FROM dbo.NodeState")) == StorageSchema.CurrentVersion &&
            Convert.ToString(await SqlTest.Scalar(cs,"SELECT CONVERT(nvarchar(64),value) FROM sys.extended_properties WHERE name=N'De6.SchemaChecksum' AND class=0")) == schema.CurrentChecksum,
            "Current schema markers do not match embedded migration3.");
    }
    private static async Task<string> Snapshot(string cs,bool includeManifest=true)
    {
        var rows = new List<string>();
        foreach (var (table,columns,key) in new[] {
            ("NodeState","RowId,NodeId,DatasetId,AcceptedEpoch,AcceptedLeader,LastAppliedIndex,HeadHash","RowId"),
            ("Trips","*","TripId"),("Seats","*","TripId,SeatNo"),
            ("Reservations","ReservationId,TripId,SeatNo,OwnerId,Status,CreatedUtc,UpdatedIndex","ReservationId"),
            ("Tickets","*","TicketId"),("OperationLog","*","LogIndex"),("RequestResults","*","LogIndex") })
            rows.Add(Convert.ToString(await SqlTest.Scalar(cs,$"SELECT (SELECT {columns} FROM dbo.{table} ORDER BY {key} FOR JSON PATH,INCLUDE_NULL_VALUES)"))!);
        if (includeManifest) rows.Add(Convert.ToString(await SqlTest.Scalar(cs,"SELECT (SELECT * FROM dbo.RecoveryManifest ORDER BY RunId FOR JSON PATH,INCLUDE_NULL_VALUES)"))!);
        return string.Join('\n',rows);
    }
    private static async Task ExpectInvalid(Func<Task> call,string reason)
    {
        try { await call(); }
        catch (InvalidDataException e) when (e.Message.Contains(reason,StringComparison.Ordinal)) { return; }
        throw new Exception("Expected fail-closed refusal: " + reason);
    }
    private static async Task Execute(string cs,string sql,params (string Name,object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(cs); await connection.OpenAsync();
        using var command = new SqlCommand(sql,connection);
        foreach (var (name,value) in parameters)
            command.Parameters.Add(value is DateTime dt ? new SqlParameter(name,SqlDbType.DateTime2) {Scale=7,Value=dt} : new SqlParameter(name,value ?? DBNull.Value));
        await command.ExecuteNonQueryAsync();
    }
}
