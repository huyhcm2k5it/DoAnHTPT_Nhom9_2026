using De6.Contracts;

namespace De6.Booking.Domain;

public interface IAuthorityGate
{
    bool CanServe { get; }
    long CurrentEpoch { get; }
    int LeaderId { get; }
    ServingAuthorityStamp? CaptureServingAuthority();
    bool IsCurrent(ServingAuthorityStamp stamp);
    bool TryBlockUncertain(ServingAuthorityStamp stamp);
    void BlockUncertain();
}

public interface IBookingStore : IRequestResultLookup
{
    ValueTask<StableSnapshot> ReadSeatsSnapshotAsync(long expectedIndex, CancellationToken cancellationToken = default);
    // Implementations must read rows and metadata in one transaction and reject an index mismatch.
    ValueTask<StableReservationsSnapshot> ReadReservationsSnapshotAsync(string ownerId, long expectedIndex, CancellationToken cancellationToken = default);

    Task<StoreApplyResult> DecideAndApplyAsync(
        AuthenticatedCommand command,
        ServingAuthorityStamp authority,
        long expectedNextIndex,
        CancellationToken cancellationToken = default);

    Task MarkStableAsync(long logIndex, ServingAuthorityStamp authority, CancellationToken cancellationToken = default);
}

public interface IPendingReplicationGate
{
    bool TryPauseForReplication(PersistedEvent entry, ServingAuthorityStamp authority);
    bool IsPendingReplication(PersistedEvent entry);
    // Check and terminal block must be one state transition, excluding freeze/activation.
    bool TryBlockPendingReplication(PersistedEvent entry);
    bool TryResumeAfterReplication(PersistedEvent entry, AppliedReceipt receipt);
}

public interface ICommandCoordinator : IAsyncDisposable
{
    // Cancellation stops waiting for the reply; it cannot abandon an operation after LocalApplied.
    Task<CommandReply> SubmitAsync(AuthenticatedCommand command, CancellationToken replyCancellation);
    Task<StableSnapshot> GetSeatsAsync(CancellationToken cancellationToken = default);
    Task<CommandReply> GetResultAsync(Guid requestId, string ownerId, CancellationToken cancellationToken = default);
    Task<StableReservationsSnapshot> GetMyReservationsAsync(string authenticatedOwnerId, CancellationToken cancellationToken = default);
    async Task<ReservationsPage> GetMyReservationsPageAsync(string owner, ReservationsCursor? cursor = null,
        CancellationToken cancellationToken = default) => ReservationsPaging.Slice(
            await GetMyReservationsAsync(owner, cancellationToken).ConfigureAwait(false), owner, cursor);
}

public interface IBackupAvailabilityGate
{
    void ReportBackupAvailability(ServingAuthorityStamp authority, long stableIndex, bool available);
}

public interface IReservationPageStore
{
    ValueTask<ReservationsPage> ReadReservationsPageAsync(string owner, long expectedIndex, int offset,
        CancellationToken cancellationToken = default);
}

public interface IDueExpiryStore
{
    Task<IReadOnlyList<InternalExpiryCommand>> ReadDueExpiriesAsync(long expectedIndex, DateTime utcNow,
        CancellationToken cancellationToken = default);
}
