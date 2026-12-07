using System.Text.Json;

namespace De6.Demo;

/// <summary>Bounded retries for a read-only status request whose own deadline expired.</summary>
internal static class DemoStatusObservation
{
    internal static async Task<JsonElement> ReadAsync(Func<CancellationToken, Task<JsonElement>> read,
        CancellationToken cancellation = default)
    {
        for (int attempt = 0; ; attempt++)
        {
            cancellation.ThrowIfCancellationRequested();
            try { return await read(cancellation).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && attempt < 2)
            {
                // Status uses a two-second request deadline. Never repeat a mutation,
                // retry certificate/protocol rejection, or swallow caller cancellation.
                await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), cancellation).ConfigureAwait(false);
            }
        }
    }
}
