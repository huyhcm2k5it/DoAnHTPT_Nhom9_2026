using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using De6.Booking.Domain;
using De6.Cluster.Replication;
using De6.Contracts;

namespace De6.Domain.UnitTests;

public static class Fixtures
{
    public static readonly Guid SampleDatasetId = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");
    public const string ExpectedHoldHash = "4f83fa113fb5dfad9ef0a1990b0dc0ad31c5b16a9016509b93114bba5ea500b0";
    public const string ExpectedSeedHash = "a79c44cee6baf83e69fd2302e2a49210317de75ae15829b48eb14e21ac14c327";
    public const string ExpectedConfirmHash = "cbf5bde7c245ab352b06053b36788d0de9c04ff8b8ab30e8b43abb62c5a8e0ed";

    public static AuthenticatedCommand CreateHoldCommand(Guid datasetId, Guid requestId, string ownerId, int seatNo)
    {
        var cmd = new CommandData(BookingAction.Hold, 1, seatNo, null);
        var hash = CanonicalProtocol.ComputeCommandHashString(datasetId, ownerId, BookingAction.Hold, 1, seatNo, null);
        var identity = new CommandIdentity(datasetId, requestId, ownerId, hash, cmd);
        return new AuthenticatedCommand(identity);
    }

    public static AuthenticatedCommand CreateConfirmCommand(Guid datasetId, Guid requestId, string ownerId, int seatNo, Guid reservationId)
    {
        var cmd = new CommandData(BookingAction.Confirm, 1, seatNo, reservationId);
        var hash = CanonicalProtocol.ComputeCommandHashString(datasetId, ownerId, BookingAction.Confirm, 1, seatNo, reservationId);
        var identity = new CommandIdentity(datasetId, requestId, ownerId, hash, cmd);
        return new AuthenticatedCommand(identity);
    }

    public static AuthenticatedCommand CreateCancelCommand(Guid datasetId, Guid requestId, string ownerId, int seatNo, Guid reservationId)
    {
        var cmd = new CommandData(BookingAction.Cancel, 1, seatNo, reservationId);
        var hash = CanonicalProtocol.ComputeCommandHashString(datasetId, ownerId, BookingAction.Cancel, 1, seatNo, reservationId);
        var identity = new CommandIdentity(datasetId, requestId, ownerId, hash, cmd);
        return new AuthenticatedCommand(identity);
    }

    public static PersistedEvent CreateSamplePersistedEvent(long logIndex, long epoch = 1, int writerId = 1)
    {
        var eventId = Guid.NewGuid();
        var prevHash = Convert.FromHexString(ExpectedSeedHash);
        var payloadBytes = Encoding.UTF8.GetBytes($"{{\"logIndex\":{logIndex},\"eventId\":\"{eventId:N}\"}}");
        var eventHash = CanonicalProtocol.ComputeEventHashBytes(prevHash, payloadBytes);
        var resultBytes = Encoding.UTF8.GetBytes("{\"code\":\"OK_HELD\"}");
        return new PersistedEvent(SampleDatasetId, logIndex, epoch, writerId, eventId, payloadBytes, eventHash, resultBytes);
    }
}

public sealed class FakeAuthorityGate : IAuthorityGate
{
    private long _generation;
    public bool CanServe { get; set; } = true;
    public long CurrentEpoch { get; set; } = 1;
    public int LeaderId { get; set; } = 1;
    public ServingAuthorityStamp? CaptureServingAuthority() => CanServe ? new(_generation, CurrentEpoch, LeaderId) : null;
    public bool IsCurrent(ServingAuthorityStamp authority) =>
        CanServe && authority == new ServingAuthorityStamp(_generation, CurrentEpoch, LeaderId);
    public bool TryBlockUncertain(ServingAuthorityStamp authority)
    {
        if (!IsCurrent(authority)) return false;
        BlockUncertain(); return true;
    }
    public void BlockUncertain() { CanServe = false; _generation++; }
}

public sealed class FakeBookingStore : De6.Booking.Domain.IBookingStore, De6.Contracts.IBookingStore
{
    public readonly ConcurrentDictionary<int, SeatView> Seats = new();
    public readonly ConcurrentDictionary<Guid, ReservationRecord> Reservations = new();
    public readonly ConcurrentDictionary<Guid, TicketRecord> Tickets = new();
    public readonly ConcurrentDictionary<Guid, ExistingRequestRecord> Requests = new();
    public readonly List<PersistedEvent> AppliedEvents = new();
    public long StableIndex;
    public int NodeId { get; set; } = 2;
    public Guid DatasetId { get; set; } = Fixtures.SampleDatasetId;
    public bool FailMarkStable { get; set; }
    public bool SkipMarkStable { get; set; }
    public Func<Task>? BeforeFindAsync { get; set; }

    public FakeBookingStore()
    {
        for (var i = 1; i <= 10; i++)
            Seats[i] = new SeatView(1, i, SeatStatus.Available, null, null, 0);
    }

    public ValueTask<SeatView> GetSeatAsync(int seatNo, CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(Seats[seatNo]);
    }

    public ValueTask<IReadOnlyList<SeatView>> GetAllSeatsAsync(CancellationToken cancellationToken = default)
    {
        var list = Seats.Values.OrderBy(s => s.SeatNo).ToList() as IReadOnlyList<SeatView>;
        return ValueTask.FromResult(list);
    }

    public ValueTask<ReservationRecord?> GetReservationAsync(Guid reservationId, CancellationToken cancellationToken = default)
    {
        Reservations.TryGetValue(reservationId, out var res);
        return ValueTask.FromResult<ReservationRecord?>(res);
    }

    public ValueTask<TicketRecord?> GetTicketByReservationAsync(Guid reservationId, CancellationToken cancellationToken = default)
    {
        var ticket = Tickets.Values.FirstOrDefault(t => t.ReservationId == reservationId);
        return ValueTask.FromResult(ticket);
    }

    public Func<Task>? BeforeGetReservationsAsync { get; set; }
    public Func<StableReservationsSnapshot, StableReservationsSnapshot>? TransformReservationsSnapshot { get; set; }

    public async ValueTask<StableReservationsSnapshot> ReadReservationsSnapshotAsync(string ownerId, long expectedIndex, CancellationToken cancellationToken = default)
    {
        var rows = await GetReservationsByOwnerAsync(ownerId, cancellationToken);
        if (AppliedEvents.Count != expectedIndex)
            throw new InvalidOperationException("Snapshot index mismatch.");
        var snapshot = new StableReservationsSnapshot(DatasetId, AppliedEvents.LastOrDefault()?.Epoch ?? 1, AppliedEvents.Count, rows);
        return TransformReservationsSnapshot?.Invoke(snapshot) ?? snapshot;
    }

    public async ValueTask<IReadOnlyList<ReservationRecord>> GetReservationsByOwnerAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        if (BeforeGetReservationsAsync is not null)
            await BeforeGetReservationsAsync();
        var list = Reservations.Values.Where(r => r.OwnerId == ownerId).OrderBy(r => r.ReservationId).ToList() as IReadOnlyList<ReservationRecord>;
        return list;
    }

    public async ValueTask<ExistingRequestRecord?> FindByRequestIdAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        if (BeforeFindAsync is not null)
            await BeforeFindAsync();
        Requests.TryGetValue(requestId, out var req);
        return req;
    }

    public async ValueTask<StableSnapshot> ReadSeatsSnapshotAsync(long expectedIndex, CancellationToken cancellationToken = default)
    {
        if (AppliedEvents.Count != expectedIndex)
            throw new InvalidOperationException("Snapshot index mismatch.");
        return new(DatasetId, AppliedEvents.LastOrDefault()?.Epoch ?? 1,
            expectedIndex, await GetAllSeatsAsync(cancellationToken));
    }

    public Task<StoreApplyResult> DecideAndApplyAsync(
        CommandIdentity command,
        AcceptedAuthority authority,
        long expectedNextIndex,
        CancellationToken cancellation = default)
    {
        return DecideAndApplyAsync(new AuthenticatedCommand(command), authority, expectedNextIndex, cancellation);
    }

    public Task<StoreApplyResult> DecideAndApplyAsync(
        AuthenticatedCommand command,
        ServingAuthorityStamp authority,
        long expectedNextIndex,
        CancellationToken cancellationToken = default) =>
        DecideAndApplyAsync(command, authority.Authority, expectedNextIndex, cancellationToken);

    public Task<StoreApplyResult> DecideAndApplyAsync(
        AuthenticatedCommand command,
        AcceptedAuthority authority,
        long expectedNextIndex,
        CancellationToken cancellationToken = default)
    {
        var logIndex = AppliedEvents.Count + 1;
        if (logIndex != expectedNextIndex)
            throw new InvalidOperationException("Apply index mismatch.");
        var (epoch, writerId) = authority;
        var utcNow = DateTime.UtcNow;
        var identity = command.Identity;
        var seat = Seats[identity.Command.SeatNo];
        var reservation = identity.Command.ReservationId is { } id ? Reservations.GetValueOrDefault(id) : null;
        var ticket = reservation is null ? null : Tickets.Values.FirstOrDefault(t => t.ReservationId == reservation.ReservationId);
        var decision = BookingDecisionEngine.Decide(identity.Command, identity.OwnerId, seat,
            reservation, ticket, logIndex, epoch, writerId, utcNow);
        var eventId = Guid.NewGuid();
        var beforeSeatVersion = Seats[command.Identity.Command.SeatNo].VersionIndex;

        // Update in-memory projection
        if (decision.SeatAfter is not null)
            Seats[decision.SeatAfter.SeatNo] = decision.SeatAfter;

        if (decision.ReservationAfter is not null)
            Reservations[decision.ReservationAfter.ReservationId] = decision.ReservationAfter;

        if (decision.TicketCreated is not null)
            Tickets[decision.TicketCreated.TicketId] = decision.TicketCreated;

        // Record request
        Requests[command.Identity.RequestId] = new ExistingRequestRecord(
            command.Identity.RequestId,
            command.Identity.OwnerId,
            command.Identity.CommandHash,
            logIndex,
            decision.Result,
            IsStable: false);

        var prevHash = AppliedEvents.Count == 0
            ? Fixtures.ExpectedSeedHash
            : Convert.ToHexString(AppliedEvents[^1].EventHash.ToArray()).ToLowerInvariant();

        var prevHashBytes = Convert.FromHexString(prevHash);

        var payloadData = new EventPayloadData(
            command.Identity.DatasetId,
            logIndex,
            epoch,
            writerId,
            eventId,
            prevHash,
            command.Identity.RequestId,
            command.Identity.OwnerId,
            command.Identity.CommandHash,
            command.Identity.Command,
            decision,
            beforeSeatVersion,
            decision.Result,
            utcNow);

        var payloadBytes = CanonicalProtocol.SerializeEventPayload(payloadData);
        var eventHashBytes = CanonicalProtocol.ComputeEventHashBytes(prevHashBytes, payloadBytes);
        var resultPayload = CanonicalProtocol.SerializeBusinessResult(decision.Result);

        var persisted = new PersistedEvent(
            command.Identity.DatasetId,
            logIndex,
            epoch,
            writerId,
            eventId,
            payloadBytes,
            eventHashBytes,
            resultPayload);

        AppliedEvents.Add(persisted);
        return Task.FromResult(new StoreApplyResult(persisted, false));
    }

    public Task MarkStableAsync(long logIndex, ServingAuthorityStamp authority, CancellationToken cancellationToken = default) =>
        MarkStableAsync(logIndex, cancellationToken);

    public Task MarkStableAsync(long logIndex, CancellationToken cancellationToken = default)
    {
        if (FailMarkStable) throw new IOException("Simulated stable write failure");
        if (SkipMarkStable) return Task.CompletedTask;
        StableIndex = logIndex;
        foreach (var (reqId, rec) in Requests)
        {
            if (rec.LogIndex <= logIndex)
            {
                Requests[reqId] = rec with { IsStable = true };
            }
        }
        return Task.CompletedTask;
    }

    public long GetStableIndex() => StableIndex;

    public Task<AppliedReceipt> AppendAndApplyAsync(PersistedEvent entry, AuthenticatedPeerAuthority peer, CancellationToken cancellation = default)
    {
        AppliedEvents.Add(entry);
        StableIndex = entry.LogIndex;
        var receipt = new AppliedReceipt(NodeId, peer.Authority.Epoch, entry.Epoch, entry.LogIndex, entry.EventId, entry.EventHash, null);
        return Task.FromResult(receipt);
    }

    public Task<AppliedReceipt> ApplyReplayEntryAsync(PersistedEvent entry, AuthenticatedPeerIdentity authenticatedSource, RecoveryContext context, CancellationToken cancellation = default)
    {
        AppliedEvents.Add(entry);
        StableIndex = entry.LogIndex;
        var receipt = new AppliedReceipt(NodeId, context.TargetEpoch, entry.Epoch, entry.LogIndex, entry.EventId, entry.EventHash, context.RunId);
        return Task.FromResult(receipt);
    }

    public Task<StableSnapshot> ReadStableSnapshotAsync(long expectedIndex, CancellationToken cancellation = default)
    {
        return ReadSeatsSnapshotAsync(expectedIndex, cancellation).AsTask();
    }

    public Task<StoredResultSnapshot?> ReadStableResultAsync(Guid requestId, string owner, long expectedIndex, CancellationToken cancellation = default)
    {
        if (Requests.TryGetValue(requestId, out var req) && req.OwnerId == owner && req.IsStable && req.LogIndex <= expectedIndex)
        {
            var bytes = CanonicalProtocol.SerializeBusinessResult(req.Result);
            return Task.FromResult<StoredResultSnapshot?>(new StoredResultSnapshot(expectedIndex, requestId, owner, req.LogIndex, bytes));
        }
        return Task.FromResult<StoredResultSnapshot?>(null);
    }

    public Task<ReservationsSnapshot> ReadMyReservationsAsync(string owner, long expectedIndex, CancellationToken cancellation = default)
    {
        var list = Reservations.Values.Where(r => r.OwnerId == owner)
            .Select(r => new ReservationReadRow(r.ReservationId, r.TripId, r.SeatNo, r.OwnerId, r.Status, r.CreatedUtc, r.UpdatedIndex))
            .ToList();
        return Task.FromResult(new ReservationsSnapshot(DatasetId, 1, expectedIndex, list));
    }
}

public sealed class FakeReplicationPipeline : IReplicaSender
{
    public bool ShouldSucceed { get; set; } = true;
    public int AckNodeId { get; set; } = 2;
    public Action<PersistedEvent>? OnReplicate { get; set; }
    public Func<PersistedEvent, Task>? BeforeReceiptAsync { get; set; }
    public Func<PersistedEvent, AppliedReceipt?>? ReceiptFactory { get; set; }

    public async Task<ReplicationOutcome> EnsureOneBackupAsync(PersistedEvent persistedEvent, TimeSpan deadline, CancellationToken cancellationToken)
    {
        OnReplicate?.Invoke(persistedEvent);
        if (BeforeReceiptAsync is not null)
            await BeforeReceiptAsync(persistedEvent);
        if (!ShouldSucceed)
            return new ReplicationOutcome(null);

        return new ReplicationOutcome(ReceiptFactory?.Invoke(persistedEvent) ?? new AppliedReceipt(AckNodeId, persistedEvent.Epoch, persistedEvent.Epoch,
            persistedEvent.LogIndex, persistedEvent.EventId, persistedEvent.EventHash, null));
    }
}

public sealed class FakePeerChannel : IPeerChannel
{
    public int TargetNodeId { get; set; }
    public bool ShouldSucceed { get; set; } = true;
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;
    public Func<PersistedEvent, AppliedReceipt?>? CustomReceiptFactory { get; set; }

    public FakePeerChannel(int targetNodeId)
    {
        TargetNodeId = targetNodeId;
    }

    public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent persistedEvent, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
        }

        if (!ShouldSucceed) return null;

        if (CustomReceiptFactory is not null)
            return CustomReceiptFactory(persistedEvent);

        return new AppliedReceipt(
            TargetNodeId,
            persistedEvent.Epoch,
            persistedEvent.Epoch,
            persistedEvent.LogIndex,
            persistedEvent.EventId,
            persistedEvent.EventHash,
            RecoveryRunId: null);
    }
}
