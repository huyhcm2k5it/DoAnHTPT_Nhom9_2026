namespace De6.Contracts;

public static class HoldPolicy
{
    public const int DurationSeconds = 60;
    public static TimeSpan Duration => TimeSpan.FromSeconds(DurationSeconds);
}

/// <summary>Trusted in-process command built from a persisted, stable hold. Never accepted from the client wire.</summary>
public sealed record InternalExpiryCommand(Guid DatasetId, Guid RequestId, string OwnerId, int TripId, int SeatNo,
    Guid ReservationId, DateTime ExpectedExpiresAtUtc)
{
    public AuthenticatedCommand ToCommand()
    {
        var command = new CommandData(BookingAction.Expire, TripId, SeatNo, ReservationId)
            { ExpectedExpiresAtUtc = ExpectedExpiresAtUtc };
        return new(new(DatasetId, RequestId, OwnerId, BookingCanonical.CommandHash(DatasetId, OwnerId, command), command));
    }
}
