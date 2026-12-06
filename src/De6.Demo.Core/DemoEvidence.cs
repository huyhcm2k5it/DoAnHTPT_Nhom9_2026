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
