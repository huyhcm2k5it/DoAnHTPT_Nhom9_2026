using De6.Booking.Domain;
using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Contracts;

namespace De6.Server.Host;

/// <summary>Only an authorized stable primary submits persisted expiry identities through the normal command queue.</summary>
public sealed class HoldExpiryWorker(ClusterControl control, CommandCoordinator coordinator,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await ScanOnceAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Hold expiry scan deferred ({error.GetType().Name}); no seat is released outside the coordinator.");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(1), clock, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        }
    }

    public async Task<int> ScanOnceAsync(CancellationToken token = default)
    {
        if (!control.CanServe) return 0;
        var due = await coordinator.GetDueExpiriesAsync(clock.GetUtcNow().UtcDateTime, token).ConfigureAwait(false);
        int submitted = 0;
        foreach (var command in due)
        {
            if (!control.CanServe) break;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var reply = await coordinator.SubmitExpiryAsync(command, deadline.Token).ConfigureAwait(false);
            submitted++;
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { category = "hold_expiry", requestId = command.RequestId,
                reservationId = command.ReservationId, seatNo = command.SeatNo, status = reply.Status.ToString(), code = reply.Result?.Code ?? reply.ErrorCode }));
        }
        return submitted;
    }
}
