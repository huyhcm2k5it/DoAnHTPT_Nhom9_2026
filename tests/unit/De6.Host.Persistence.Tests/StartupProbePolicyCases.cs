using De6.Booking.Persistence;
using Microsoft.Data.SqlClient;

internal static class StartupProbePolicyCases
{
    internal static async Task Run(HostCases suite)
    {
        await suite.Check("pre-cancelled SQL startup probe opens no connection or parses invalid connection settings", async () =>
        {
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            try { await new SqlStorageHealth().ProbeStartupAsync(new("not a connection string",Guid.NewGuid(),1),cancel.Token); }
            catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token) { return; }
            throw new Exception("Cancelled startup accessed SQL settings.");
        });
        await suite.Check("SQL startup uses a fresh unpooled connection without hidden driver retries or changing store identity", () =>
        {
            var original = new SqlStoreOptions("Server=lpc:.\\SQLEXPRESS;Database=De6_Test;Integrated Security=true;Connect Timeout=15;Pooling=true;ConnectRetryCount=1",Guid.NewGuid(),2);
            var startup = SqlStartupProbe.ForReadOnlyStartup(original);
            var a = new SqlConnectionStringBuilder(original.ConnectionString);
            var b = new SqlConnectionStringBuilder(startup.ConnectionString);
            HostCases.Require(a.Pooling && a.ConnectRetryCount == 1 && !b.Pooling && b.ConnectRetryCount == 0 &&
                a.DataSource == b.DataSource && a.InitialCatalog == b.InitialCatalog && b.IntegratedSecurity &&
                a.ConnectTimeout == b.ConnectTimeout && original.DatasetId == startup.DatasetId && original.NodeId == startup.NodeId,
                "Startup retry modified the normal store/identity or retained hidden retries/pool failure cache.");
            return Task.CompletedTask;
        });
        await suite.Check("SQL startup retry classifies transient errors without retrying schema/auth/database failures", () =>
        {
            foreach (int number in new[] { -2, 1205, 64, 233, 10053, 10054, 10060 })
                HostCases.Require(SqlStartupProbe.IsTransientSqlError(number), "Expected transient SQL error " + number);
            foreach (int number in new[] { 18456, 4060, 207, 208, 229, 547, 2627, 26 })
                HostCases.Require(!SqlStartupProbe.IsTransientSqlError(number), "Unsafe retry of SQL error " + number);
            return Task.CompletedTask;
        });
        await suite.Check("SQL startup retries a transient read-only probe with bounded backoff before success", async () =>
        {
            int calls = 0;
            var delays = new List<int>();
            var diagnostics = new List<SqlStartupProbeRetry>();
            int result = await SqlStartupProbe.ExecuteAsync<int>(_ =>
            {
                calls++;
                return calls < 3 ? Task.FromException<int>(new TransientFault()) : Task.FromResult(42);
            }, default, diagnostics.Add, Classify,
                (milliseconds, _) => { delays.Add(milliseconds); return Task.CompletedTask; });
            HostCases.Require(result == 42 && calls == 3 && delays.SequenceEqual(new[] { 500, 1000 }) &&
                diagnostics.Count == 2 && diagnostics.All(d => d.SqlErrorNumber == -2 && d.MaximumAttempts == 3),
                "Startup retry lost bounds/backoff/diagnostic metadata.");
        });
        await suite.Check("SQL startup stops after exactly three transient failures", async () =>
        {
            int calls = 0;
            try
            {
                await SqlStartupProbe.ExecuteAsync<int>(_ => { calls++; throw new TransientFault(); },
                    default, transientNumber: Classify, delay: (_, _) => Task.CompletedTask);
            }
            catch (SqlStartupProbeException e) when (e.Code == "SQL_STARTUP_RETRIES_EXHAUSTED")
            {
                HostCases.Require(calls == 3 && e.Attempts == 3 && e.SqlErrorNumber == -2, "Retry exhaustion lost evidence.");
                return;
            }
            throw new Exception("Unbounded retry or false success.");
        });
        await suite.Check("SQL startup retry remains correct when its diagnostic sink fails", async () =>
        {
            int calls = 0;
            int result = await SqlStartupProbe.ExecuteAsync<int>(_ => ++calls < 2
                ? Task.FromException<int>(new TransientFault()) : Task.FromResult(42), default,
                _ => throw new IOException("test-only log sink failure"), Classify,
                (_, _) => Task.CompletedTask);
            HostCases.Require(calls == 2 && result == 42, "Diagnostic exception changed retry outcome.");
        });
        await suite.Check("SQL startup rejects validation failure immediately without backoff", async () =>
        {
            int calls = 0, delays = 0;
            var original = new InvalidDataException("DatasetId mismatch");
            try
            {
                await SqlStartupProbe.ExecuteAsync<int>(_ => { calls++; throw original; }, default,
                    transientNumber: Classify, delay: (_, _) => { delays++; return Task.CompletedTask; });
            }
            catch (InvalidDataException e) when (ReferenceEquals(e, original))
            {
                HostCases.Require(calls == 1 && delays == 0, "Validation failure was retried.");
                return;
            }
            throw new Exception("Validation failure was swallowed.");
        });
        await suite.Check("SQL startup caller cancellation wins over a late transient error", async () =>
        {
            using var cancel = new CancellationTokenSource();
            int calls = 0, delays = 0;
            try
            {
                await SqlStartupProbe.ExecuteAsync<int>(_ => { calls++; cancel.Cancel(); throw new TransientFault(); },
                    cancel.Token, transientNumber: Classify, delay: (_, _) => { delays++; return Task.CompletedTask; });
            }
            catch (OperationCanceledException e) when (e.CancellationToken == cancel.Token)
            {
                HostCases.Require(calls == 1 && delays == 0, "Cancellation still retried/backed off.");
                return;
            }
            throw new Exception("Caller cancellation was not preserved.");
        });
        await suite.Check("SQL startup deadline interrupts a stalled probe", async () =>
        {
            int calls = 0;
            try
            {
                await SqlStartupProbe.ExecuteAsync<int>(async token =>
                { calls++; await Task.Delay(Timeout.Infinite, token); return 1; }, default,
                    budget: TimeSpan.FromMilliseconds(50));
            }
            catch (SqlStartupProbeException e) when (e.Code == "SQL_STARTUP_DEADLINE_EXCEEDED")
            {
                HostCases.Require(calls == 1 && e.Attempts == 1, "Deadline started another attempt.");
                return;
            }
            throw new Exception("Stalled probe ignored deadline.");
        });
        await suite.Check("SQL startup never publishes a probe result completed after its deadline", async () =>
        {
            try
            {
                await SqlStartupProbe.ExecuteAsync<int>(async _ => { await Task.Delay(100); return 42; }, default,
                    budget: TimeSpan.FromMilliseconds(30));
            }
            catch (SqlStartupProbeException e) when (e.Code == "SQL_STARTUP_DEADLINE_EXCEEDED") { return; }
            throw new Exception("Late result was published after deadline.");
        });
        await suite.Check("SQL startup cancellation interrupts backoff before another attempt", async () =>
        {
            using var cancel = new CancellationTokenSource();
            int calls = 0;
            try
            {
                await SqlStartupProbe.ExecuteAsync<int>(_ => { calls++; throw new TransientFault(); }, cancel.Token,
                    transientNumber: Classify, delay: (_, token) => { cancel.Cancel(); return Task.Delay(Timeout.Infinite, token); });
            }
            catch (OperationCanceledException)
            {
                HostCases.Require(calls == 1, "Backoff cancellation started another attempt.");
                return;
            }
            throw new Exception("Backoff ignored cancellation.");
        });
    }
    private static int? Classify(Exception exception) => exception is TransientFault ? -2 : null;
    private sealed class TransientFault : Exception { }
}
