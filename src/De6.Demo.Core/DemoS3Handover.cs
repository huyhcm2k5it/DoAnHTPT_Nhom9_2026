using System.Text.Json;

namespace De6.Demo;

// One operator-approved exercise on an isolated case. Never run a background promotion on timeout.
public sealed class DemoS3Handover
{
    private readonly IHandoverCluster cluster;
    private readonly string folder;
    private readonly Action<string> log;
    private DemoProfile Profile => cluster.Profile;

    public DemoS3Handover(DemoEnvironment environment, string folder, Action<string> log)
        : this(new HandoverCluster(environment), folder, log) { }

    internal DemoS3Handover(IHandoverCluster cluster, string folder, Action<string> log)
    {
        this.cluster = cluster;
        this.folder = folder;
        this.log = log;
    }

    private string FencePath => Path.Combine(folder, "fence.json");
    private string? fenceHash;
    private DemoProcessRecord? original;
    private bool promoted, started, rejoined, completed;
    private int busy;
    public bool CanResume => fenceHash != null && !completed;
    public bool CanStart => original == null;

    internal static void RequireProcess(JsonElement status, string profileId, DemoProcessRecord expected, bool alive)
    {
        DemoEnvironment.Check(status);
        if (status.GetProperty("nodeId").GetInt32() != 3 ||
            status.GetProperty("activeProfileId").GetString() != profileId ||
            status.GetProperty("hostAlive").GetBoolean() != alive ||
            status.GetProperty("host").Deserialize<DemoProcessRecord>(DemoJson.Options) != expected)
            throw new InvalidDataException("Agent S3 không xác nhận đúng ca, PID, thời điểm khởi động và trạng thái Host.");
    }

    internal static void RequireFence(JsonElement receipt, string profileId, Guid dataset, DemoProcessRecord expected)
    {
        DemoEnvironment.Check(receipt);
        if (expected.Pid <= 0 || expected.StartUtcTicks <= 0 ||
            receipt.GetProperty("nodeId").GetInt32() != 3 ||
            receipt.GetProperty("caseProfileId").GetString() != profileId ||
            receipt.GetProperty("datasetId").GetGuid() != dataset ||
            !receipt.GetProperty("fenced").GetBoolean() ||
            receipt.GetProperty("process").Deserialize<DemoProcessRecord>(DemoJson.Options) != expected)
            throw new InvalidDataException("Biên nhận dừng S3 không khớp ca hoặc tiến trình. Không chuyển quyền.");
    }

    internal static bool Ready(JsonElement host, Guid dataset, int node, int leader) =>
        host.GetProperty("nodeId").GetInt32() == node && host.GetProperty("datasetId").GetGuid() == dataset &&
        host.GetProperty("sqlHealthy").GetBoolean() && host.GetProperty("acceptedLeaderId").GetInt32() == leader &&
        host.GetProperty("role").GetString() == (node == leader ? "PRIMARYREADY" : "BACKUPREADY");

    private async Task<JsonElement> AgentStatus(int node, CancellationToken token)
    {
        var result = await cluster.Agent(node, new { type = "STATUS" }, token);
        DemoEnvironment.Check(result);
        if (Profile.Mode == "LAN") DemoLan.RequireAgentMatch(Profile, node, result);
        if (result.GetProperty("activeProfileId").GetString() != Profile.ProfileId ||
            result.GetProperty("nodeId").GetInt32() != node)
            throw new InvalidOperationException($"Agent S{node} đang chạy ca khác.");
        return result;
    }

    internal async Task<JsonElement> Crash(CancellationToken token, Func<bool>? stillPaused = null)
    {
        if (!cluster.IsRunning || !Profile.EnableFaults || Profile.Mode is not ("LOCAL" or "LAN") ||
            Profile.ProfileId == Profile.LanSessionId || cluster.HasPendingRecovery ||
            original != null || File.Exists(FencePath))
            throw new InvalidOperationException("Cần một ca demo đang chạy, chưa ngắt S3 và không có phục hồi dở.");
        var checks = await Task.WhenAll(new[] { 1, 2, 3 }.Select(async id =>
        {
            var agent = await AgentStatus(id, token);
            var host = await cluster.Status(id, token);
            if (!agent.GetProperty("hostAlive").GetBoolean() || !Ready(host, Profile.DatasetId, id, 3))
                throw new InvalidOperationException($"S{id} chưa sẵn sàng hoặc S3 không còn là Primary.");
            return (agent, epoch: host.GetProperty("epoch").GetInt64());
        }));
        if (checks.Select(x => x.epoch).Distinct().Count() != 1)
            throw new InvalidOperationException("Ba Host chưa cùng epoch.");
        var identity = checks[2].agent.GetProperty("host").Deserialize<DemoProcessRecord>(DemoJson.Options)
            ?? throw new InvalidDataException("Không có định danh Host S3.");
        RequireProcess(checks[2].agent, Profile.ProfileId, identity, true);
        token.ThrowIfCancellationRequested();
        if (stillPaused != null && !stillPaused())
            throw new InvalidOperationException("HOLD đã kết thúc hoặc hết giờ chờ. Không ngắt S3, hãy chuẩn bị lại T10.");
        original = identity;
        var receipt = await cluster.Agent(3, new { type = "CRASH_HOST", expectedHost = identity }, token);
        RequireFence(receipt, Profile.ProfileId, Profile.DatasetId, identity);
        DemoJson.Save(FencePath, receipt);
        fenceHash = DemoEvidence.FenceReference(FencePath);
        log($"S3 · Đã dừng Host PID {identity.Pid}. Đang chờ Bully đề cử S2.");
        return receipt;
    }

    internal async Task<string> VerifyStopped(CancellationToken token)
    {
        if (original == null || fenceHash == null || DemoEvidence.FenceReference(FencePath) != fenceHash)
            throw new InvalidDataException("Thiếu biên nhận gốc hoặc biên nhận đã thay đổi.");
        RequireFence(DemoJson.Read<JsonElement>(FencePath), Profile.ProfileId, Profile.DatasetId, original);
        RequireProcess(await AgentStatus(3, token), Profile.ProfileId, original, false);
        return fenceHash;
    }

    // The journal reuses the same request and checkpoint on retries. Never repeat the crash.
    public async Task RunManual(bool approved, CancellationToken token)
    {
        if (!approved) throw new UnauthorizedAccessException("Chưa xác nhận ngắt S3 và cấp quyền S2.");
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Đang chuyển quyền.");
        try
        {
            if (completed || Profile.Mode != "LAN" || !cluster.IsRunning ||
                !File.Exists(Path.Combine(Profile.Root, "manual-sale.json")))
                throw new InvalidOperationException("Chỉ hỗ trợ một lần chuyển quyền trên ca bán vé LAN đang mở.");
            var sale = DemoJson.Read<JsonElement>(Path.Combine(Profile.Root, "manual-sale.json"));
            if (sale.GetProperty("mode").GetString() != "MANUAL_LAN" || sale.GetProperty("datasetId").GetGuid() != Profile.DatasetId)
                throw new InvalidDataException("Hồ sơ bán vé không khớp ca hiện tại.");
            if (original == null)
            {
                DemoJson.Save(Path.Combine(folder, "approval.json"), new { Profile.ProfileId, Profile.DatasetId,
                    utc = DateTimeOffset.UtcNow, action = "manual-crash-s3-promote-s2-rejoin-s3" });
                await Crash(token);
            }
            if (!promoted)
            {
                if (!cluster.HasPendingRecovery)
                {
                    await DemoEnvironment.Wait(async () =>
                    {
                        var candidate = await cluster.Status(2, token);
                        if (!Ready(candidate, Profile.DatasetId, 2, 3) ||
                            !candidate.TryGetProperty("electionCandidateId", out var id) ||
                            id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int value) || value != 2) return false;
                        DemoJson.Save(Path.Combine(folder, "candidate-s2.json"), candidate);
                        return true;
                    }, "Bully candidate S2", 30, token);
                }
                var reference = await VerifyStopped(token);
                log("Đã xác minh S3 dừng. Đối soát S1/S2 trước khi cấp quyền S2.");
                await cluster.Promote(reference, token);
                promoted = true;
            }
            if (!started)
            {
                await DemoEnvironment.Wait(async () => Ready(await cluster.Status(2, token), Profile.DatasetId, 2, 2)
                    && Ready(await cluster.Status(1, token), Profile.DatasetId, 1, 2), "S2 Primary, S1 Backup", 40, token);
                log("S2 đã nhận quyền Primary. Đang mở lại S3 ở RECOVERING.");
                DemoEnvironment.Check(await cluster.Agent(3, new { type = "START_HOST" }, token));
                started = true;
            }
            if (!rejoined)
            {
                if (!cluster.HasPendingRecovery)
                    await DemoEnvironment.Wait(async () =>
                    {
                        var state = await cluster.Status(3, token);
                        return state.GetProperty("datasetId").GetGuid() == Profile.DatasetId &&
                            state.GetProperty("role").GetString() == "RECOVERING";
                    }, "S3 RECOVERING", 75, token);
                log("Đồng bộ S3 từ S2 và kiểm tra ba vai trò.");
                await cluster.Rejoin(token);
                rejoined = true;
            }
            await DemoEnvironment.Wait(async () =>
            {
                var nodes = await Task.WhenAll(new[] { 1, 2, 3 }.Select(i => cluster.Status(i, token)));
                if (!nodes.Select((node, i) => Ready(node, Profile.DatasetId, i + 1, 2)).All(valid => valid) ||
                    nodes.Select(n => n.GetProperty("epoch").GetInt64()).Distinct().Count() != 1) return false;
                DemoJson.Save(Path.Combine(folder, "roles-after-rejoin.json"), nodes);
                return true;
            }, "S1/S3 Backup, S2 Primary", 40, token);
            completed = true;
            log("S2 Primary · S1 và S3 Backup. Phiên thao tác tay không tự chấm PASS.");
        }
        finally { Volatile.Write(ref busy, 0); }
    }
}

internal interface IHandoverCluster
{
    DemoProfile Profile { get; }
    bool IsRunning { get; }
    bool HasPendingRecovery { get; }
    Task<JsonElement> Status(int node, CancellationToken token);
    Task<JsonElement> Agent(int node, object payload, CancellationToken token);
    Task Promote(string fence, CancellationToken token);
    Task Rejoin(CancellationToken token);
}

internal sealed class HandoverCluster(DemoEnvironment environment) : IHandoverCluster
{
    public DemoProfile Profile => environment.Profile;
    public bool IsRunning => environment.IsRunning;
    public bool HasPendingRecovery => environment.HasPendingRecovery;
    public Task<JsonElement> Status(int node, CancellationToken token) => environment.Rpc.Status(node, token);
    public Task<JsonElement> Agent(int node, object payload, CancellationToken token) => environment.Rpc.Agent(node, payload, token);
    public Task Promote(string fence, CancellationToken token) =>
        environment.Recover("manual-promote-s2", "Promotion", candidate: 2, fence: fence, token: token);
    public Task Rejoin(CancellationToken token) =>
        environment.Recover("manual-rejoin-s3", "Rejoin", 2, 3, token: token);
}
