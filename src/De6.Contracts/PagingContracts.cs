namespace De6.Contracts;

public static class PagingLimits
{
    public const int RecoveryCheckpoints = 256;
    public const int Reservations = 128;
    public const int TargetPayloadBytes = 256 * 1024;
}
public sealed record RecoveryHistorySummary(Guid RunId, int NodeId, Guid DatasetId, int SchemaVersion,
    AcceptedAuthority? AcceptedAuthority, long LastAppliedIndex, ReadOnlyMemory<byte> HeadHash,
    ReadOnlyMemory<byte> BusinessDigest, bool AuditVerified, bool Frozen, long CheckpointCount);
public sealed record RecoveryCheckpointPage(Guid RunId, int NodeId, Guid DatasetId, long FrozenIndex,
    long StartIndex, IReadOnlyList<RecoveryHistoryCheckpoint> Checkpoints);
public sealed record ReservationsCursor(Guid DatasetId, long Epoch, long AppliedIndex, string OwnerId, int Offset);
public sealed record ReservationsPage(Guid DatasetId, long Epoch, long AppliedIndex,
    IReadOnlyList<ReservationReadRow> Reservations, int? NextOffset);

public static class ReservationsPaging
{
    public static void ValidateCursor(ReservationsCursor? cursor, string owner, Guid dataset, long epoch, long index)
    {
        if (cursor is not null && (cursor.DatasetId != dataset || cursor.Epoch != epoch ||
            cursor.AppliedIndex != index || cursor.OwnerId != owner || cursor.Offset < 0))
            throw new InvalidOperationException("Reservation cursor no longer matches the authoritative snapshot.");
    }
    public static ReservationsPage Slice(StableReservationsSnapshot snapshot, string owner, ReservationsCursor? cursor)
    {
        ValidateCursor(cursor, owner, snapshot.DatasetId, snapshot.Epoch, snapshot.AppliedIndex);
        int offset = cursor?.Offset ?? 0;
        var rows = snapshot.Reservations.OrderBy(r => r.ReservationId).Skip(offset).Take(PagingLimits.Reservations + 1)
            .Select(r => new ReservationReadRow(r.ReservationId, r.TripId, r.SeatNo, r.OwnerId, r.Status, r.CreatedUtc, r.UpdatedIndex)).ToArray();
        return new(snapshot.DatasetId, snapshot.Epoch, snapshot.AppliedIndex, rows.Take(PagingLimits.Reservations).ToArray(),
            rows.Length > PagingLimits.Reservations ? checked(offset + PagingLimits.Reservations) : null);
    }
}

/// <summary>Rejects mixed, missing or duplicated pages before a recovery planner sees evidence.</summary>
public sealed class RecoveryHistoryAssembler
{
    private readonly RecoveryHistorySummary _summary;
    private readonly List<RecoveryHistoryCheckpoint> _points = [];
    public RecoveryHistoryAssembler(RecoveryHistorySummary summary)
    {
        if (summary.RunId == Guid.Empty || summary.DatasetId == Guid.Empty || summary.NodeId is < 1 or > 3 ||
            summary.LastAppliedIndex < 0 || summary.LastAppliedIndex >= int.MaxValue ||
            summary.CheckpointCount != summary.LastAppliedIndex + 1 || !summary.Frozen || !summary.AuditVerified ||
            summary.HeadHash.Length != 32 || summary.BusinessDigest.Length != 32)
            throw new InvalidDataException("Invalid frozen history summary.");
        _summary = summary;
    }
    public int Count => _points.Count;
    public bool Complete => Count == _summary.CheckpointCount;
    public IReadOnlyList<RecoveryHistoryCheckpoint> Checkpoints => _points.AsReadOnly();
    public void Add(RecoveryCheckpointPage page)
    {
        if (page.RunId != _summary.RunId || page.NodeId != _summary.NodeId || page.DatasetId != _summary.DatasetId ||
            page.FrozenIndex != _summary.LastAppliedIndex || page.StartIndex != Count || Complete ||
            page.Checkpoints.Count != Math.Min(PagingLimits.RecoveryCheckpoints, _summary.CheckpointCount - Count))
            throw new InvalidDataException("History page does not match the requested frozen range.");
        var previous = Count == 0 ? ReadOnlyMemory<byte>.Empty : _points[^1].HeadHash;
        for (int i = 0; i < page.Checkpoints.Count; i++)
        {
            var point = page.Checkpoints[i];
            if (point.Index != Count + i || !point.PreviousHash.Span.SequenceEqual(previous.Span) ||
                point.HeadHash.Length != 32 || point.BusinessDigest.Length != 32)
                throw new InvalidDataException("Checkpoint chain is missing, duplicated or out of order.");
            previous = point.HeadHash;
        }
        if (Count + page.Checkpoints.Count == _summary.CheckpointCount &&
            (!previous.Span.SequenceEqual(_summary.HeadHash.Span) ||
             !page.Checkpoints[^1].BusinessDigest.Span.SequenceEqual(_summary.BusinessDigest.Span)))
            throw new InvalidDataException("History page does not end at the pinned head and digest.");
        _points.AddRange(page.Checkpoints.Select(p => new RecoveryHistoryCheckpoint(p.Index, p.PreviousHash, p.HeadHash, p.BusinessDigest)));
    }
}
