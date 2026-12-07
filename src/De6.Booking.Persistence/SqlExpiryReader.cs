using De6.Contracts;

namespace De6.Booking.Persistence;

public sealed partial class SqlBookingStore
{
    /// <summary>Stable primary snapshot only; a scan does not release seats or record command results.</summary>
    public async Task<IReadOnlyList<InternalExpiryCommand>> ReadDueExpiriesAsync(long expectedIndex, DateTime utcNow,
        CancellationToken cancellation = default)
    {
        if (utcNow.Kind != DateTimeKind.Utc) throw new ArgumentException("Expiry scan time must be UTC.", nameof(utcNow));
        cancellation.ThrowIfCancellationRequested();
        using var lease = gate.EnterSnapshot(expectedIndex);
        return await Transaction(async (connection, transaction, node) =>
        {
            RequireSnapshot(node, expectedIndex);
            using var query = SqlSupport.Command(connection, transaction,
                "SELECT r.ExpiryRequestId,r.OwnerId,r.TripId,r.SeatNo,r.ReservationId,r.ExpiresAtUtc " +
                "FROM dbo.Reservations r JOIN dbo.Seats s ON s.TripId=r.TripId AND s.SeatNo=r.SeatNo " +
                "AND s.CurrentReservationId=r.ReservationId AND s.CurrentOwnerId=r.OwnerId " +
                "WHERE r.Status='HELD' AND s.Status='HELD' AND r.ExpiresAtUtc<=@now AND r.ExpiryRequestId IS NOT NULL " +
                "ORDER BY r.ExpiresAtUtc,r.SeatNo", ("@now", utcNow));
            await using var reader = await query.ExecuteReaderAsync();
            var rows = new List<InternalExpiryCommand>();
            while (await reader.ReadAsync()) rows.Add(new(options.DatasetId, reader.GetGuid(0), reader.GetString(1),
                reader.GetInt32(2), reader.GetInt32(3), reader.GetGuid(4), DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc)));
            Require(rows.Count <= 10, StoreRejection.InvariantViolation);
            return ((IReadOnlyList<InternalExpiryCommand>)rows, (PersistedEvent?)null);
        }, null, cancellation);
    }
}
