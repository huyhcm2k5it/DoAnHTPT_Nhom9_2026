using De6.Contracts;

namespace De6.Cluster.Replication;

/// <summary>
/// Abstraction representing a point-to-point replication transport channel to a specific peer node.
/// Wire implementation (TCP/TLS framed client) is wired in De6.Transport.Tcp (Văn Khoa).
/// </summary>
public interface IPeerChannel
{
    /// <summary>
    /// The configured Node ID of the target peer (2 or 3).
    /// </summary>
    int TargetNodeId { get; }

    /// <summary>
    /// Sends a PersistedEvent to the target backup node and awaits an AppliedReceipt.
    /// Returns null if peer fails, disconnects, rejects, or times out.
    /// </summary>
    Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent persistedEvent, TimeSpan timeout, CancellationToken cancellationToken);

    async Task<PeerAppendResponse> SendAppendApplyDetailedAsync(PersistedEvent entry, TimeSpan timeout, CancellationToken token)
    {
        var receipt = await SendAppendApplyAsync(entry, timeout, token).ConfigureAwait(false);
        return new(TargetNodeId, receipt is null ? "UNAVAILABLE" : "OK", receipt);
    }
}

public sealed record PeerAppendResponse(int NodeId, string Status, AppliedReceipt? Receipt,
    long? ExpectedIndex = null, string? Error = null);
