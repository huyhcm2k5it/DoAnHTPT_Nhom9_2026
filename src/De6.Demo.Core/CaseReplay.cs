using System.Text.Json;
using De6.Contracts;

namespace De6.Demo;

// A read-only projection. The runner remains the sole source of the verdict.
public sealed record SqlCopy(int Node, DateTimeOffset Time, string Database, long Index, string Hash,
    string Digest, bool History, string Seat, int Events, int Results, int Holds, int Tickets,
    Guid? Reservation, string? Status, int Leader, long Epoch);
public sealed record T07Reply(string Status, string? Code, Guid? Reservation);
public sealed record CaseFrame(Guid Run, Guid Request, Guid Dataset, string Profile, string Mode, string Verdict,
    string? Error, string Hash, DateTimeOffset[] Sends, T07Reply[] Replies, T07Reply? Lookup,
    SqlCopy[] Seed, SqlCopy[] Copies, string SqlStage, string Authority, DateTimeOffset?[] Times, bool Verified, string CaseId, CaseStep[] Steps)
{
    public string DisplayId => DemoCase.FromTechnicalId(CaseId).DisplayId;
    public int Stage => CaseId != "T07" ? Steps.Count(s => s.Time.HasValue) : Array.FindLastIndex(Times, t => t.HasValue) + 1;
}

public static class CaseReplay
{
    private const int Limit = 16 * 1024 * 1024;
    public static CaseFrame Read(string path, Guid? activeRun = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = stream.Length;
        if (size > Limit) throw new InvalidDataException("Nhật ký vượt 16 MiB.");
        byte[] bytes = new byte[size];
        stream.ReadExactly(bytes);
        // A live append can be in progress. Never treat a cut-off archive as complete.
        int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        if (end != size && activeRun is null) throw new InvalidDataException("Nhật ký chưa ghi xong dòng cuối.");
        return Parse(System.Text.Encoding.UTF8.GetString(bytes, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries), activeRun);
    }

    internal static CaseFrame Parse(IEnumerable<string> lines, Guid? activeRun = null)
    {
        Guid run = default, request = default, dataset = default;
        string profile = "", mode = "", verdict = "", hash = "", authority = "";
        string? error = null;
        var trace = new CaseTrace();
        List<DateTimeOffset> sends = [];
        DateTimeOffset?[] times = new DateTimeOffset?[5];
        Dictionary<int, SqlCopy> seed = [], after = [], final = [];
        JsonElement[] replies = [];
        JsonElement? lookup = null;
        Dictionary<int, JsonElement> finalSql = [];
        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            var entry = doc.RootElement;
            var time = entry.GetProperty("utc").GetDateTimeOffset();
            var name = Text(entry, "name");
            var v = entry.GetProperty("value");
            if (name == "report")
            {
                trace.Report(v, time);
                if (run == default)
                {
                    run = v.GetProperty("runId").GetGuid();
                    request = v.GetProperty("requestId").GetGuid();
                    dataset = v.GetProperty("DatasetId").GetGuid();
                    mode = Text(v, "mode");
                    profile = Text(v, "ProfileId");
                    Require(run != default && request != default && dataset != default &&
                        (activeRun == null || activeRun == run), "Mã ca không hợp lệ.");
                    hash = BookingCanonical.CommandHash(dataset, "C", new(BookingAction.Hold, 1, 1, null));
                }
                Require(v.GetProperty("runId").GetGuid() == run && v.GetProperty("requestId").GetGuid() == request &&
                    v.GetProperty("DatasetId").GetGuid() == dataset && Text(v, "ProfileId") == profile &&
                    Text(v, "mode") == mode, "Nhật ký trộn nhiều ca.");
                verdict = Text(v, "verdict");
                error = v.GetProperty("error").GetString();
                continue;
            }
            Require(run != default, "Thiếu thông tin đầu ca.");
            trace.Observe(name, v, time, request, dataset);
            switch (name)
            {
                case "submitted-command" when trace.Id == "T07":
                    Require(sends.Count < 2 && v.GetProperty("RequestId").GetGuid() == request &&
                        Text(v, "commandHash") == hash && Text(v, "owner") == "C" &&
                        v.GetProperty("tripId").GetInt32() == 1 && v.GetProperty("seatNo").GetInt32() == 1,
                        "Lệnh HOLD lệch mã, quầy, ghế hoặc nội dung.");
                    sends.Add(time); times[1] = time;
                    break;
                case "concurrent-replies" when trace.Id == "T07":
                    Require(replies.Length == 0 && sends.Count == 2 && v.GetArrayLength() == 2, "Thiếu cặp lệnh hoặc phản hồi.");
                    replies = v.EnumerateArray().Select(r => r.Clone()).ToArray();
                    times[2] = time;
                    break;
                case "sdk-recovered":
                case "final-result":
                    if (trace.Id != "T07") { lookup = v.Clone(); break; }
                    Require(lookup is null && replies.Length == 2, "Thứ tự tra cứu không hợp lệ.");
                    lookup = v.Clone(); times[3] = time;
                    break;
                case "final-authority-status":
                    Require(v.GetProperty("datasetId").GetGuid() == dataset, "Sai bộ dữ liệu của Primary.");
                    authority = $"S{v.GetProperty("nodeId")} · {Text(v, "role")} · Log {v.GetProperty("localAppliedIndex")} · Stable {v.GetProperty("stableIndex")}";
                    break;
                default:
                    string prefix = name.Length > 3 && name[^3..^1] == "-s" ? name[..^3] : "";
                    if (prefix is not ("seed" or "one-event" or "final") || name.Length != prefix.Length + 3) break;
                    int id = v.GetProperty("nodeId").GetInt32();
                    Require(id is >= 1 and <= 3 && name == $"{prefix}-s{id}", "Sai máy trong bản ghi SQL.");
                    var copy = Copy(v, time, id, dataset, request);
                    if (prefix == "seed") { seed[id] = copy; times[0] = time; }
                    else if (prefix == "one-event") after[id] = copy;
                    else { final[id] = copy; finalSql[id] = v.Clone(); times[4] = time; }
                    break;
            }
        }
        Require(run != default, "Không có báo cáo kiểm thử.");
        var displayed = final.Count > 0 ? final : after;
        var result = lookup is { } l ? Reply(l) : null;
        if (verdict == "PASS")
        {
            Require(seed.Count == 3 && final.Count == 3 && authority.Length != 0 &&
                seed.Values.All(s => s.Index == 0 && s.Seat == "AVAILABLE" && s.Holds == 0 && s.History) &&
                final.Values.All(s => s.History && s.Leader == (trace.Id is "T16" or "T18" ? 2 : 3)) &&
                final.Values.Select(c => (c.Index, c.Hash, c.Digest)).Distinct().Count() == 1,
                "Thiếu bằng chứng hoặc ba bản SQL chưa hội tụ.");
            trace.Verify();
            if (trace.Id == "T07")
            {
                Require(replies.Length == 2 && lookup.HasValue && result is { Status: "FINAL", Code: "OK_HELD", Reservation: not null },
                    "Báo cáo ghi PASS nhưng thiếu bằng chứng T07.");
                var durable = lookup!.Value;
                DemoEvidence.RequireDuplicateReplies(replies, durable);
                Require(replies.Append(durable).All(r => Text(r, "status") == "UNKNOWN" || Text(r, "commandHash") == hash),
                    "Phản hồi lệch nội dung lệnh.");
            }
            foreach (var (id, sql) in finalSql)
            {
                if (trace.Id == "T22")
                {
                    Require(final[id] is { Index: 0, Holds: 0, Tickets: 0, Seat: "AVAILABLE" } &&
                        sql.GetProperty("events").GetArrayLength() == 0 && sql.GetProperty("results").GetArrayLength() == 0,
                        "T22 xuất hiện dữ liệu ghi.");
                    continue;
                }
                Require(lookup != null && result is { Reservation: not null, Code: "OK_HELD" }, "Thiếu kết quả giữ ghế.");
                var expiry = DemoEvidence.RequireSingleHoldWithOptionalExpiry(sql, dataset, request);
                var stored = sql.GetProperty("results").EnumerateArray().Single(r => r.GetProperty("RequestId").GetGuid() == request);
                using var payload = JsonDocument.Parse(stored.GetProperty("ResultPayloadBytes").GetBytesFromBase64());
                var c = final[id];
                Require(DemoEvidence.SameBusinessResult(payload.RootElement, lookup!.Value.GetProperty("result")) &&
                    c.Holds == 1 && c.Tickets == 0 && c.Reservation == result!.Reservation &&
                    (expiry == null ? c.Status == "HELD" && c.Seat == "HELD" : c.Status == "EXPIRED" && c.Seat == "AVAILABLE"),
                    $"S{id} lệch lượt giữ hoặc kết quả đã lưu.");
            }
        }
        return new(run, request, dataset, profile, mode, verdict, error, hash, sends.ToArray(),
            replies.Select(Reply).ToArray(), result, seed.Values.OrderBy(c => c.Node).ToArray(),
            displayed.Values.OrderBy(c => c.Node).ToArray(), final.Count > 0 ? "Cuối ca" : "Sau HOLD",
            authority, times, verdict == "PASS", trace.Id, trace.Steps());
    }

    private static SqlCopy Copy(JsonElement v, DateTimeOffset time, int id, Guid dataset, Guid request)
    {
        var state = v.GetProperty("state").EnumerateArray().Single();
        var audit = v.GetProperty("audit");
        long index = audit.GetProperty("localAppliedIndex").GetInt64();
        string head = Text(audit, "headHash");
        Require(Text(v, "status") == "OK" && state.GetProperty("DatasetId").GetGuid() == dataset &&
            state.GetProperty("NodeId").GetInt32() == id && state.GetProperty("LastAppliedIndex").GetInt64() == index &&
            Text(state, "HeadHash") == head, $"Sai định danh hoặc trạng thái SQL S{id}.");
        int Count(string key) => v.GetProperty(key).EnumerateArray().Count(e => e.GetProperty("RequestId").GetGuid() == request);
        var seat = v.GetProperty("seats").EnumerateArray().Single(s => s.GetProperty("TripId").GetInt32() == 1 && s.GetProperty("SeatNo").GetInt32() == 1);
        var holds = v.GetProperty("reservations");
        Guid? reservation = holds.GetArrayLength() == 1 ? holds[0].GetProperty("ReservationId").GetGuid() : null;
        if (reservation != null)
            Require(Text(holds[0], "OwnerId") == "C" && holds[0].GetProperty("TripId").GetInt32() == 1 &&
                holds[0].GetProperty("SeatNo").GetInt32() == 1 && (Text(seat, "Status") != "HELD" ||
                (seat.GetProperty("CurrentReservationId").GetGuid() == reservation && Text(seat, "CurrentOwnerId") == "C")),
                "Ghế hoặc chủ lượt giữ không khớp.");
        return new(id, time, Text(v, "database"), index, head, Text(audit, "digest"), audit.GetProperty("matchesHistory").GetBoolean(),
            Text(seat, "Status"), Count("events"), Count("results"), holds.GetArrayLength(), v.GetProperty("tickets").GetArrayLength(),
            reservation, reservation == null ? null : Text(holds[0], "Status"), state.GetProperty("AcceptedLeader").GetInt32(),
            state.GetProperty("AcceptedEpoch").GetInt64());
    }

    private static string Text(JsonElement value, string key) => value.GetProperty(key).GetString() ?? throw new InvalidDataException(key);
    private static T07Reply Reply(JsonElement value) => value.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object
        ? new(value.TryGetProperty("isFinal", out var ok) && ok.GetBoolean() ? "FINAL" : Text(value, "status"), Text(r, "code"), Guid.TryParse(r.GetProperty("reservationId").GetString(), out var id) ? id : null)
        : new(Text(value, "status"), null, null);
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
}
