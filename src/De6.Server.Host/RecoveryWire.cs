using System.Text.Json;
using De6.Cluster.Control;
using De6.Contracts;

namespace De6.Server.Host;

internal static class RecoveryWire
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static T Read<T>(JsonElement value) => value.Deserialize<T>(Json)
        ?? throw new InvalidDataException("Missing recovery payload.");
    internal static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, Json);
    internal static ManifestData Pack(RecoveryManifest m) => new(m.RunId, m.DatasetId, m.Kind, m.PreviousAuthority,
        m.NewAuthority, m.ParticipantNodeIds.ToArray(), m.SchemaVersion, m.TargetIndex, m.HeadHash,
        m.BusinessDigest, m.FenceEvidenceReference, m.FenceOperatorId);
    internal static RecoveryManifest Unpack(ManifestData m) => new(m.RunId, m.DatasetId, m.Kind, m.PreviousAuthority,
        m.NewAuthority, m.ParticipantNodeIds, m.SchemaVersion, m.TargetIndex, m.HeadHash, m.BusinessDigest,
        m.FenceEvidenceReference, m.FenceOperatorId);
    internal static HistoryData Pack(VerifiedRecoveryHistory h) => new(h.NodeId, h.DatasetId, h.SchemaVersion,
        h.AcceptedAuthority, h.LastAppliedIndex, h.HeadHash, h.BusinessDigest, h.AuditVerified, h.Frozen,
        h.Checkpoints.Select(c => new CheckpointData(c.Index, c.PreviousHash, c.HeadHash, c.BusinessDigest)).ToArray());
    internal static VerifiedRecoveryHistory Unpack(HistoryData h)
    {
        var result = new VerifiedRecoveryHistory(h.NodeId, h.DatasetId, h.SchemaVersion, h.AcceptedAuthority,
            h.LastAppliedIndex, h.HeadHash, h.BusinessDigest, h.AuditVerified, h.Frozen,
            h.Checkpoints.Select(c => new RecoveryHistoryCheckpoint(c.Index, c.PreviousHash, c.HeadHash, c.BusinessDigest)));
        result.Validate();
        return result;
    }
    internal static ReadbackData Pack(RecoveryManifestReadback r) => new(r.NodeId, Pack(r.Manifest),
        r.AcceptedAuthority, r.SchemaVersion, r.LastAppliedIndex, r.HeadHash, r.BusinessDigest, r.AuditVerified, r.IsCompleted);
    internal static RecoveryManifestReadback Unpack(ReadbackData r) => new(r.NodeId, Unpack(r.Manifest),
        r.AcceptedAuthority, r.SchemaVersion, r.LastAppliedIndex, r.HeadHash, r.BusinessDigest, r.AuditVerified, r.IsCompleted);
}

internal sealed record ManifestData(Guid RunId, Guid DatasetId, RecoveryRunKind Kind, AcceptedAuthority? PreviousAuthority,
    AcceptedAuthority NewAuthority, int[] ParticipantNodeIds, int SchemaVersion, long TargetIndex,
    ReadOnlyMemory<byte> HeadHash, ReadOnlyMemory<byte> BusinessDigest, string? FenceEvidenceReference, string? FenceOperatorId);
internal sealed record CheckpointData(long Index, ReadOnlyMemory<byte> PreviousHash, ReadOnlyMemory<byte> HeadHash,
    ReadOnlyMemory<byte> BusinessDigest);
internal sealed record HistoryData(int NodeId, Guid DatasetId, int SchemaVersion, AcceptedAuthority? AcceptedAuthority,
    long LastAppliedIndex, ReadOnlyMemory<byte> HeadHash, ReadOnlyMemory<byte> BusinessDigest, bool AuditVerified,
    bool Frozen, CheckpointData[] Checkpoints);
internal sealed record ReadbackData(int NodeId, ManifestData Manifest, AcceptedAuthority? AcceptedAuthority,
    int SchemaVersion, long LastAppliedIndex, ReadOnlyMemory<byte> HeadHash, ReadOnlyMemory<byte> BusinessDigest,
    bool AuditVerified, bool IsCompleted);

// This is an explicit assertion by the trusted operator authenticated with the admin certificate.
// A heartbeat timeout is never converted into physical fence evidence.
internal sealed class OperatorFenceVerifier(string operatorId, string evidenceReference) : IPhysicalFenceVerifier
{
    public bool Verify(FenceEvidence evidence, int expectedFormerLeaderNodeId) =>
        evidence.FormerLeaderNodeId == expectedFormerLeaderNodeId && evidence.OperatorId == operatorId &&
        evidence.EvidenceReference == evidenceReference && !string.IsNullOrWhiteSpace(operatorId) &&
        !string.IsNullOrWhiteSpace(evidenceReference);
}
