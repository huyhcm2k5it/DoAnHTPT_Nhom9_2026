namespace De6.Contracts;

/// <summary>Explicit operator decision for a divergent returning node. Never inferred from timeouts.</summary>
public sealed record ArchiveRepairPlan(Guid RunId, Guid DatasetId, int NodeId, long ObservedIndex,
    ReadOnlyMemory<byte> ObservedHeadHash, ReadOnlyMemory<byte> ObservedBusinessDigest, string OperatorId, string Reason);
public sealed record ArchiveRepairReceipt(Guid RunId, int NodeId, string ArchivePath, string ArchiveSha256);

public interface IArchiveRepairProgress
{
    void RecordArchivedReset(Guid runId, long previousIndex);
}
