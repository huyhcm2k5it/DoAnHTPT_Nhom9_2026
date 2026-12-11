using System.Text.Json;
using De6.Client.Sdk;
using De6.Contracts;

namespace De6.Demo;

public static class DemoEvidence
{
    // Contract permits 128 characters. Bind the receipt bytes independently of local path length.
    public static string FenceReference(string path) => "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
    // SQL canonical bytes use D-form GUIDs; wire v1 uses N-form. Compare the typed contract, not spelling.
    public static bool SameBusinessResult(JsonElement left, JsonElement right) =>
        CanonicalProtocol.DeserializeBusinessResult(JsonSerializer.SerializeToUtf8Bytes(left)) ==
        CanonicalProtocol.DeserializeBusinessResult(JsonSerializer.SerializeToUtf8Bytes(right));

    public static void RequireDuplicateReplies(IEnumerable<JsonElement> replies, JsonElement durable)
    {
        if (durable.GetProperty("status").GetString() != "FINAL")
            throw new DemoAssertionException("Duplicate lookup did not reach FINAL.");
        foreach (var reply in replies)
        {
            var status = reply.GetProperty("status").GetString();
            if (status == "UNKNOWN") continue;
            if (status != "FINAL" || !SameBusinessResult(reply.GetProperty("result"), durable.GetProperty("result")))
                throw new DemoAssertionException("Duplicate FINAL replies differ from the durable result.");
        }
    }

    public static StableSnapshot ParseSeats(JsonElement reply) => ReadModelCodec.ParseSeats(JsonSerializer.SerializeToUtf8Bytes(reply));

    public static void RequireSameSeats(JsonElement baseline, JsonElement reply)
    {
        var expected = ParseSeats(baseline);
        RequireSeats(expected, reply);
    }

    public static void RequireHeldSeats(JsonElement baseline, JsonElement reply, JsonElement result, string owner)
    {
        var original = ParseSeats(baseline);
        var business = CanonicalProtocol.DeserializeBusinessResult(JsonSerializer.SerializeToUtf8Bytes(result));
        if (business.Code != "OK_HELD" || business.ReservationId is null || business.TicketId is not null || business.TripId != 1)
            throw new DemoAssertionException("Expected the original successful HOLD result.");
        long index = original.AppliedIndex + 1;
        var seats = original.Seats.Select(s => s.SeatNo == business.SeatNo ?
            new SeatView(business.TripId, business.SeatNo, SeatStatus.Held, business.ReservationId, owner, index) : s).ToArray();
        RequireSeats(original with { AppliedIndex = index, Seats = seats }, reply);
    }

    public static void RequireExpiredSeats(JsonElement baseline, JsonElement reply, JsonElement originalResult, long expiryIndex)
    {
        var original = ParseSeats(baseline);
        var business = CanonicalProtocol.DeserializeBusinessResult(JsonSerializer.SerializeToUtf8Bytes(originalResult));
        if (business.Code != ResultCodes.OkHeld || business.ReservationId is null || business.TicketId is not null ||
            business.TripId != 1 || expiryIndex != original.AppliedIndex + 2)
            throw new DemoAssertionException("Expected one original HOLD followed by its own expiry.");
        var seats = original.Seats.Select(s => s.SeatNo == business.SeatNo
            ? new SeatView(business.TripId, business.SeatNo, SeatStatus.Available, null, null, expiryIndex) : s).ToArray();
        RequireSeats(original with { AppliedIndex = expiryIndex, Seats = seats }, reply);
    }

    // These scenarios submit one HOLD only. TTL may add exactly its own internal
    // EXPIRE, never an arbitrary valid public command or a mutation under its ID.
    public static BookingEvent? RequireSingleHoldWithOptionalExpiry(JsonElement sql, Guid dataset, Guid requestId)
    {
        var events = sql.GetProperty("events").EnumerateArray().ToArray();
        var results = sql.GetProperty("results").EnumerateArray().ToArray();
        if (events.Length is < 1 or > 2 || results.Length != events.Length ||
            events.Count(e => e.GetProperty("RequestId").GetGuid() == requestId) != 1 ||
            results.Select(r => r.GetProperty("RequestId").GetGuid()).Distinct().Count() != results.Length ||
            !sql.GetProperty("audit").GetProperty("matchesHistory").GetBoolean())
            throw new DemoAssertionException("Duplicate/missing command or invalid SQL history.");
        BookingEvent Decode(JsonElement entry)
        {
            try
            {
                var result = results.Single(r => r.GetProperty("RequestId").GetGuid() == entry.GetProperty("RequestId").GetGuid() &&
                    r.GetProperty("LogIndex").GetInt64() == entry.GetProperty("LogIndex").GetInt64());
                return BookingEventCodec.Decode(new(dataset, entry.GetProperty("LogIndex").GetInt64(),
                    entry.GetProperty("Epoch").GetInt64(), entry.GetProperty("WriterId").GetInt32(),
                    entry.GetProperty("EventId").GetGuid(), Convert.FromBase64String(entry.GetProperty("PayloadBytes").GetString()!),
                    Convert.FromHexString(entry.GetProperty("EventHash").GetString()!),
                    Convert.FromBase64String(result.GetProperty("ResultPayloadBytes").GetString()!)));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or FormatException or KeyNotFoundException)
            { throw new DemoAssertionException("Invalid event/result bytes in SQL evidence."); }
        }
        var hold = Decode(events.Single(e => e.GetProperty("RequestId").GetGuid() == requestId));
        if (hold.LogIndex != 1 || hold.CommandData.Action != BookingAction.Hold || hold.Result.Code != ResultCodes.OkHeld ||
            hold.Decision.ReservationAfter is not { } reservation || hold.Result.ReservationId != reservation.ReservationId)
            throw new DemoAssertionException("The scenario's original request is not its one successful HOLD.");
        if (events.Length == 1) return null;
        var expired = Decode(events.Single(e => e.GetProperty("RequestId").GetGuid() != requestId));
        if (expired.LogIndex != hold.LogIndex + 1 || expired.ProtocolVersion != 2 || expired.Origin != "SYSTEM" ||
            expired.CommandData.Action != BookingAction.Expire || expired.Decision.Kind != DecisionKind.HoldExpired ||
            expired.RequestId != reservation.ExpiryRequestId || expired.OwnerId != hold.OwnerId ||
            expired.CommandData.ReservationId != reservation.ReservationId ||
            expired.CommandData.TripId != reservation.TripId || expired.CommandData.SeatNo != reservation.SeatNo ||
            expired.CommandData.ExpectedExpiresAtUtc != reservation.ExpiresAtUtc ||
            expired.DecisionUtc is null || reservation.ExpiresAtUtc is null || expired.DecisionUtc.Value < reservation.ExpiresAtUtc.Value ||
            expired.Result.Code != ResultCodes.OkExpired || expired.Result.ReservationId != reservation.ReservationId ||
            expired.Result.TicketId is not null || expired.Decision.ReservationAfter?.Status != ReservationStatus.Expired)
            throw new DemoAssertionException("Only the original hold's exact SYSTEM expiry may extend this scenario.");
        return expired;
    }

    private static void RequireSeats(StableSnapshot expected, JsonElement reply)
    {
        try
        {
            var actual = ParseSeats(reply);
            if (reply.GetProperty("status").GetString() != "FINAL" || actual.DatasetId != expected.DatasetId || actual.Epoch != expected.Epoch ||
                actual.AppliedIndex != expected.AppliedIndex || !actual.Seats.SequenceEqual(expected.Seats.OrderBy(s => s.SeatNo)))
                throw new DemoAssertionException("Seat projection differs from its published snapshot (status, owner, reservation or version).");
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException or OverflowException)
        { throw new DemoAssertionException("Malformed or inconsistent seat snapshot: " + e.Message); }
    }

    public static void RequireReadObserved(JsonElement status, Guid correlation)
    {
        if (correlation == Guid.Empty || !status.GetProperty("events").EnumerateArray().Any(e =>
            e.GetProperty("category").GetString() == "demo_observation" &&
            e.GetProperty("point").GetString() == "ReadSeats" && e.GetProperty("correlationId").GetGuid() == correlation))
            throw new InvalidOperationException("GET_SEATS did not reach the Host; a transport timeout is not proof that unstable reads are blocked.");
    }
}
