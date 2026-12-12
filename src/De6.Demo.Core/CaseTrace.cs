using System.Text.Json;

namespace De6.Demo;

public sealed record CaseStep(string Title, string Expected, DateTimeOffset? Time, bool Done, string[] Facts);

// A report is appended before and after each step. Group the intervening samples by
// nextStep, keeping the latest poll for each key instead of inventing packet times.
internal sealed class CaseTrace
{
    private sealed record Step(string Title, string Expected)
    {
        internal DateTimeOffset? Time;
        internal bool Done;
        internal readonly Dictionary<string, string> Facts = [];
    }
    private Step[] steps = [];
    private int index;
    private readonly HashSet<string> observed = [];
    private readonly Dictionary<string, bool> consistent = [];
    internal string Id { get; private set; } = "";
    internal CaseStep[] Steps() => steps.Select(s => new CaseStep(s.Title, s.Expected, s.Time, s.Done, s.Facts.Values.ToArray())).ToArray();

    internal void Report(JsonElement v, DateTimeOffset time)
    {
        string id = v.GetProperty("caseId").GetString()!;
        if (!DemoScenario.CaseIds.Contains(id) || (Id.Length > 0 && id != Id)) throw new InvalidDataException("Ca không hỗ trợ hoặc bị trộn.");
        Id = id;
        var definitions = v.GetProperty("steps").EnumerateArray().Select(s =>
            new Step(s.GetProperty("Title").GetString()!, s.GetProperty("Expected").GetString()!)).ToArray();
        if (steps.Length == 0) steps = definitions;
        if (steps.Length is < 1 or > 10 || !steps.Select(s => (s.Title,s.Expected)).SequenceEqual(definitions.Select(s => (s.Title,s.Expected))))
            throw new InvalidDataException("Các bước không nhất quán.");
        int next = v.GetProperty("nextStep").GetInt32();
        if (next < index || next > steps.Length) throw new InvalidDataException("Sai thứ tự bước.");
        index = next;
        var done = v.GetProperty("events").EnumerateArray().Where(e => e.GetProperty("phase").GetString() == "DONE").ToArray();
        if (done.Length != index) throw new InvalidDataException("Thiếu mốc hoàn thành.");
        for (int i = 0; i < index; i++)
        {
            if (done[i].GetProperty("message").GetString() != steps[i].Title) throw new InvalidDataException("Mốc DONE sai bước.");
            steps[i].Time = done[i].GetProperty("utc").GetDateTimeOffset();
            steps[i].Done = true;
        }
        if (index < steps.Length && v.GetProperty("verdict").GetString() is "RUNNING" or "FAIL" or "BLOCKED")
            steps[index].Time ??= time;
    }

    internal void Observe(string name, JsonElement v, DateTimeOffset time, Guid request, Guid dataset)
    {
        if (index == steps.Length) throw new InvalidDataException("Bản ghi phát sinh sau khi kết thúc ca.");
        var step = steps[index];
        string Field(string key) => v.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "—";
        string Status() => Field("status") + (v.TryGetProperty("error", out var e) ? " · " + e : "");
        if (v.ValueKind == JsonValueKind.Object)
        {
            if (v.TryGetProperty("datasetId", out var ds) && ds.GetGuid() != dataset ||
                name == "submitted-command" && v.GetProperty("RequestId").GetGuid() != request ||
                name == "sdk-recovered" && v.GetProperty("requestId").GetGuid() != request)
                throw new InvalidDataException("Bằng chứng khác bộ dữ liệu hoặc mã yêu cầu.");
        }
        consistent[name] = name switch
        {
            "conflict" or "owner-conflict" => Field("status") == "REJECTED" && Field("error") == "REQUEST_CONFLICT",
            "unstable-status" => Field("localAppliedIndex") == "1" && Field("stableIndex") == "0",
            "unknown" or "next-command" or "missing-ack-response" => Field("status") is not ("—" or "FINAL"),
            "worker-pending" => v.GetProperty("pendingSaved").GetBoolean(),
            "sdk-recovered" => v.GetProperty("isFinal").GetBoolean(),
            "final-result" => Field("status") == "FINAL",
            "fence" => v.GetProperty("fenced").GetBoolean() && Field("nodeId") == "3",
            "stale-candidate-status" => Field("localAppliedIndex") == "0" && Field("role") == "BACKUPREADY",
            "candidate-s2" => Field("electionCandidateId") == "2",
            "old-writer-alive" => Field("acceptedLeaderId") == "3",
            "after-refused-promotion" => v.GetArrayLength() == 3 &&
                v.EnumerateArray().All(s => s.GetProperty("acceptedLeaderId").GetInt32() == 3) &&
                v.EnumerateArray().Count(s => s.GetProperty("role").GetString() == "PRIMARYREADY") <= 1,
            "read-before-stable" => Field("status") is "CLUSTER_NOT_READY" or "FINAL" ||
                Field("status") == "TIMEOUT" && observed.Contains("read-reached-host"),
            "read-after-stable" => Field("status") == "FINAL",
            _ => true
        };
        string? fact = name switch
        {
            "submitted-command" => $"HOLD · {Field("owner")} · ghế {Field("seatNo")}",
            "conflict" => "Đổi ghế · " + Status(),
            "owner-conflict" => "Đổi quầy · " + Status(),
            "unknown" or "missing-ack-response" => "Phản hồi · " + Status(),
            "next-command" => "Lệnh mới · " + Status(),
            "unstable-status" or "healthy-pair" or "stale-candidate-status" or "old-writer-alive" or "final-authority-status" =>
                $"S{Field("nodeId")} · {Field("role")} · K {Field("localAppliedIndex")} · Stable {Field("stableIndex")} · Leader S{Field("acceptedLeaderId")}",
            "candidate-s2" => $"Ứng viên {Field("electionCandidateId")} · Leader S{Field("acceptedLeaderId")}",
            "fence" => "S3 đã dừng · " + (v.GetProperty("fenced").GetBoolean() ? "Có" : "Chưa xác minh"),
            "worker-pending" => "Lưu pending · " + (v.GetProperty("pendingSaved").GetBoolean() ? "Có" : "Chưa"),
            "sdk-recovered" or "final-result" when v.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object =>
                $"{r.GetProperty("code")} · {r.GetProperty("reservationId")}",
            "catchup-policy" => "S2 cần đồng bộ · " + Field("lagging"),
            "after-refused-promotion" => string.Join(" · ", v.EnumerateArray().Select(s => $"S{s.GetProperty("nodeId")} chọn S{s.GetProperty("acceptedLeaderId")}")),
            "published-baseline" or "read-before-stable" or "read-after-stable" => Status() +
                (v.TryGetProperty("seats", out var seats) ? " · ghế 01 " + seats.EnumerateArray().First(s => s.GetProperty("seatNo").GetInt32() == 1).GetProperty("status") : ""),
            "read-reached-host" => "Host đã nhận GET_SEATS",
            "hooks-s1" or "hooks-s3" => string.Join(", ",v.GetProperty("rules").EnumerateArray()
                .Where(x => x.GetProperty("hits").GetInt64() > 0).Select(x => $"{x.GetProperty("rule").GetProperty("point")} ×{x.GetProperty("hits")}")),
            _ when v.ValueKind == JsonValueKind.Object && v.TryGetProperty("audit", out var audit) =>
                $"S{Field("nodeId")} · K {audit.GetProperty("localAppliedIndex")} · {v.GetProperty("events").GetArrayLength()} sự kiện",
            _ => null
        };
        if (string.IsNullOrWhiteSpace(fact)) return;
        observed.Add(name);
        step.Time = time;
        step.Facts[name] = fact;
    }

    internal void Verify()
    {
        string[] required = Id switch
        {
            "T08" => ["conflict", "owner-conflict"],
            "T10" => ["unstable-status", "unknown", "next-command", "no-second-event-s3"],
            "T11" => ["backup-committed-s1", "missing-ack-response", "unstable-status", "ack-restored-s1"],
            "T16" => ["before-crash-s3", "fence", "candidate-s2"],
            "T17" => ["worker-pending", "sdk-recovered", "committed-before-client-crash-s3"],
            "T18" => ["stale-candidate-status", "newer-survivor-s1", "fence", "candidate-s2"],
            "T20" => ["healthy-pair"],
            "T22" => ["candidate-s2", "old-writer-alive", "after-refused-promotion"],
            "T29" => ["published-baseline", "unstable-status", "read-before-stable", "read-after-stable"],
            _ => []
        };
        if (index != steps.Length || required.Any(key => !observed.Contains(key)))
            throw new InvalidDataException($"Thiếu mốc kiểm chứng {Id}.");
        foreach (var pair in consistent)
            if (!pair.Value) throw new InvalidDataException($"{Id} · {pair.Key} không khớp kết luận PASS.");
    }
}
