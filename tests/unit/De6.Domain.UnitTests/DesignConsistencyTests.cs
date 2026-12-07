using De6.Booking.Domain;
using De6.Cluster.Replication;
using De6.Contracts;
using De6.Client.Sdk;
using De6.Cluster.Control;
using De6.Server.Host;
using System.Text.Json;
using System.Text;

namespace De6.Domain.UnitTests;

internal static partial class Program
{
    private static async Task RunDesignConsistencyTests()
    {
        await RunShutdownAndBackupReviewTests();
        await RunArchitectureReviewTests();
        await RunBookingHistoryTests();
        RunTest("V12 follower lag requires fresh progress from both backups at the same authority", () =>
        {
            var clock=new ReviewLagClock(); var tracker=new FollowerProgressTracker([1,2],clock);
            var authority=new AcceptedAuthority(1,3);
            AssertNull(tracker.GetMaximumLag(authority,10));
            tracker.Observe(1,authority,10);
            AssertNull(tracker.GetMaximumLag(authority,10));
            tracker.Observe(2,authority,7);
            AssertEqual<long?>(3,tracker.GetMaximumLag(authority,10));
            tracker.Observe(2,authority,6); // An older reply cannot move the sampled cursor backwards.
            AssertEqual<long?>(3,tracker.GetMaximumLag(authority,10));
            clock.Advance(TimeSpan.FromSeconds(5));
            AssertNull(tracker.GetMaximumLag(authority,10));
            var next=new AcceptedAuthority(2,3);
            AssertNull(tracker.GetMaximumLag(next,10));
            tracker.Observe(1,next,10); tracker.Observe(2,next,10);
            tracker.Forget(1,authority); // Failure from the previous epoch cannot clear a new sample.
            AssertEqual<long?>(0,tracker.GetMaximumLag(next,10));
            tracker.Forget(2,next);
            AssertNull(tracker.GetMaximumLag(next,10));
            tracker.Observe(2,next,11);
            AssertNull(tracker.GetMaximumLag(next,10));
        });
        foreach(long? lag in new long?[] {null,3,0})
        await RunTestAsync($"V12 Host status and SDK preserve follower lag {lag?.ToString() ?? "unknown"}",async () =>
        {
            var dataset=Fixtures.SampleDatasetId;
            var dispatcher=new ClientRequestDispatcher(dataset,3,new ClusterControl(3,dataset),new ReservationRecorder(),
                new ClientSessionManager([]),followerLag:()=>lag);
            var request=new ClientEnvelope(1,dataset,Guid.NewGuid(),Guid.NewGuid(),1,
                JsonSerializer.SerializeToElement(new {type=WireMessageTypes.GetClusterStatus}));
            using var payload=JsonDocument.Parse(await dispatcher.DispatchAsync(request,null,_=>{},default));
            var response=request with {SenderId=3,Payload=payload.RootElement.Clone()};
            var status=new ClientNodeWireProtocol().ParseGetClusterStatusResponse(WireCodec.SerializeEnvelope(response),dataset,3,request.CorrelationId);
            AssertEqual(lag,status.FollowerLag);
        });
        foreach (var action in new[] { BookingAction.Confirm, BookingAction.Cancel })
        RunTest($"V12 {action} business failures have canonical null result IDs", () =>
        {
            using var vectors=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"fixtures","business-errors.result.json")));
            var expected=vectors.RootElement.EnumerateArray().ToDictionary(row=>row.GetProperty("code").GetString()!,row=>row.GetRawText());
            var id = Guid.NewGuid();
            var held = new ReservationRecord(id, 1, 1, "A", ReservationStatus.Held, DateTime.UtcNow, 1);
            var seat = new SeatView(1, 1, SeatStatus.Available, null, null, 0);
            var cases = new (CommandData Command, ReservationRecord? Reservation, string Code)[] {
                (new(action,1,1,id),null,ResultCodes.ReservationNotFound),
                (new(action,1,2,id),held,ResultCodes.ReservationSeatMismatch),
                (new(action,1,1,id),held with { OwnerId="B" },ResultCodes.NotOwner)
            };
            foreach (var item in cases)
            {
                var decision = BookingDecisionEngine.Decide(item.Command, "A", seat with { SeatNo=item.Command.SeatNo },
                    item.Reservation, null, 3, 1, 1, DateTime.UtcNow);
                AssertEqual(item.Code, decision.Result.Code);
                AssertNull(decision.Result.ReservationId);
                AssertNull(decision.Result.TicketId);
                AssertEqual(expected[item.Code],Encoding.UTF8.GetString(BookingCanonical.ResultBytes(decision.Result)));
            }
            var special = action == BookingAction.Confirm ? held with { Status=ReservationStatus.Cancelled }
                : held with { Status=ReservationStatus.Confirmed };
            var result = BookingDecisionEngine.Decide(new(action,1,1,id), "A", seat, special, null, 3,1,1,DateTime.UtcNow);
            AssertEqual(action == BookingAction.Confirm ? ResultCodes.ReservationCancelled : ResultCodes.TicketNotCancellable, result.Result.Code);
            AssertNull(result.Result.ReservationId);
            AssertEqual(expected[result.Result.Code],Encoding.UTF8.GetString(BookingCanonical.ResultBytes(result.Result)));
        });

        foreach (string error in new[] { "PrefixConflict", "INVARIANT_VIOLATION" })
        foreach (int delay in new[] { 0, 30 })
        await RunTestAsync($"V12 {error} plus valid ACK never publishes FINAL (delay {delay})", async () =>
        {
            var gate = new ReviewReplicationGate();
            var store = new FakeBookingStore();
            var sender = new SynchronousReplicaSender([new ReviewResponsePeer(2,error,delay), new FakePeerChannel(3)],1);
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId,gate,store,sender);
            var reply = await coordinator.SubmitAsync(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId,Guid.NewGuid(),"A",1),default);
            AssertEqual(TransportStatus.Unknown, reply.Status);
            AssertTrue(!gate.CanServe);
            AssertEqual(0L,store.StableIndex);
            AssertEqual(1,store.AppliedEvents.Count);
            AssertEqual(TransportStatus.ClusterNotReady,(await coordinator.GetResultAsync(Guid.NewGuid(),"A")).Status);
        });
        foreach (string status in new[] { "GAP", "UNAVAILABLE" })
        await RunTestAsync($"V12 {status} plus valid ACK still permits FINAL", async () =>
        {
            var gate = new ReviewReplicationGate(); var store = new FakeBookingStore();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId,gate,store,
                new SynchronousReplicaSender([new ReviewResponsePeer(2,status,0),new FakePeerChannel(3)],1));
            var reply = await coordinator.SubmitAsync(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId,Guid.NewGuid(),"A",1),default);
            AssertEqual(TransportStatus.Final,reply.Status);
            AssertTrue(gate.CanServe && store.StableIndex == 1);
        });
        await RunTestAsync("V12 reconciliation conflict cannot resume serving even with a matching ACK", async () =>
        {
            var gate = new ReviewReplicationGate(); var store = new FakeBookingStore();
            var sender = new ReviewReconcileSender();
            await using var coordinator = new CommandCoordinator(Fixtures.SampleDatasetId,gate,store,sender);
            var reply = await coordinator.SubmitAsync(Fixtures.CreateHoldCommand(Fixtures.SampleDatasetId,Guid.NewGuid(),"A",1),default);
            AssertEqual(TransportStatus.Unknown,reply.Status);
            await sender.SecondAttempt.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await gate.Terminal.Task.WaitAsync(TimeSpan.FromSeconds(4));
            AssertTrue(!gate.CanServe);
            AssertEqual(0,gate.ResumeCalls);
            AssertEqual(0L,store.StableIndex);
            AssertEqual(1,store.AppliedEvents.Count);
        });
    }

    private sealed class ReviewLagClock:TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>_ticks;
        internal void Advance(TimeSpan elapsed)=>_ticks+=elapsed.Ticks;
    }

    private sealed class ReviewResponsePeer(int id,string error,int delay) : IPeerChannel
    {
        public int TargetNodeId => id;
        public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent e,TimeSpan timeout,CancellationToken token)
            => (await SendAppendApplyDetailedAsync(e,timeout,token)).Receipt;
        public async Task<PeerAppendResponse> SendAppendApplyDetailedAsync(PersistedEvent e,TimeSpan timeout,CancellationToken token)
        {
            await Task.Delay(delay,token);
            return new(id,error == "PrefixConflict" ? "CONFLICT" : error == "INVARIANT_VIOLATION" ? "REJECTED" : error,null,Error:error);
        }
    }
    private sealed class ReviewReplicationGate : IAuthorityGate, IPendingReplicationGate
    {
        private long _generation;
        public bool CanServe { get; private set; } = true;
        public long CurrentEpoch => 1;
        public int LeaderId => 1;
        public int ResumeCalls;
        public ServingAuthorityStamp? CaptureServingAuthority() => CanServe ? new(_generation, CurrentEpoch, LeaderId) : null;
        public bool IsCurrent(ServingAuthorityStamp authority) =>
            CanServe && authority == new ServingAuthorityStamp(_generation, CurrentEpoch, LeaderId);
        public bool TryBlockUncertain(ServingAuthorityStamp authority)
        {
            if (!IsCurrent(authority)) return false;
            BlockUncertain(); return true;
        }
        internal readonly TaskCompletionSource Terminal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private PersistedEvent? _pending;
        public bool TryBlockPendingReplication(PersistedEvent e)
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, e), e)) return false;
            CanServe = false; Terminal.TrySetResult(); return true;
        }
        public void BlockUncertain() { CanServe=false; _generation++; _pending=null; Terminal.TrySetResult(); }
        public bool TryPauseForReplication(PersistedEvent e, ServingAuthorityStamp authority)
        { if (!IsCurrent(authority)) return false; CanServe=false; _pending=e; return true; }
        public bool IsPendingReplication(PersistedEvent e) => ReferenceEquals(_pending,e);
        public bool TryResumeAfterReplication(PersistedEvent e,AppliedReceipt receipt)
        { ResumeCalls++; CanServe=true; _pending=null; Terminal.TrySetResult(); return true; }
    }
    private sealed class ReviewReconcileSender : IReplicaSender
    {
        private int _calls;
        internal readonly TaskCompletionSource SecondAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ReplicationOutcome> EnsureOneBackupAsync(PersistedEvent e,TimeSpan timeout,CancellationToken token)
        {
            if (++_calls == 1) return Task.FromResult(new ReplicationOutcome(null));
            SecondAttempt.TrySetResult();
            return Task.FromResult(new ReplicationOutcome(new(3,e.Epoch,e.Epoch,e.LogIndex,e.EventId,e.EventHash,null))
                { PeerResponses=[new(2,"CONFLICT",null,Error:"PrefixConflict")] });
        }
    }
}
