using Microsoft.Data.SqlClient;

namespace De6.Booking.Persistence;

public sealed record SqlStartupProbeRetry(int Attempt, int MaximumAttempts, int SqlErrorNumber, int DelayMilliseconds);

public sealed class SqlStartupProbeException : InvalidOperationException
{
    public string Code { get; }
    public int Attempts { get; }
    public int? SqlErrorNumber { get; }

    internal SqlStartupProbeException(string code, int attempts, int? sqlErrorNumber, Exception? inner)
        : base($"{code}: read-only SQL startup probe did not complete after {attempts} attempt(s). " +
            "Node remains closed; inspect SQL availability and the local startup log.", inner)
    { Code = code; Attempts = attempts; SqlErrorNumber = sqlErrorNumber; }
}

// This policy is deliberately used only by the SELECT-only startup probe, never a write transaction.
internal static class SqlStartupProbe
{
    internal const int MaximumAttempts = 3;
    internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(60);

    internal static SqlStoreOptions ForReadOnlyStartup(SqlStoreOptions options)
    {
        // Pool login failures can be cached for five seconds. Each bounded retry must actually
        // make a fresh attempt, and driver retries must not multiply this policy's attempt count.
        var builder = new SqlConnectionStringBuilder(options.ConnectionString) { Pooling = false, ConnectRetryCount = 0 };
        return options with { ConnectionString = builder.ConnectionString };
    }

    internal static bool IsTransientSqlError(int number) => number is
        -2 or // SQL connect/command timeout
        1205 or // A read-only probe was selected as deadlock victim.
        64 or 233 or 10053 or 10054 or 10060; // Interrupted/reset/timed-out connection.

    private static int? TransientNumber(Exception exception) =>
        exception is SqlException sql && IsTransientSqlError(sql.Number) ? sql.Number : null;

    internal static async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> probe,
        CancellationToken cancellation, Action<SqlStartupProbeRetry>? diagnostic = null,
        Func<Exception, int?>? transientNumber = null,
        Func<int, CancellationToken, Task>? delay = null, TimeSpan? budget = null)
    {
        cancellation.ThrowIfCancellationRequested();
        transientNumber ??= TransientNumber;
        delay ??= (milliseconds, token) => Task.Delay(milliseconds, token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(budget ?? Budget);
        int attempts = 0;
        int? lastSqlError = null;
        try
        {
            for (int attempt = 1; attempt <= MaximumAttempts; attempt++)
            {
                deadline.Token.ThrowIfCancellationRequested();
                attempts = attempt;
                try
                {
                    var result = await probe(deadline.Token).ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                    return result;
                }
                catch (Exception exception) when (!deadline.IsCancellationRequested && transientNumber(exception) is not null)
                {
                    lastSqlError = transientNumber(exception);
                    if (attempt == MaximumAttempts)
                        throw new SqlStartupProbeException("SQL_STARTUP_RETRIES_EXHAUSTED", attempts, lastSqlError, exception);
                    int milliseconds = 500 * attempt;
                    // A broken log sink must not change the startup decision. Cancellation is
                    // still observed by the backoff token and before admitting the next probe.
                    try { diagnostic?.Invoke(new(attempt, MaximumAttempts, lastSqlError!.Value, milliseconds)); }
                    catch (Exception) { }
                    await delay(milliseconds, deadline.Token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellation);
        }
        catch (Exception exception) when (deadline.IsCancellationRequested)
        {
            throw new SqlStartupProbeException("SQL_STARTUP_DEADLINE_EXCEEDED", attempts, lastSqlError, exception);
        }
        throw new InvalidOperationException("SQL startup probe exhausted its bounded policy unexpectedly.");
    }
}
