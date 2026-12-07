using System.Security.Authentication;
using System.Text.Json;
using De6.Demo;

internal static class StatusObservationChecks
{
    internal static async Task<int> Run()
    {
        int checks = 0, calls = 0;
        var expected = JsonSerializer.SerializeToElement(new { acceptedLeaderId = 2, epoch = 7 });
        var actual = await DemoStatusObservation.ReadAsync(_ =>
        {
            calls++;
            return calls < 3 ? Task.FromException<JsonElement>(new TaskCanceledException("probe deadline")) : Task.FromResult(expected);
        });
        Require(calls == 3 && actual.GetRawText() == expected.GetRawText(), "Timed-out observation is retried without changing the returned authority payload");
        calls = 0;
        try
        {
            await DemoStatusObservation.ReadAsync(_ => { calls++; return Task.FromException<JsonElement>(new TaskCanceledException()); });
            throw new Exception("An exhausted probe cannot fabricate status.");
        }
        catch (TaskCanceledException) { Require(calls == 3, "Repeated probe timeouts stop after exactly three attempts"); }
        calls = 0;
        using (var stop = new CancellationTokenSource())
        {
            try
            {
                await DemoStatusObservation.ReadAsync(token => { calls++; stop.Cancel(); return Task.FromCanceled<JsonElement>(token); }, stop.Token);
                throw new Exception("Caller cancellation must propagate.");
            }
            catch (OperationCanceledException) { Require(calls == 1, "Caller cancellation is never retried"); }
        }
        calls = 0;
        try
        {
            await DemoStatusObservation.ReadAsync(_ => { calls++; return Task.FromException<JsonElement>(new AuthenticationException("wrong pin")); });
            throw new Exception("TLS rejection must propagate.");
        }
        catch (AuthenticationException) { Require(calls == 1, "Certificate/authentication rejection is not retried"); }
        calls = 0;
        try
        {
            await DemoStatusObservation.ReadAsync(_ => { calls++; return Task.FromException<JsonElement>(new InvalidDataException("wrong dataset/correlation")); });
            throw new Exception("Protocol rejection must propagate.");
        }
        catch (InvalidDataException) { Require(calls == 1, "Identity/protocol rejection is not retried"); }
        using (var stopped = new CancellationTokenSource())
        {
            stopped.Cancel();calls = 0;
            try
            {
                await DemoStatusObservation.ReadAsync(_ => { calls++; return Task.FromResult(expected); }, stopped.Token);
                throw new Exception("An already cancelled caller cannot start I/O.");
            }
            catch (OperationCanceledException) { Require(calls == 0, "Pre-cancelled observation starts no request"); }
        }
        Console.WriteLine($"Status observation safeguards: {checks} passed.");
        return checks;
        void Require(bool condition, string name)
        { if (!condition) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    }
}
