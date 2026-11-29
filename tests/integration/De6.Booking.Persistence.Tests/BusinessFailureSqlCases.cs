using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Cluster.Replication;
using De6.Contracts;
using De6.Server.Host;

internal static class BusinessFailureSqlCases
{
    internal static async Task Run(string server)
    {
        var dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
        await using var db1 = await TestDatabase.Create(server,1,activate:false);
        await using var db2 = await TestDatabase.Create(server,2,activate:false);
        await using var db3 = await TestDatabase.Create(server,3,activate:false);
        var databases = new[] { db1,db2,db3 };
        var hosts = new Dictionary<int,HostPersistence>();
        var histories = new List<VerifiedRecoveryHistory>();
        for (int id=1;id<=3;id++)
        {
            var options = new SqlStoreOptions(databases[id-1].ConnectionString,dataset,id);
            var host = HostPersistence.Compose(options,await new SqlStorageHealth().ProbeAsync(options));
            await host.Control.BeginMaintenanceAsync(0);
            histories.Add(await host.Store.GetVerifiedRecoveryHistoryAsync(0));
            hosts.Add(id,host);
        }
        var manifest = ClusterRecoveryPlanner.PlanBootstrap(Guid.NewGuid(),histories);
        var activation = await RecoveryManifestCoordinator.CommitAsync(manifest,
            hosts.ToDictionary(pair=>pair.Key,pair=>(IRecoveryManifestStore)pair.Value.Store));
        foreach (var host in hosts.Values) host.Control.ApplyVerifiedActivation(activation);
        var primary=hosts[3]; var backup=hosts[2];
        await using var coordinator = primary.CreateCoordinator([new DurablePeer(backup.Receiver)]);
        long index=0;
        var held = await Send(new(BookingAction.Hold,1,1,null),"A",ResultCodes.OkHeld,idsExpected:true);
        Guid reservation=held.Result!.ReservationId!.Value;
        foreach(var action in new[] { BookingAction.Confirm,BookingAction.Cancel })
        {
            await Send(new(action,1,1,Guid.NewGuid()),"A",ResultCodes.ReservationNotFound);
            await Send(new(action,1,2,reservation),"A",ResultCodes.ReservationSeatMismatch);
            await Send(new(action,1,1,reservation),"B",ResultCodes.NotOwner);
        }
        await Send(new(BookingAction.Cancel,1,1,reservation),"A",ResultCodes.OkCancelled,idsExpected:true);
        await Send(new(BookingAction.Confirm,1,1,reservation),"A",ResultCodes.ReservationCancelled);
        var alreadyCancelled = await Send(new(BookingAction.Cancel,1,1,reservation),"A",ResultCodes.AlreadyCancelled,idsExpected:true);
        SqlTest.Require(alreadyCancelled.Result!.ReservationId==reservation,"ALREADY_CANCELLED changed reservation.");
        var second = await Send(new(BookingAction.Hold,1,1,null),"A",ResultCodes.OkHeld,idsExpected:true);
        reservation=second.Result!.ReservationId!.Value;
        var sold = await Send(new(BookingAction.Confirm,1,1,reservation),"A",ResultCodes.OkSold,idsExpected:true);
        await Send(new(BookingAction.Cancel,1,1,reservation),"A",ResultCodes.TicketNotCancellable);
        var alreadyConfirmed = await Send(new(BookingAction.Confirm,1,1,reservation),"A",ResultCodes.AlreadyConfirmed,idsExpected:true);
        SqlTest.Require(alreadyConfirmed.Result!.TicketId==sold.Result!.TicketId,"ALREADY_CONFIRMED changed ticket.");
        await Send(new(BookingAction.Hold,1,1,null),"A",ResultCodes.AlreadySold);

        await using (var conflicting=primary.CreateCoordinator([new DurablePeer(backup.Receiver),new ConflictingPeer()]))
        {
            var payload=new CommandData(BookingAction.Hold,1,3,null);
            var reply=await conflicting.SubmitAsync(new(new(dataset,Guid.NewGuid(),"A",BookingCanonical.CommandHash(dataset,"A",payload),payload)),default);
            SqlTest.Require(reply.Status==TransportStatus.Unknown && !primary.Control.CanServe &&
                primary.Control.Snapshot.StableIndex==index && primary.Control.Snapshot.LastAppliedIndex==index+1 &&
                backup.Control.Snapshot.LastAppliedIndex==index+1,"Peer conflict plus real durable SQL ACK published FINAL or lost the local evidence.");
            SqlTest.Require((await conflicting.GetResultAsync(Guid.NewGuid(),"A")).Status==TransportStatus.ClusterNotReady,
                "Conflict must close authoritative reads.");
        }
        index++;
        Console.WriteLine("PASS peer conflict plus real SQL backup ACK leaves local event intact, blocks FINAL and authoritative reads");
        await primary.Control.BeginMaintenanceAsync(index);
        await backup.Control.BeginMaintenanceAsync(index);
        var first=await primary.Store.GetFrozenPrefixAsync(index);
        var other=await backup.Store.GetFrozenPrefixAsync(index);
        SqlTest.Require(first.HeadHash.Span.SequenceEqual(other.HeadHash.Span) &&
            first.BusinessDigest.Span.SequenceEqual(other.BusinessDigest.Span),"Real Domain failure results diverged across SQL participants.");
        Console.WriteLine("PASS actual Host decision business failures replicate canonical NO_CHANGE and preserve SQL oracle/hash/digest");

        async Task<CommandReply> Send(CommandData payload,string owner,string code,bool idsExpected=false)
        {
            var command = new AuthenticatedCommand(new(dataset,Guid.NewGuid(),owner,BookingCanonical.CommandHash(dataset,owner,payload),payload));
            var reply=await coordinator.SubmitAsync(command,default);
            index++;
            SqlTest.Require(reply.Status==TransportStatus.Final && reply.Result?.Code==code && primary.Control.CanServe &&
                primary.Control.Snapshot.StableIndex==index && backup.Control.Snapshot.LastAppliedIndex==index,
                $"Actual Host decision {payload.Action}/{code} did not reach durable FINAL with an open gate: {reply.Status}.");
            if (!idsExpected) SqlTest.Require(reply.Result!.ReservationId is null && reply.Result.TicketId is null,
                "Business failure leaked/noncanonically included result IDs.");
            var expected=BookingCanonical.ResultBytes(reply.Result!);
            foreach (var db in new[] {db2,db3})
            {
                var bytes=(byte[])(await SqlTest.Scalar(db.ConnectionString,$"SELECT ResultPayloadBytes FROM dbo.RequestResults WHERE RequestId='{command.Identity.RequestId:D}'"))!;
                SqlTest.Require(bytes.SequenceEqual(expected),"Business result bytes changed in SQL.");
            }
            var retry=await coordinator.SubmitAsync(command,default);
            var resolved=await coordinator.GetResultAsync(command.Identity.RequestId,owner);
            SqlTest.Require(retry.Result==reply.Result && retry.Status==TransportStatus.Final && resolved.Result==reply.Result &&
                Convert.ToInt64(await SqlTest.Scalar(db3.ConnectionString,"SELECT COUNT_BIG(*) FROM dbo.OperationLog"))==index,
                "Retry of business failure changed result or appended another event.");
            Console.WriteLine($"PASS actual Host + SQL + backup {payload.Action} {code}, retry and GET_RESULT at K={index}");
            return reply;
        }
    }
    private sealed class DurablePeer(ReplicaReceiver receiver):IPeerChannel
    {
        public int TargetNodeId=>2;
        public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry,TimeSpan timeout,CancellationToken token)
            => await receiver.AppendAsync(1,TestPeerIdentityFactory.Create(2,3),entry.Epoch,entry,token);
    }
    private sealed class ConflictingPeer:IPeerChannel
    {
        public int TargetNodeId=>1;
        public Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry,TimeSpan timeout,CancellationToken token)=>Task.FromResult<AppliedReceipt?>(null);
        public Task<PeerAppendResponse> SendAppendApplyDetailedAsync(PersistedEvent entry,TimeSpan timeout,CancellationToken token)
            =>Task.FromResult(new PeerAppendResponse(1,"CONFLICT",null,Error:"PrefixConflict"));
    }
}
