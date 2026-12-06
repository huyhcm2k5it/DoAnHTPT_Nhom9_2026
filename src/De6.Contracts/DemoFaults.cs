using System.Text.Json;

namespace De6.Contracts;

/// <summary>Explicitly enabled test boundaries. Normal processes have no rules or control endpoint.</summary>
public static class DemoFaults
{
    public sealed record Rule(Guid RunId, string Point, Guid? RequestId = null, int? PeerId = null, string Mode = "Drop");
    private sealed class Active(Rule rule)
    {
        public Rule Rule { get; } = rule;
        public DateTimeOffset Expires { get; set; } = DateTimeOffset.UtcNow.AddSeconds(60);
        public long Hits;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private static readonly object Sync = new();
    private static readonly List<Active> Rules = [];
    private static readonly Queue<object> Events = new();
    private static readonly HashSet<string> Points = ["BeforeReplication", "Append", "Ack", "BeforeFinalResponse", "Heartbeat", "AfterRecoveryStage"];
    public static bool Enabled { get; private set; }
    public static void Configure(Guid datasetId)
    {
        var path = Environment.GetEnvironmentVariable("DE6_DEMO_PROFILE");
        if (string.IsNullOrWhiteSpace(path)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        if (doc.RootElement.GetProperty("datasetId").GetGuid() != datasetId ||
            !doc.RootElement.GetProperty("enableFaults").GetBoolean())
            throw new InvalidDataException("Demo profile does not authorize this dataset.");
        Enabled = true;
    }
    public static JsonElement Control(JsonElement payload)
    {
        if (!Enabled) throw new UnauthorizedAccessException("Demo control is disabled.");
        var run = payload.GetProperty("runId").GetGuid();
        if (run == Guid.Empty) throw new ArgumentException("RunId required.");
        lock (Sync)
        {
            Expire();
            var action = payload.GetProperty("type").GetString();
            if (action == "ADMIN_DEMO_ARM")
            {
                var rule = payload.GetProperty("rule").Deserialize<Rule>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
                if (rule.RunId != run || !Points.Contains(rule.Point) || rule.Mode is not ("Drop" or "Pause") ||
                    rule.Point is "BeforeReplication" or "AfterRecoveryStage" && rule.Mode != "Pause" ||
                    rule.Point is "Append" or "Ack" or "Heartbeat" && rule.Mode != "Drop" ||
                    rule.PeerId is < 1 or > 3 || rule.RequestId == Guid.Empty)
                    throw new ArgumentException("Invalid demo rule.");
                if (Rules.Any(r => r.Rule.RunId != run)) throw new InvalidOperationException("Another demo run owns the hooks.");
                int lease = payload.TryGetProperty("leaseSeconds", out var seconds) ? seconds.GetInt32() : 60;
                if (lease is < 1 or > 60 || Rules.Count >= 32) throw new ArgumentException("Invalid lease or too many rules.");
                if (!Rules.Any(r => r.Rule == rule)) Rules.Add(new(rule) { Expires = DateTimeOffset.UtcNow.AddSeconds(lease) });
            }
            else if (action == "ADMIN_DEMO_RELEASE")
            {
                string? point = payload.TryGetProperty("point", out var selected) ? selected.GetString() : null;
                foreach (var r in Rules.Where(r => r.Rule.RunId == run && (point is null || r.Rule.Point == point)).ToArray()) { r.Release.TrySetResult(); Rules.Remove(r); }
            }
            else if (action == "ADMIN_DEMO_RENEW")
                foreach (var r in Rules.Where(r => r.Rule.RunId == run)) r.Expires = DateTimeOffset.UtcNow.AddSeconds(60);
            else if (action != "ADMIN_DEMO_STATUS") throw new ArgumentException("Unknown demo command.");
            return JsonSerializer.SerializeToElement(new { status = "OK", rules = Rules.Select(r => new { r.Rule, r.Hits, r.Expires }).ToArray(), events = Events.ToArray() }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        }
    }
    public static async Task<bool> HitAsync(string point, Guid? requestId, int? peerId, CancellationToken token)
    {
        if (!Enabled) return false;
        Active[] matching;
        lock (Sync)
        {
            Expire();
            matching = Rules.Where(r => r.Rule.Point == point && (r.Rule.RequestId is null || r.Rule.RequestId == requestId) &&
                (r.Rule.PeerId is null || r.Rule.PeerId == peerId)).ToArray();
            foreach (var r in matching)
            {
                r.Hits++;
                var ev = new { category = "demo_hook", r.Rule.RunId, point, requestId, peerId, mode = r.Rule.Mode, utc = DateTimeOffset.UtcNow };
                Events.Enqueue(ev); while (Events.Count > 256) Events.Dequeue();
                Console.WriteLine(JsonSerializer.Serialize(ev));
            }
        }
        foreach (var r in matching.Where(r => r.Rule.Mode == "Pause"))
        {
            while (!r.Release.Task.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                lock (Sync) Expire();
                await Task.WhenAny(r.Release.Task, Task.Delay(100, token)).ConfigureAwait(false);
            }
        }
        return matching.Any(r => r.Rule.Mode == "Drop");
    }
    public static void Observe(string point, Guid correlationId)
    {
        if (!Enabled) return;
        lock (Sync)
        {
            Events.Enqueue(new { category = "demo_observation", point, correlationId, utc = DateTimeOffset.UtcNow });
            while (Events.Count > 256) Events.Dequeue();
        }
    }
    private static void Expire()
    {
        foreach (var r in Rules.Where(r => r.Expires <= DateTimeOffset.UtcNow).ToArray())
        {
            Events.Enqueue(new { category = "demo_lease_expired", r.Rule.RunId, r.Rule.Point, utc = DateTimeOffset.UtcNow });
            r.Release.TrySetResult(); Rules.Remove(r);
        }
        while (Events.Count > 256) Events.Dequeue();
    }
}
