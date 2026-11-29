using De6.Booking.Persistence;
using De6.Contracts;
using De6.Server.Host;
using System.Security.Cryptography;
using System.Text.Json;

internal static class MaintenanceCases
{
    private static readonly Guid Dataset=Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
    internal static async Task Run(string server)
    {
        await using var db=await TestDatabase.Create(server,1);
        var gate=new TestGate();var store=new SqlBookingStore(new(db.ConnectionString,Dataset,1),gate,new HoldFixture());
        var first=await store.DecideAndApplyAsync(AdvancedCases.Cmd(),new(1,1),1);
        gate.StableIndex=1;
        var reservation=BookingEventCodec.Decode(first.Event).Result.ReservationId;
        var second=await store.DecideAndApplyAsync(AdvancedCases.Cmd(BookingAction.Confirm,reservation:reservation),new(1,1),2);
        var audit=await store.AuditLocalAsync();
        SqlTest.Require(audit.LocalAppliedIndex==2 && audit.MatchesHistory && audit.Violations.Count==0,"Valid data failed oracle");
        Console.WriteLine("PASS H5 local oracle validates log and SQL projection");
        try {await store.RebuildProjectionAsync(2);throw new Exception("Rebuild accepted without maintenance");}
        catch(StoreRejectedException e) when(e.Code==StoreRejection.NotReady) { }
        gate.Maintenance=true;
        var frozen=await store.GetFrozenPrefixAsync(2);
        await using var backupDb=await TestDatabase.Create(server,2);
        var backupGate=new TestGate();
        var backup=new SqlBookingStore(new(backupDb.ConnectionString,Dataset,2),backupGate);
        await backup.AppendAndApplyAsync(first.Event,new(1,new(1,1)));
        await backup.AppendAndApplyAsync(second.Event,new(1,new(1,1)));
        backupGate.Maintenance=true;
        var other=await backup.GetFrozenPrefixAsync(2);
        SqlTest.Require(frozen.BusinessDigest.Span.SequenceEqual(other.BusinessDigest.Span) && frozen.HeadHash.Span.SequenceEqual(other.HeadHash.Span),"Replica digest mismatch");
        Console.WriteLine("PASS H5 frozen digest is identical across different NodeIds");
        var primaryHistory=await store.GetVerifiedRecoveryHistoryAsync(2);
        var backupHistory=await backup.GetVerifiedRecoveryHistoryAsync(2);
        primaryHistory.Validate();backupHistory.Validate();
        var allCheckpointsMatch=primaryHistory.Checkpoints.Count==3 && backupHistory.Checkpoints.Count==3;
        for(var index=0;allCheckpointsMatch && index<primaryHistory.Checkpoints.Count;index++)
            allCheckpointsMatch=primaryHistory.Checkpoints[index].HeadHash.Span.SequenceEqual(backupHistory.Checkpoints[index].HeadHash.Span) &&
                primaryHistory.Checkpoints[index].BusinessDigest.Span.SequenceEqual(backupHistory.Checkpoints[index].BusinessDigest.Span);
        SqlTest.Require(allCheckpointsMatch,"Verified recovery history did not expose matching audited checkpoints");
        Console.WriteLine("PASS A4 frozen SQL history provides verified hash/digest at every prefix");
        var exported = await store.ExportRecoveryBatchAsync(2, 0, 1);
        SqlTest.Require(exported.Count == 1 && exported[0].PayloadBytes.Span.SequenceEqual(first.Event.PayloadBytes.Span),
            "Recovery export altered bytes or ignored the batch limit.");
        Console.WriteLine("PASS recovery export keeps exact event bytes and bounds batch count");
        await using (var repairDb = await TestDatabase.Create(server, 3))
        {
            var replica = new SqlBookingStore(new(repairDb.ConnectionString, Dataset, 3), new TestGate());
            await replica.AppendAndApplyAsync(first.Event, new(1, new(1, 1)));
            var sqlOptions = new SqlStoreOptions(repairDb.ConnectionString, Dataset, 3);
            var host = HostPersistence.Compose(sqlOptions, await new SqlStorageHealth().ProbeAsync(sqlOptions));
            await host.Control.BeginMaintenanceAsync(1);
            var beforeRepair = await host.Store.GetVerifiedRecoveryHistoryAsync(1);
            var repair = new ArchiveRepairPlan(Guid.NewGuid(), Dataset, 3, 1, beforeRepair.HeadHash,
                beforeRepair.BusinessDigest, "test-operator", "Explicit divergent branch fixture repair");
            string archive = Path.Combine(Path.GetTempPath(), "de6-repair-" + repair.RunId.ToString("N") + ".json");
            try
            {
                await File.WriteAllTextAsync(archive, "existing-archive-must-not-be-overwritten");
                try { await host.Store.ArchiveAndResetForRepairAsync(repair, archive); throw new Exception("Repair overwrote a mismatched existing archive."); }
                catch (StoreRejectedException e) when (e.Code == StoreRejection.InvariantViolation) { }
                SqlTest.Require(Convert.ToInt64(await SqlTest.Scalar(repairDb.ConnectionString, "SELECT LastAppliedIndex FROM dbo.NodeState")) == 1 &&
                    await File.ReadAllTextAsync(archive) == "existing-archive-must-not-be-overwritten" && !host.Control.CanServe,
                    "Archive readback failure modified the original history.");
                File.Delete(archive); // This exact file was created by this test above.
                host = HostPersistence.Compose(sqlOptions, await new SqlStorageHealth().ProbeAsync(sqlOptions));
                await host.Control.BeginMaintenanceAsync(1);
                var receipt = await host.Store.ArchiveAndResetForRepairAsync(repair, archive);
                byte[] archiveBytes = await File.ReadAllBytesAsync(archive);
                using var document = JsonDocument.Parse(archiveBytes);
                SqlTest.Require(receipt.ArchiveSha256 == Convert.ToHexStringLower(SHA256.HashData(archiveBytes)) &&
                    document.RootElement.GetProperty("tables").GetProperty("OperationLog").GetArrayLength() == 1,
                    "Archive hash/readback did not preserve the old log.");
                SqlTest.Require(host.Control.Snapshot.LastAppliedIndex == 0 && !host.Control.CanServe &&
                    host.Control.Snapshot.AcceptedAuthority == new AcceptedAuthority(1, 1) &&
                    (await host.Store.GetVerifiedRecoveryHistoryAsync(0)).NodeId == 3,
                    "Archive repair changed node identity/authority or opened serving.");
                Console.WriteLine("PASS explicit archive repair durably preserves old tables and resets only the closed local history");
            }
            finally { if (File.Exists(archive)) File.Delete(archive); }
        }
        await SqlTest.Execute(db.ConnectionString,"UPDATE dbo.RequestResults SET ResultPayloadBytes=0x7B7D");
        SqlTest.Require(!(await store.AuditLocalAsync()).MatchesHistory,"Digest missed altered result bytes");
        await SqlTest.Execute(db.ConnectionString,"DELETE dbo.Tickets");
        var damaged=await store.AuditLocalAsync();
        SqlTest.Require(!damaged.MatchesHistory && damaged.Violations.Count>0,"Oracle missed corrupt projection/results");
        var failing=new SqlBookingStore(new(db.ConnectionString,Dataset,1),gate,observer:new BeforeRebuildFailure());
        try{await failing.RebuildProjectionAsync(2);throw new Exception("Rebuild fault was not injected");}
        catch(StorageUncertainException) { }
        SqlTest.Require(Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,"SELECT COUNT(*) FROM dbo.Tickets"))==0,"Failed rebuild did not roll back");
        var rebuilt=await store.RebuildProjectionAsync(2);
        SqlTest.Require(rebuilt.BusinessDigest.Span.SequenceEqual(frozen.BusinessDigest.Span),"Rebuild changed historical data");
        SqlTest.Require(Convert.ToInt64(await SqlTest.Scalar(db.ConnectionString,"SELECT AcceptedEpoch FROM dbo.NodeState"))==1 &&
            Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,"SELECT NodeId FROM dbo.NodeState"))==1,"Rebuild changed local identity/authority");
        var bytes=(byte[])(await SqlTest.Scalar(db.ConnectionString,"SELECT PayloadBytes FROM dbo.OperationLog WHERE LogIndex=2"))!;
        SqlTest.Require(bytes.AsSpan().SequenceEqual(second.Event.PayloadBytes.Span),"Rebuild modified log bytes");
        Console.WriteLine("PASS H5 oracle detects corruption and rebuild repairs only derived data");
        try {await store.GetFrozenPrefixAsync(1);throw new Exception("Historical K treated as current snapshot");}
        catch(StoreRejectedException e) when(e.Code==StoreRejection.IndexMismatch) { }
        await SqlTest.Execute(db.ConnectionString,"UPDATE dbo.OperationLog SET EventHash=0x0000000000000000000000000000000000000000000000000000000000000000 WHERE LogIndex=1");
        try {await store.RebuildProjectionAsync(2);throw new Exception("Rebuild accepted corrupt immutable log");}
        catch(StoreRejectedException e) when(e.Code==StoreRejection.PrefixConflict) { }
        SqlTest.Require(Convert.ToInt32(await SqlTest.Scalar(db.ConnectionString,"SELECT COUNT(*) FROM dbo.Tickets"))==1,"Failed rebuild destroyed projection");
        Console.WriteLine("PASS H5 refuses wrong K/corrupt log before touching data");
    }
    private sealed class BeforeRebuildFailure : IApplyObserver
    {
        public Task BeforeCommitAsync(PersistedEvent entry)=>throw new IOException("Injected rebuild before commit");
        public Task AfterCommitAsync(PersistedEvent entry)=>Task.CompletedTask;
    }
}
