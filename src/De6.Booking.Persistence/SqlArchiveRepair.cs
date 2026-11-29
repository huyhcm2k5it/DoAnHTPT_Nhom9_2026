using System.Security.Cryptography;
using System.Text.Json;
using De6.Contracts;

namespace De6.Booking.Persistence;

public sealed partial class SqlBookingStore
{
    public async Task<ArchiveRepairReceipt> ArchiveAndResetForRepairAsync(ArchiveRepairPlan plan,
        string archivePath, CancellationToken token = default)
    {
        if (plan.RunId == Guid.Empty || plan.DatasetId != options.DatasetId || plan.NodeId != options.NodeId ||
            plan.ObservedIndex < 0 || plan.ObservedHeadHash.Length != 32 || plan.ObservedBusinessDigest.Length != 32 ||
            string.IsNullOrWhiteSpace(plan.OperatorId) || string.IsNullOrWhiteSpace(plan.Reason))
            throw new ArgumentException("A complete explicit RepairPlan is required.", nameof(plan));
        var progress = gate as IArchiveRepairProgress
            ?? throw new InvalidOperationException("Repair requires a control gate supporting archived reset.");
        using var lease = gate.EnterMaintenance(plan.ObservedIndex);
        var receipt = await Transaction(async (c, t, node) =>
        {
            Require(node.Index == plan.ObservedIndex && node.Hash.AsSpan().SequenceEqual(plan.ObservedHeadHash.Span),
                StoreRejection.IndexMismatch);
            var audit = await Audit(c, t, node);
            Require(audit.MatchesHistory && audit.BusinessDigest.Span.SequenceEqual(plan.ObservedBusinessDigest.Span),
                StoreRejection.InvariantViolation);
            var active = await SqlSupport.Scalar(c, t, "SELECT TOP(1) RunId FROM dbo.RecoveryManifest WHERE IsActive=1", CancellationToken.None);
            Require(active is null or DBNull, StoreRejection.NotReady);
            var tables = new Dictionary<string, JsonElement>();
            foreach (var (table, order) in new[] { ("NodeState", "RowId"), ("Trips", "TripId"), ("Seats", "SeatNo"),
                ("Reservations", "ReservationId"), ("Tickets", "TicketId"), ("OperationLog", "LogIndex"),
                ("RequestResults", "LogIndex"), ("RecoveryManifest", "RunId") })
            {
                // Table/column names are fixed above; operator input is never interpolated into SQL.
                string json = Convert.ToString(await SqlSupport.Scalar(c, t,
                    $"SELECT (SELECT * FROM dbo.[{table}] ORDER BY [{order}] FOR JSON PATH, INCLUDE_NULL_VALUES)", CancellationToken.None))!;
                long rowCount = Convert.ToInt64(await SqlSupport.Scalar(c, t,
                    $"SELECT COUNT_BIG(*) FROM dbo.[{table}]", CancellationToken.None));
                if (string.IsNullOrWhiteSpace(json) && rowCount == 0) json = "[]";
                using var document = JsonDocument.Parse(json);
                Require(document.RootElement.GetArrayLength() == rowCount, StoreRejection.InvariantViolation);
                tables.Add(table, document.RootElement.Clone());
            }
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new { format = "DE6-ARCHIVE-1", plan, schemaVersion = node.SchemaVersion, tables });
            string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (File.Exists(archivePath))
            {
                byte[] existing = await File.ReadAllBytesAsync(archivePath, CancellationToken.None);
                Require(existing.AsSpan().SequenceEqual(bytes), StoreRejection.InvariantViolation);
            }
            else
            {
                await using var file = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await file.WriteAsync(bytes, CancellationToken.None);
                await file.FlushAsync(CancellationToken.None);
                file.Flush(flushToDisk: true);
            }
            byte[] readback = await File.ReadAllBytesAsync(archivePath, CancellationToken.None);
            Require(CryptographicOperations.FixedTimeEquals(SHA256.HashData(readback), SHA256.HashData(bytes)),
                StoreRejection.InvariantViolation);
            // The durable archive was read back before modifying any authoritative row.
            // Keep DatasetId, NodeId, schema and accepted authority. Only this explicit repair rewinds the log.
            await SqlSupport.Execute(c, t,
                "DELETE dbo.Tickets; UPDATE dbo.Seats SET Status='AVAILABLE',CurrentReservationId=NULL,CurrentOwnerId=NULL,VersionIndex=0; DELETE dbo.Reservations; DELETE dbo.RequestResults; DELETE dbo.OperationLog; UPDATE dbo.NodeState SET LastAppliedIndex=0,HeadHash=@seed WHERE RowId=1;",
                CancellationToken.None, ("@seed", SeedHash()));
            var repaired = await Audit(c, t, node with { Index = 0, Hash = SeedHash() });
            Require(repaired.MatchesHistory, StoreRejection.InvariantViolation);
            return (new ArchiveRepairReceipt(plan.RunId, options.NodeId, archivePath, hash), (PersistedEvent?)null);
        }, null, token);
        try { progress.RecordArchivedReset(plan.RunId, plan.ObservedIndex); }
        catch { gate.Block("REPAIR_CONTROL_CURSOR_UNCERTAIN"); throw; }
        return receipt;
    }
}
