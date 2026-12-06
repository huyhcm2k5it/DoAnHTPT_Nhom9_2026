using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace De6.Demo;

public sealed record DemoRecoveryOperation(string Key, string Request, string RequestHash, Guid RunId, string Kind);

/// <summary>Durable progress per recovery request; retry never replaces a pending run or repeats a completed substep.</summary>
public sealed class DemoRecoveryJournal(string directory)
{
    private string PendingPath => Path.Combine(directory, "pending.json");
    public DemoRecoveryOperation? Pending
    {
        get
        {
            if (!File.Exists(PendingPath)) return null;
            var operation = DemoJson.Read<DemoRecoveryOperation>(PendingPath);
            Validate(operation); return operation;
        }
    }
    public DemoRecoveryOperation Prepare(string key, Func<object> create)
    {
        if (!Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{1,64}\z")) throw new ArgumentException("Invalid recovery key.");
        string path = Path.GetFullPath(Path.Combine(directory, key + ".json"));
        if (File.Exists(CompletedPath(key)))
        {
            var finished = DemoJson.Read<DemoRecoveryOperation>(CompletedPath(key)); Validate(finished);
            if (Pending is { } completedPending && completedPending == finished) File.Delete(PendingPath);
            return finished;
        }
        var pending = Pending;
        if (pending is not null)
        {
            if (pending.Key != key) throw new InvalidOperationException("Resume pending recovery " + pending.Key + " before starting another request.");
            return pending;
        }
        if (!File.Exists(path)) DemoJson.Save(path, create());
        var request = DemoJson.Read<JsonElement>(path);
        var operation = new DemoRecoveryOperation(key, path, Hash(path), request.GetProperty("runId").GetGuid(), request.GetProperty("kind").GetString()!);
        Validate(operation); DemoJson.Save(PendingPath, operation); return operation;
    }
    public bool IsCompleted(DemoRecoveryOperation operation)
    {
        Validate(operation);
        if (!File.Exists(CompletedPath(operation.Key))) return false;
        var stored = DemoJson.Read<DemoRecoveryOperation>(CompletedPath(operation.Key)); Validate(stored);
        if (stored != operation) throw new InvalidDataException("Completed recovery identity changed.");
        return true;
    }
    public void Complete(DemoRecoveryOperation operation)
    {
        Validate(operation);
        if (Pending is not { } pending || pending != operation) throw new InvalidOperationException("Pending recovery differs; keep both requests closed.");
        DemoJson.Save(CompletedPath(operation.Key), operation);
        File.Delete(PendingPath);
    }
    public void ClearExpectedRejection()
    {
        var pending = Pending;
        if (pending is null) return;
        if (pending.Kind != "Promotion" || File.Exists(pending.Request + ".checkpoint.json"))
            throw new InvalidOperationException("Only a rejected, unplanned promotion may be cleared.");
        File.Delete(PendingPath);
    }
    private string CompletedPath(string key) => Path.Combine(directory, "completed", key + ".json");
    private void Validate(DemoRecoveryOperation operation)
    {
        if (operation is null || !Regex.IsMatch(operation.Key ?? "", @"\A[A-Za-z0-9_-]{1,64}\z") || operation.RunId == Guid.Empty ||
            operation.Kind is not ("Bootstrap" or "Promotion" or "Rejoin") ||
            !string.Equals(Path.GetFullPath(operation.Request), Path.GetFullPath(Path.Combine(directory, operation.Key + ".json")), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(operation.Request) || Hash(operation.Request) != operation.RequestHash)
            throw new InvalidDataException("Recovery request changed; preserve its original RunId and checkpoint.");
        var request = DemoJson.Read<JsonElement>(operation.Request);
        if (request.GetProperty("runId").GetGuid() != operation.RunId || request.GetProperty("kind").GetString() != operation.Kind)
            throw new InvalidDataException("Recovery identity differs from journal.");
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
