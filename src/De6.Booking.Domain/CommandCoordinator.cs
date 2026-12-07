using System.Threading.Channels;
using System.Text.Json;
using De6.Contracts;
using De6.Cluster.Replication;

namespace De6.Booking.Domain;

public sealed class CommandCoordinator : ICommandCoordinator
{
    private sealed record MutationWorkItem(AuthenticatedCommand Command, ServingAuthorityStamp Authority,
        TaskCompletionSource<CommandReply> Completion, bool InternalExpiry)
    {
        public bool LocalApplyStarted { get; set; }
    }

    private readonly Guid _datasetId;
    private readonly IAuthorityGate _authorityGate;
    private readonly IBookingStore _store;
    private readonly IReplicaSender _replication;
    private readonly Func<AcceptedAuthority, long, CancellationToken, Task<bool>>? _backupPreflight;
    private readonly Channel<MutationWorkItem> _queue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _workerTask;
    private readonly TimeProvider _timeProvider;
    private readonly Action<string> _diagnostic;
    private long _replicationRetryCount;
    private Guid? _pendingRequestId;
    private readonly object _diagnosticsSync = new();

    public CoordinatorRuntimeStatus RuntimeStatus
    {
        get { lock (_diagnosticsSync) return new(_queue.Reader.Count, Interlocked.Read(ref _replicationRetryCount), _pendingRequestId); }
    }

    // Mutex ensuring snapshot reads don't see uncommitted/unstable in-flight mutations
    private readonly SemaphoreSlim _mutationLock = new(1, 1);
    private volatile bool _hasInFlightMutation;

    public bool HasInFlightMutation => _hasInFlightMutation;

    public CommandCoordinator(
        Guid datasetId,
        IAuthorityGate authorityGate,
        IBookingStore store,
        IReplicaSender replication,
        int queueCapacity = 256,
        Func<AcceptedAuthority, long, CancellationToken, Task<bool>>? backupPreflight = null,
        TimeProvider? timeProvider = null, Action<string>? diagnostic = null)
    {
        _datasetId = datasetId;
        _authorityGate = authorityGate;
        _store = store;
        _replication = replication;
        _backupPreflight = backupPreflight;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnostic = diagnostic ?? Console.Error.WriteLine;

        var options = new BoundedChannelOptions(queueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        };
        _queue = Channel.CreateBounded<MutationWorkItem>(options);
        _workerTask = Task.Run(ProcessQueueAsync);
    }

    public Task<CommandReply> SubmitAsync(AuthenticatedCommand command, CancellationToken replyCancellation) =>
        SubmitCoreAsync(command, false, replyCancellation);

    /// <summary>Trusted in-process worker port; no client dispatcher or public pending codec can call this path.</summary>
    public Task<CommandReply> SubmitExpiryAsync(InternalExpiryCommand command, CancellationToken replyCancellation = default) =>
        SubmitCoreAsync(command.ToCommand(), true, replyCancellation);

    private async Task<CommandReply> SubmitCoreAsync(AuthenticatedCommand command, bool internalExpiry, CancellationToken replyCancellation)
    {
        if (internalExpiry != (command.Identity.Command.Action == BookingAction.Expire) ||
            !internalExpiry && command.Identity.Command.ExpectedExpiresAtUtc is not null)
            return new(TransportStatus.Rejected, null, "INTERNAL_EXPIRY_ONLY");
        var authority = _authorityGate.CaptureServingAuthority();
        if (authority is null)
            return new CommandReply(TransportStatus.ClusterNotReady, null);

        var tcs = new TaskCompletionSource<CommandReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new MutationWorkItem(command, authority.Value, tcs, internalExpiry);

        // Queue limit check (max 256)
        if (!_queue.Writer.TryWrite(item))
        {
            return new CommandReply(TransportStatus.RetryLater, null);
        }

        // Wait for worker completion or reply cancellation
        if (replyCancellation.CanBeCanceled)
        {
            if (replyCancellation.IsCancellationRequested)
            {
                return new CommandReply(TransportStatus.Unknown, null);
            }

            using var reg = replyCancellation.Register(() =>
            {
                // Cancellation only cancels waiting for the reply; it does NOT cancel the background work!
                tcs.TrySetCanceled(replyCancellation);
            });

            try
            {
                return await tcs.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Return Unknown status to the caller if reply was canceled while operation proceeded
                return new CommandReply(TransportStatus.Unknown, null);
            }
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<StableSnapshot> GetSeatsAsync(CancellationToken cancellationToken = default)
    {
        if (!_authorityGate.CanServe)
            throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");

        // Wait if a mutation is currently in-flight between LocalApplied and Stable
        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_authorityGate.CanServe)
                throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");
            var authority = _authorityGate.CaptureServingAuthority()
                ?? throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");
            var epoch = authority.Epoch;
            var stableIndex = _store.GetStableIndex();
            if (!await CheckBackupAsync(cancellationToken, authority).ConfigureAwait(false))
                throw new InvalidOperationException("No verified backup is available.");
            var snapshot = await _store.ReadSeatsSnapshotAsync(stableIndex, cancellationToken).ConfigureAwait(false);
            if (!_authorityGate.IsCurrent(authority))
                throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");
            if (snapshot.DatasetId != _datasetId || snapshot.Epoch != epoch || snapshot.AppliedIndex != stableIndex)
                throw new InvalidOperationException("Seat snapshot does not match the authoritative stable state.");
            return snapshot;
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    public async Task<CommandReply> GetResultAsync(Guid requestId, string ownerId, CancellationToken cancellationToken = default)
    {
        if (!_authorityGate.CanServe)
            return new CommandReply(TransportStatus.ClusterNotReady, null);

        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        if (!_authorityGate.CanServe)
            return new CommandReply(TransportStatus.ClusterNotReady, null);
            var authority = _authorityGate.CaptureServingAuthority();
            if (authority is null) return new CommandReply(TransportStatus.ClusterNotReady, null);
            var stableIndex = _store.GetStableIndex();
            if (!await CheckBackupAsync(cancellationToken, authority.Value).ConfigureAwait(false))
                return new CommandReply(TransportStatus.ClusterNotReady, null);
            var existing = await _store.FindByRequestIdAsync(requestId, cancellationToken).ConfigureAwait(false);
            if (!_authorityGate.IsCurrent(authority.Value) || _store.GetStableIndex() != stableIndex)
                return new CommandReply(TransportStatus.ClusterNotReady, null);
            if (existing is null)
                return new CommandReply(TransportStatus.NotFound, null) { AppliedIndex = stableIndex };

            if (!string.Equals(existing.OwnerId, ownerId, StringComparison.Ordinal))
                return new CommandReply(TransportStatus.Rejected, null);

            if (existing.IsStable && existing.LogIndex <= stableIndex)
                return new CommandReply(TransportStatus.Final, existing.Result) { AppliedIndex = stableIndex, CommandHash = existing.CommandHash };

            return new CommandReply(TransportStatus.Unknown, null) { CommandHash = existing.CommandHash };
        }
        finally { _mutationLock.Release(); }
    }

    public async Task<StableReservationsSnapshot> GetMyReservationsAsync(string authenticatedOwnerId, CancellationToken cancellationToken = default)
    {
        if (!_authorityGate.CanServe)
            throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");

        ArgumentException.ThrowIfNullOrWhiteSpace(authenticatedOwnerId);

        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_authorityGate.CanServe)
                throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");

            var authority = _authorityGate.CaptureServingAuthority()
                ?? throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");
            var epoch = authority.Epoch;
            var stableIndex = _store.GetStableIndex();
            if (!await CheckBackupAsync(cancellationToken, authority).ConfigureAwait(false))
                throw new InvalidOperationException("No verified backup is available.");
            var snapshot = await _store.ReadReservationsSnapshotAsync(authenticatedOwnerId, stableIndex, cancellationToken).ConfigureAwait(false);

            if (!_authorityGate.IsCurrent(authority))
                throw new InvalidOperationException("Cluster is not ready to serve authoritative reads.");

            if (snapshot.DatasetId != _datasetId || snapshot.Epoch != epoch || snapshot.AppliedIndex != stableIndex)
                throw new InvalidOperationException("Reservation snapshot does not match the authoritative stable state.");
            return snapshot;
        }
        finally
        {
            _mutationLock.Release();
        }
    }

    public async Task<ReservationsPage> GetMyReservationsPageAsync(string owner, ReservationsCursor? cursor = null,
        CancellationToken cancellationToken = default)
    {
        BookingCanonical.ValidateOwner(owner);
        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_authorityGate.CanServe) throw new InvalidOperationException("Cluster is not ready.");
            var authority = _authorityGate.CaptureServingAuthority()
                ?? throw new InvalidOperationException("Cluster is not ready.");
            long epoch = authority.Epoch, index = _store.GetStableIndex();
            ReservationsPaging.ValidateCursor(cursor, owner, _datasetId, epoch, index);
            if (!await CheckBackupAsync(cancellationToken, authority).ConfigureAwait(false))
                throw new InvalidOperationException("No verified backup is available.");
            ReservationsPage page;
            if (_store is IReservationPageStore paged)
                page = await paged.ReadReservationsPageAsync(owner, index, cursor?.Offset ?? 0, cancellationToken).ConfigureAwait(false);
            else
                page = ReservationsPaging.Slice(await _store.ReadReservationsSnapshotAsync(owner, index, cancellationToken)
                    .ConfigureAwait(false), owner, cursor);
            if (!_authorityGate.IsCurrent(authority) || page.DatasetId != _datasetId ||
                page.Epoch != epoch || page.AppliedIndex != index || page.Reservations.Count > PagingLimits.Reservations)
                throw new InvalidOperationException("Reservation page does not match the authoritative stable prefix.");
            return page;
        }
        finally { _mutationLock.Release(); }
    }

    // Expiry scans hold a SQL snapshot lease. Serialize them with mutation admission,
    // just like public stable reads, so the worker cannot make a healthy write fail
    // merely by owning a concurrent snapshot lease.
    public async Task<IReadOnlyList<InternalExpiryCommand>> GetDueExpiriesAsync(DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        await _mutationLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var authority = _authorityGate.CaptureServingAuthority();
            if (authority is null || _store is not IDueExpiryStore reader) return [];
            long index = _store.GetStableIndex();
            if (!await CheckBackupAsync(cancellationToken, authority.Value).ConfigureAwait(false)) return [];
            var due = await reader.ReadDueExpiriesAsync(index, utcNow, cancellationToken).ConfigureAwait(false);
            if (!_authorityGate.IsCurrent(authority.Value) || _store.GetStableIndex() != index) return [];
            return due;
        }
        finally { _mutationLock.Release(); }
    }

    private async Task ProcessQueueAsync()
    {
        var reader = _queue.Reader;
        try
        {
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    try
                    {
                        await ProcessSingleMutationAsync(item).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (_cts.IsCancellationRequested)
                    {
                        // Cancellation may arrive after SQL committed but before its result was observed.
                        if (item.LocalApplyStarted) _authorityGate.TryBlockUncertain(item.Authority);
                        item.Completion.TrySetResult(new CommandReply(item.LocalApplyStarted
                            ? TransportStatus.Unknown : TransportStatus.ClusterNotReady, null));
                        throw;
                    }
                    catch (BookingCommandNotApplicableException error) when (item.InternalExpiry)
                    {
                        // Proven pre-Apply no-op. Keep serving and do not reserve/poison the durable expiry RequestId.
                        item.Completion.TrySetResult(new(TransportStatus.Rejected, null, error.Code));
                    }
                    catch (Exception) when (!_cts.IsCancellationRequested)
                    {
                        _authorityGate.TryBlockUncertain(item.Authority);
                        item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        finally
        {
            while (reader.TryRead(out var item))
                item.Completion.TrySetResult(new CommandReply(TransportStatus.ClusterNotReady, null));
        }
    }

    private async Task ProcessSingleMutationAsync(MutationWorkItem item)
    {
        var cmd = item.Command;

        // Ensure single mutation is in flight
        await _mutationLock.WaitAsync(_cts.Token).ConfigureAwait(false);
        _hasInFlightMutation = true;
        try
        {
            if (!_authorityGate.IsCurrent(item.Authority))
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.ClusterNotReady, null));
                return;
            }

            var epoch = item.Authority.Epoch;
            var writerId = item.Authority.LeaderId;

            if (!await CheckBackupAsync(_cts.Token, item.Authority).ConfigureAwait(false))
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.ClusterNotReady, null));
                return;
            }

            // 1. Identity & Dedup validation
            var valResult = await CommandIdentityValidator.ValidateAndCheckDedupAsync(
                cmd,
                _datasetId,
                _store,
                _cts.Token, internalExpiry: item.InternalExpiry).ConfigureAwait(false);

            if (!_authorityGate.IsCurrent(item.Authority))
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.ClusterNotReady, null));
                return;
            }

            if (valResult.Status == ValidationStatus.RejectedBeforeEvent)
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Rejected, null, valResult.ErrorCode));
                return;
            }

            if (valResult.Status == ValidationStatus.DuplicateStable)
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Final, valResult.CachedResult) { CommandHash = cmd.Identity.CommandHash });
                return;
            }

            if (valResult.Status == ValidationStatus.Conflict)
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Rejected, null, valResult.ErrorCode));
                return;
            }

            if (valResult.Status == ValidationStatus.DuplicateInFlight)
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                return;
            }

            var nextIndex = _store.GetStableIndex() + 1;
            var authority = item.Authority.Authority;
            if (_backupPreflight is not null &&
                (!await _backupPreflight(authority, nextIndex - 1, _cts.Token).ConfigureAwait(false) ||
                    !_authorityGate.IsCurrent(item.Authority)))
            {
                item.Completion.TrySetResult(new CommandReply(TransportStatus.ClusterNotReady, null));
                return;
            }
            item.LocalApplyStarted = true;
            var applied = await _store.DecideAndApplyAsync(
                cmd, item.Authority, nextIndex, _cts.Token).ConfigureAwait(false);
            var persistedEvent = applied.Event;
            var result = CanonicalProtocol.DeserializeBusinessResult(persistedEvent.ResultPayload.Span);

            if (applied.ExistingResult || persistedEvent.DatasetId != _datasetId ||
                persistedEvent.LogIndex != nextIndex || persistedEvent.Epoch != epoch || persistedEvent.WriterId != writerId ||
                !_authorityGate.IsCurrent(item.Authority))
            {
                _authorityGate.TryBlockUncertain(item.Authority);
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                return;
            }

            await DemoFaults.HitAsync("BeforeReplication", cmd.Identity.RequestId, null, _cts.Token).ConfigureAwait(false);

            // 4. Synchronous Replication to Backup (Quorum 2/3)
            AppliedReceipt? receipt;
            try
            {
                var outcome = await _replication.EnsureOneBackupAsync(persistedEvent, TimeSpan.FromSeconds(5), _cts.Token).ConfigureAwait(false);
                if (!_authorityGate.IsCurrent(item.Authority))
                {
                    item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                    return;
                }
                if (outcome.HasFatalRejection)
                {
                    // An authenticated conflicting history requires operator investigation,
                    // even when another backup has durably acknowledged this local event.
                    _authorityGate.TryBlockUncertain(item.Authority);
                    item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                    return;
                }
                receipt = outcome.MatchingReceipt;
            }
            catch (Exception) when (!_cts.IsCancellationRequested)
            {
                receipt = null;
            }

            if (receipt is null || receipt.NodeId is < 1 or > 3 || receipt.NodeId == writerId ||
                receipt.AuthorityEpoch != epoch || receipt.EventEpoch != persistedEvent.Epoch ||
                receipt.LogIndex != persistedEvent.LogIndex || receipt.EventId != persistedEvent.EventId ||
                receipt.RecoveryRunId is not null || !receipt.EventHash.Span.SequenceEqual(persistedEvent.EventHash.Span))
            {
                await ReconcileMissingReceiptAsync(item, persistedEvent).ConfigureAwait(false);
                return;
            }

            // 5. Mark Stable and complete FINAL
            if (!_authorityGate.IsCurrent(item.Authority))
            {
                _authorityGate.TryBlockUncertain(item.Authority);
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                return;
            }
            try
            {
                await _store.MarkStableAsync(persistedEvent.LogIndex, item.Authority, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                _authorityGate.TryBlockUncertain(item.Authority);
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                return;
            }
            if (_store.GetStableIndex() < persistedEvent.LogIndex || !_authorityGate.IsCurrent(item.Authority))
            {
                _authorityGate.TryBlockUncertain(item.Authority);
                item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
                return;
            }
            item.Completion.TrySetResult(new CommandReply(TransportStatus.Final, result) { CommandHash = cmd.Identity.CommandHash });
        }
        finally
        {
            _hasInFlightMutation = false;
            _mutationLock.Release();
        }
    }

    private async Task<bool> CheckBackupAsync(CancellationToken token, ServingAuthorityStamp expected)
    {
        if (!_authorityGate.IsCurrent(expected)) return false;
        if (_backupPreflight is null) return true;
        var authority = expected.Authority;
        long index = _store.GetStableIndex();
        bool available = await _backupPreflight(authority, index, token).ConfigureAwait(false);
        (_authorityGate as IBackupAvailabilityGate)?.ReportBackupAvailability(expected, index, available);
        return available && _authorityGate.IsCurrent(expected);
    }

    private async Task ReconcileMissingReceiptAsync(MutationWorkItem item, PersistedEvent entry)
    {
        var gate = _authorityGate as IPendingReplicationGate;
        var pending = gate?.TryPauseForReplication(entry, item.Authority) == true;
        if (!pending) _authorityGate.TryBlockUncertain(item.Authority);
        item.Completion.TrySetResult(new CommandReply(TransportStatus.Unknown, null));
        if (!pending || gate is null) return;

        lock (_diagnosticsSync) _pendingRequestId = item.Command.Identity.RequestId;
        TraceReplication("replication_pending", item, entry, 0);
        // The caller's wait is bounded. One worker retains the grant and reconciles the exact
        // durable event at a bounded rate until a receipt, authority change, or permanent fault.
        int attempt = 0;
        try
        {
            while (gate.IsPendingReplication(entry))
            {
                double seconds = Math.Min(15, Math.Pow(2, Math.Min(attempt, 4)));
                var delay = TimeSpan.FromSeconds(seconds) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 251));
                await Task.Delay(delay, _timeProvider, _cts.Token).ConfigureAwait(false);
                if (!gate.IsPendingReplication(entry)) return;
                attempt++;
                Interlocked.Increment(ref _replicationRetryCount);
                TraceReplication("replication_retry", item, entry, attempt);
                ReplicationOutcome response;
                try
                {
                    response = await _replication.EnsureOneBackupAsync(entry, TimeSpan.FromSeconds(5), _cts.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (!_cts.IsCancellationRequested &&
                    error is IOException or TimeoutException or System.Net.Sockets.SocketException or OperationCanceledException)
                {
                    continue;
                }
                catch (Exception) when (!_cts.IsCancellationRequested)
                {
                    bool blocked = gate.TryBlockPendingReplication(entry);
                    TraceReplication(blocked ? "replication_fault" : "replication_stale_reply", item, entry, attempt);
                    return;
                }
                if (!gate.IsPendingReplication(entry)) return;
                if (response.HasFatalRejection)
                {
                    bool blocked = gate.TryBlockPendingReplication(entry);
                    TraceReplication(blocked ? "replication_conflict" : "replication_stale_reply", item, entry, attempt);
                    return;
                }
                if (response.MatchingReceipt is { } receipt && gate.TryResumeAfterReplication(entry, receipt))
                {
                    TraceReplication("replication_resumed", item, entry, attempt);
                    return;
                }
            }
        }
        finally
        {
            lock (_diagnosticsSync) _pendingRequestId = null;
        }
    }

    private void TraceReplication(string category, MutationWorkItem item, PersistedEvent entry, int attempt)
    {
        try { _diagnostic(JsonSerializer.Serialize(new { category, datasetId = _datasetId, nodeId = entry.WriterId,
            epoch = entry.Epoch, requestId = item.Command.Identity.RequestId, entry.EventId, entry.LogIndex, attempt })); }
        catch { /* Diagnostics cannot change the durable protocol outcome. */ }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        _cts.Cancel();
        try
        {
            await _workerTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        _mutationLock.Dispose();
        _cts.Dispose();
    }
}

public sealed record CoordinatorRuntimeStatus(int QueueDepth, long ReplicationRetryCount, Guid? PendingRequestId);
