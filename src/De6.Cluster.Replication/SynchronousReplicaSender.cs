using De6.Contracts;
using System.Collections.Concurrent;

namespace De6.Cluster.Replication;

/// <summary>
/// Implements the synchronous Primary-to-Backup replication sender protocol (Q5).
/// Coordinates parallel distribution of PersistedEvent to backup nodes via IPeerChannel abstractions.
/// Verifies peer receipts strictly (LogIndex, EventId, Epoch, Hash, and matching target NodeId)
/// to achieve a 2/3 Quorum (Primary + at least 1 durable Backup) before advancing StableIndex.
/// 
/// Note on Integration Boundary:
/// Wire framing (TCP/TLS) is encapsulated behind IPeerChannel (implemented in De6.Transport.Tcp by Văn Khoa).
/// Storage and replay apply are executed by SqlReplicaApply (implemented in De6.Booking.Persistence by Huy).
/// </summary>
public sealed class SynchronousReplicaSender : IReplicaSender
{
    private readonly IReadOnlyList<IPeerChannel> _peerChannels;
    private readonly int _localNodeId;
    private readonly Action<PeerAppendResponse>? _report;

    public SynchronousReplicaSender(IReadOnlyList<IPeerChannel> peerChannels, int localNodeId = 1, Action<PeerAppendResponse>? report = null)
    {
        _peerChannels = peerChannels ?? throw new ArgumentNullException(nameof(peerChannels));
        _localNodeId = localNodeId;
        _report = report;
    }

    public async Task<ReplicationOutcome> EnsureOneBackupAsync(PersistedEvent persistedEvent, TimeSpan deadline, CancellationToken shutdown)
    {
        ArgumentNullException.ThrowIfNull(persistedEvent);

        if (_peerChannels.Count == 0)
        {
            return new ReplicationOutcome(null);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        cts.CancelAfter(deadline);

        var rejections = new ConcurrentBag<PeerAppendResponse>();
        // Every call has a bounded lifetime, including adapters that ignore cancellation.
        var tasks = _peerChannels.Select(async channel =>
        {
            try
            {
                var response = await channel.SendAppendApplyDetailedAsync(persistedEvent, deadline, cts.Token)
                    .WaitAsync(cts.Token).ConfigureAwait(false);
                var receipt = response.Receipt;
                if (receipt is null) rejections.Add(response);
                if (IsValidReceipt(receipt, persistedEvent, _localNodeId, channel.TargetNodeId))
                {
                    return receipt;
                }
            }
            catch (Exception)
            {
                rejections.Add(new(channel.TargetNodeId, cts.IsCancellationRequested ? "TIMEOUT" : "UNAVAILABLE", null));
            }
            return null;
        }).ToList();

        // Do not cancel a healthy slower backup when the first receipt arrives. Each attempt
        // is still bounded by the shared deadline, and late receipts cannot affect another call.
        var receipts = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var response in rejections)
        {
            try { _report?.Invoke(response); } catch { /* Diagnostics cannot change quorum. */ }
        }
        return new ReplicationOutcome(receipts.FirstOrDefault(receipt => receipt is not null))
            { PeerResponses = rejections.ToArray() };
    }

    private static bool IsValidReceipt(AppliedReceipt? receipt, PersistedEvent persistedEvent, int localNodeId, int expectedTargetNodeId)
    {
        if (receipt is null) return false;
        if (expectedTargetNodeId is < 1 or > 3 || expectedTargetNodeId == localNodeId) return false;
        if (receipt.NodeId != expectedTargetNodeId) return false;
        if (receipt.AuthorityEpoch != persistedEvent.Epoch) return false;
        if (receipt.EventEpoch != persistedEvent.Epoch) return false;
        if (receipt.LogIndex != persistedEvent.LogIndex) return false;
        if (receipt.EventId != persistedEvent.EventId) return false;
        if (receipt.RecoveryRunId is not null) return false;
        if (!receipt.EventHash.Span.SequenceEqual(persistedEvent.EventHash.Span)) return false;

        return true;
    }
}
