using De6.Contracts;

namespace De6.Booking.Domain;

/// <summary>
/// The counter rules plus a 60-second hold. No I/O or clock reads: SQL supplies the decision
/// time after locking/reading state; replicas validate the recorded time instead of their clock.
/// </summary>
public sealed class ExpiringBookingDecisionEngine : ITimeAwareBookingDecisionEngine
{
    public StorageDecision Decide(CommandIdentity command, BookingState state, long nextIndex, DateTime utcNow)
    {
        if (utcNow.Kind != DateTimeKind.Utc) throw new ArgumentException("Decision time must be UTC.", nameof(utcNow));
        var requested = state.RequestedReservation;
        if (command.Command.Action == BookingAction.Expire)
            return Expire(command, state, nextIndex, utcNow);

        bool mine = requested is not null && requested.OwnerId == command.OwnerId &&
            requested.TripId == command.Command.TripId && requested.SeatNo == command.Command.SeatNo;
        if (mine && requested!.Status == ReservationStatus.Expired)
            return NoChange(ResultCodes.ReservationExpired, command.Command.SeatNo);
        if (mine && requested!.Status == ReservationStatus.Held)
        {
            RequireHeldBinding(state, requested);
            if (command.Command.Action == BookingAction.Confirm && requested.ExpiresAtUtc is { } deadline && utcNow >= deadline)
                return NoChange(ResultCodes.ReservationExpired, command.Command.SeatNo);
        }

        var old = requested is { } r ? new ReservationRecord(r.ReservationId, r.TripId, r.SeatNo,
            r.OwnerId, r.Status, r.CreatedUtc, r.UpdatedIndex) : null;
        var existingTicket = state.ExistingTicket is { } t ? new TicketRecord(t.TicketId, t.TripId,
            t.SeatNo, t.ReservationId, t.OwnerId, t.SoldUtc, t.CreatedIndex) : null;
        var decision = BookingDecisionEngine.Decide(command.Command, command.OwnerId, state.Seat,
            old, existingTicket, nextIndex, epoch: 0, writerId: 0, utcNow: utcNow);
        ReservationData? after = decision.ReservationAfter is { } updated
            ? new(updated.ReservationId, updated.TripId, updated.SeatNo, updated.OwnerId,
                updated.Status, updated.CreatedUtc, updated.UpdatedIndex) : null;
        if (after is not null)
        {
            if (decision.Kind == DecisionKind.HeldCreated)
                after = after with { ExpiresAtUtc = utcNow + HoldPolicy.Duration, ExpiryRequestId = Guid.NewGuid() };
            else if (requested is not null)
                after = after with { ExpiresAtUtc = requested.ExpiresAtUtc, ExpiryRequestId = requested.ExpiryRequestId };
        }
        TicketData? ticket = decision.TicketCreated is { } issued ? new(issued.TicketId, issued.ReservationId,
            issued.TripId, issued.SeatNo, issued.OwnerId, issued.IssuedUtc, issued.IssuedIndex) : null;
        return new(new(decision.Kind, decision.SeatAfter, after, ticket), decision.Result);
    }

    private static StorageDecision Expire(CommandIdentity command, BookingState state, long index, DateTime utcNow)
    {
        var r = state.RequestedReservation;
        if (r is null || r.Status != ReservationStatus.Held || r.OwnerId != command.OwnerId ||
            r.ReservationId != command.Command.ReservationId || r.TripId != command.Command.TripId ||
            r.SeatNo != command.Command.SeatNo || r.ExpiryRequestId != command.RequestId ||
            r.ExpiresAtUtc is not { } deadline || deadline != command.Command.ExpectedExpiresAtUtc)
            throw new BookingCommandNotApplicableException("EXPIRY_OBSOLETE");
        RequireHeldBinding(state, r);
        if (utcNow < deadline) throw new BookingCommandNotApplicableException("EXPIRY_NOT_DUE");
        return new(new(DecisionKind.HoldExpired,
            new(1, r.SeatNo, SeatStatus.Available, null, null, index),
            r with { Status = ReservationStatus.Expired, UpdatedIndex = index }, null),
            new(ResultCodes.OkExpired, 1, r.SeatNo, r.ReservationId, null));
    }

    private static void RequireHeldBinding(BookingState state, ReservationData r)
    {
        if (state.Seat.Status != SeatStatus.Held || state.Seat.ReservationId != r.ReservationId ||
            state.Seat.OwnerId != r.OwnerId || state.Seat.TripId != r.TripId || state.Seat.SeatNo != r.SeatNo ||
            r.ExpiresAtUtc.HasValue != r.ExpiryRequestId.HasValue || r.ExpiryRequestId == Guid.Empty)
            throw new InvalidOperationException("HELD reservation, seat and expiry metadata are inconsistent.");
    }

    private static StorageDecision NoChange(string code, int seat) =>
        new(new(DecisionKind.NoChange, null, null, null), new(code, 1, seat, null, null));
}
