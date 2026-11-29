using De6.Contracts;

namespace De6.Cluster.Replication;

public sealed record ReplicationOutcome(AppliedReceipt? MatchingReceipt)
{
    public IReadOnlyList<PeerAppendResponse> PeerResponses { get; init; } = [];
    public bool HasFatalRejection => PeerResponses.Any(response =>
        IsCode(response.Status, "CONFLICT") || IsCode(response.Status, "PREFIXCONFLICT") ||
        IsCode(response.Error, "PREFIXCONFLICT") || IsCode(response.Error, "INVARIANTVIOLATION"));
    public bool IsUncertain => MatchingReceipt is null || HasFatalRejection;

    private static bool IsCode(string? actual, string expected) =>
        string.Equals(actual?.Replace("_", "", StringComparison.Ordinal), expected, StringComparison.OrdinalIgnoreCase);
}

public interface IReplicaSender
{
    // A receipt must match node, both epochs, index, event and hash after durable Apply.
    // This interface does not implement matching, network I/O, or durability.
    Task<ReplicationOutcome> EnsureOneBackupAsync(PersistedEvent persistedEvent, TimeSpan deadline, CancellationToken shutdown);
}
