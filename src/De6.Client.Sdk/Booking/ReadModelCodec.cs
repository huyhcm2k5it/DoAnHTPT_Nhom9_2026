using System.Text.Json;
using De6.Contracts;

namespace De6.Client.Sdk;

/// <summary>
/// Direct GET_SEATS / GET_MY_RESERVATIONS snapshots from the authoritative Host read path.
/// </summary>
public static class ReadModelCodec
{
    public static StableSnapshot ParseSeats(ReadOnlyMemory<byte> result)
    {
        using JsonDocument document = JsonDocument.Parse(result);
        JsonElement root = document.RootElement;
        Guid datasetId = Guid.Parse(root.GetProperty("datasetId").GetString()!);
        long epoch = root.GetProperty("epoch").GetInt64();
        long applied = root.GetProperty("appliedIndex").GetInt64();
        List<SeatView> seats = [];
        foreach (JsonElement item in root.GetProperty("seats").EnumerateArray())
        {
            seats.Add(new SeatView(
                item.GetProperty("tripId").GetInt32(),
                item.GetProperty("seatNo").GetInt32(),
                Enum.Parse<SeatStatus>(item.GetProperty("status").GetString()!, ignoreCase: true),
                OptionalGuid(item, "reservationId"),
                OptionalString(item, "ownerId"),
                item.GetProperty("versionIndex").GetInt64()));
        }
        if (datasetId == Guid.Empty || epoch < 1 || applied < 0 || seats.Any(s =>
            !Enum.IsDefined(s.Status) || s.VersionIndex < 0 || s.VersionIndex > applied))
            throw new InvalidDataException("Invalid seat snapshot metadata.");
        if (seats.Count != 10 || seats.Select(s => s.SeatNo).Distinct().Count() != 10 || seats.Any(s => s.TripId != 1 || s.SeatNo is < 1 or > 10))
            throw new InvalidDataException("A seat snapshot must contain exactly seats 1..10 of trip 1.");
        return new StableSnapshot(datasetId, epoch, applied, seats.OrderBy(s => s.SeatNo).ToArray());
    }

    public static ReservationsSnapshot ParseReservations(ReadOnlyMemory<byte> result)
    {
        using JsonDocument document = JsonDocument.Parse(result);
        JsonElement root = document.RootElement;
        Guid datasetId = Guid.Parse(root.GetProperty("datasetId").GetString()!);
        long epoch = root.GetProperty("epoch").GetInt64();
        long applied = root.GetProperty("appliedIndex").GetInt64();
        List<ReservationReadRow> list = [];
        foreach (JsonElement item in root.GetProperty("reservations").EnumerateArray())
        {
            list.Add(new ReservationReadRow(
                Guid.Parse(item.GetProperty("reservationId").GetString()!),
                item.GetProperty("tripId").GetInt32(),
                item.GetProperty("seatNo").GetInt32(),
                item.GetProperty("ownerId").GetString()!,
                Enum.Parse<ReservationStatus>(item.GetProperty("status").GetString()!, ignoreCase: true),
                item.GetProperty("createdUtc").GetDateTime().ToUniversalTime(),
                item.GetProperty("updatedIndex").GetInt64(),
                ReadTicketId(item), ReadExpiry(item)));
        }
        if (datasetId == Guid.Empty || epoch < 1 || applied < 0 || list.Any(r =>
            r.ReservationId == Guid.Empty || r.TripId != 1 || r.SeatNo is < 1 or > 10 ||
            !Enum.IsDefined(r.Status) || r.UpdatedIndex < 1 || r.UpdatedIndex > applied ||
            r.TicketId == Guid.Empty || r.TicketId.HasValue && r.Status != ReservationStatus.Confirmed ||
            r.ExpiresAtUtc is { } deadline && deadline != r.CreatedUtc + HoldPolicy.Duration ||
            r.Status == ReservationStatus.Expired && r.ExpiresAtUtc is null) ||
            list.Select(r => r.ReservationId).Distinct().Count() != list.Count ||
            list.Where(r => r.TicketId.HasValue).Select(r => r.TicketId).Distinct().Count() != list.Count(r => r.TicketId.HasValue))
            throw new InvalidDataException("Invalid reservation snapshot metadata.");
        return new ReservationsSnapshot(datasetId, epoch, applied, list);
    }

    public static byte[] WriteSeats(StableSnapshot snapshot)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("datasetId", snapshot.DatasetId.ToString("N"));
            writer.WriteNumber("epoch", snapshot.Epoch);
            writer.WriteNumber("appliedIndex", snapshot.AppliedIndex);
            writer.WriteStartArray("seats");
            foreach (SeatView seat in snapshot.Seats)
            {
                writer.WriteStartObject();
                writer.WriteNumber("tripId", seat.TripId);
                writer.WriteNumber("seatNo", seat.SeatNo);
                writer.WriteString("status", seat.Status.ToString().ToUpperInvariant());
                if (seat.ReservationId is { } r) writer.WriteString("reservationId", r.ToString("N")); else writer.WriteNull("reservationId");
                if (seat.OwnerId is { } o) writer.WriteString("ownerId", o); else writer.WriteNull("ownerId");
                writer.WriteNumber("versionIndex", seat.VersionIndex);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static byte[] WriteReservations(ReservationsSnapshot snapshot)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("datasetId", snapshot.DatasetId.ToString("N"));
            writer.WriteNumber("epoch", snapshot.Epoch);
            writer.WriteNumber("appliedIndex", snapshot.AppliedIndex);
            writer.WriteStartArray("reservations");
            foreach (ReservationReadRow item in snapshot.Reservations)
            {
                writer.WriteStartObject();
                writer.WriteString("reservationId", item.ReservationId.ToString("N"));
                writer.WriteNumber("tripId", item.TripId);
                writer.WriteNumber("seatNo", item.SeatNo);
                writer.WriteString("ownerId", item.OwnerId);
                writer.WriteString("status", item.Status.ToString().ToUpperInvariant());
                writer.WriteString("createdUtc", item.CreatedUtc.ToString("o"));
                writer.WriteNumber("updatedIndex", item.UpdatedIndex);
                if (item.TicketId is { } ticketId) writer.WriteString("ticketId", ticketId.ToString("N"));
                else writer.WriteNull("ticketId");
                if (item.ExpiresAtUtc is { } expiry) writer.WriteString("expiresAtUtc", expiry.ToString("O"));
                else writer.WriteNull("expiresAtUtc");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Canonical command bytes stored in the pending store and sent as the mutation payload (V12 fixture shape).</summary>
    public static byte[] WriteCanonicalCommand(CommandData command)
        => BookingCommandCodec.Write(command);

    private static Guid? OptionalGuid(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? Guid.Parse(e.GetString()!) : null;

    private static Guid? ReadTicketId(JsonElement item)
    {
        // Optional for older read responses. Never synthesize a ticket from seat or reservation identity.
        if (!item.TryGetProperty("ticketId", out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var ticketId))
            throw new InvalidDataException("Invalid reservation ticket identity.");
        return ticketId;
    }

    private static DateTime? ReadExpiry(JsonElement item)
    {
        if (!item.TryGetProperty("expiresAtUtc", out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (value.ValueKind != JsonValueKind.String || !DateTime.TryParse(value.GetString(),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var expiry) ||
            expiry.Kind != DateTimeKind.Utc) throw new InvalidDataException("Invalid reservation UTC deadline.");
        return expiry;
    }

    private static string? OptionalString(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
}
