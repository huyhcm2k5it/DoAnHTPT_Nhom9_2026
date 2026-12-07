using System.Text.Json;

namespace De6.Contracts;

/// <summary>One interpretation of mutation payloads for the server and durable client pending.</summary>
public static class BookingCommandCodec
{
    public static bool TryRead(JsonElement payload, out CommandData command, out string error)
    {
        command = default!;
        error = "INVALID_COMMAND_FIELDS";
        if (payload.ValueKind != JsonValueKind.Object) return false;
        // Duplicate fields or conflicting aliases must not have two interpretations.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in payload.EnumerateObject())
            if (!names.Add(property.Name) || property.Name is "origin" or "decisionUtc" or "expiresAtUtc" or
                "expectedExpiresAtUtc" or "expiryRequestId") return false;
        bool hasType = payload.TryGetProperty("type", out var type);
        bool hasAction = payload.TryGetProperty("action", out var action);
        if (!hasType && !hasAction || hasType && type.ValueKind != JsonValueKind.String ||
            hasAction && action.ValueKind != JsonValueKind.String) return false;
        string text = (hasType ? type : action).GetString()!.ToUpperInvariant();
        if (hasType && hasAction && !StringComparer.OrdinalIgnoreCase.Equals(type.GetString(), action.GetString())) return false;
        BookingAction? parsedAction = text switch
        {
            "HOLD" => BookingAction.Hold, "CONFIRM" => BookingAction.Confirm,
            "CANCEL" => BookingAction.Cancel, _ => null
        };
        if (parsedAction is null ||
            !payload.TryGetProperty("tripId", out var trip) || !trip.TryGetInt32Value(out int tripId) || tripId != 1 ||
            !payload.TryGetProperty("seatNo", out var seat) || !seat.TryGetInt32Value(out int seatNo) || seatNo is < 1 or > 10)
            return false;
        error = "INVALID_RESERVATION_ID";
        bool supplied = payload.TryGetProperty("reservationId", out var reservation) && reservation.ValueKind != JsonValueKind.Null;
        Guid? reservationId = null;
        if (parsedAction == BookingAction.Hold)
        {
            if (supplied) return false;
        }
        else
        {
            if (!supplied || reservation.ValueKind != JsonValueKind.String ||
                !(Guid.TryParseExact(reservation.GetString(), "N", out var id) ||
                  Guid.TryParseExact(reservation.GetString(), "D", out id)) || id == Guid.Empty) return false;
            reservationId = id;
        }
        command = new(parsedAction.Value, tripId, seatNo, reservationId);
        error = "";
        return true;
    }

    public static void ValidateBoundPayload(CommandIdentity identity, ReadOnlyMemory<byte> bytes)
    {
        if (bytes.IsEmpty) throw new InvalidDataException("Pending command is empty.");
        using var document = JsonDocument.Parse(bytes);
        if (!TryRead(document.RootElement, out var command, out var error) || command != identity.Command)
            throw new InvalidDataException($"Command payload does not match its identity ({error}).");
        if (!JsonSerializer.SerializeToUtf8Bytes(document.RootElement).AsSpan().SequenceEqual(bytes.Span))
            throw new InvalidDataException("Pending command must preserve its canonical JSON bytes.");
        if (!StringComparer.OrdinalIgnoreCase.Equals(BookingCanonical.CommandHash(identity.DatasetId, identity.OwnerId, command), identity.CommandHash))
            throw new InvalidDataException("Command payload does not match CommandHash.");
    }

    public static byte[] Write(CommandData command)
    {
        if (command.Action == BookingAction.Expire || command.ExpectedExpiresAtUtc is not null)
            throw new ArgumentException("Internal expiry cannot be written as a public pending command.", nameof(command));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("action", CanonicalProtocol.ActionToString(command.Action));
            writer.WriteNumber("tripId", command.TripId);
            writer.WriteNumber("seatNo", command.SeatNo);
            if (command.ReservationId is { } id) writer.WriteString("reservationId", id.ToString("N"));
            else writer.WriteNull("reservationId");
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static bool TryGetInt32Value(this JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}
