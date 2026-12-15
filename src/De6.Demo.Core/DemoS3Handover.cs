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

    private readonly int former, successor;
    internal DemoRejoinMode RejoinMode { get; }
    internal (DemoProcessRecord Process, long Epoch)? DeferredHost { get; private set; }
    private readonly string operation = Guid.NewGuid().ToString("N");

    // T10 always starts on S3. Later manual transfers use the current Primary.
    internal DemoS3Handover(IHandoverCluster cluster, string folder, Action<string> log, int former = 3,
        DemoRejoinMode rejoinMode = DemoRejoinMode.Automatic)
    {
        if (former is not (2 or 3)) throw new ArgumentOutOfRangeException(nameof(former));
        if (!Enum.IsDefined(rejoinMode)) throw new ArgumentOutOfRangeException(nameof(rejoinMode));
        RejoinMode = rejoinMode;
        this.former = former;
        successor = former == 3 ? 2 : 3;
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

    internal static void RequireProcess(JsonElement status, string profileId, DemoProcessRecord expected, bool alive, int node = 3)
    {
        DemoEnvironment.Check(status);
        if (expected.Pid <= 0 || expected.StartUtcTicks <= 0 ||
            status.GetProperty("nodeId").GetInt32() != node ||
            status.GetProperty("activeProfileId").GetString() != profileId ||
            status.GetProperty("hostAlive").GetBoolean() != alive ||
            status.GetProperty("host").Deserialize<DemoProcessRecord>(DemoJson.Options) != expected)
            throw new InvalidDataException($"Agent S{node} không xác nhận đúng ca, PID, thời điểm khởi động và trạng thái Host.");
    }

    internal static void RequireFence(JsonElement receipt, string profileId, Guid dataset, DemoProcessRecord expected, int node = 3)
    {
        DemoEnvironment.Check(receipt);
        if (expected.Pid <= 0 || expected.StartUtcTicks <= 0 ||
            receipt.GetProperty("nodeId").GetInt32() != node ||
            receipt.GetProperty("caseProfileId").GetString() != profileId ||
            receipt.GetProperty("datasetId").GetGuid() != dataset ||
            !receipt.GetProperty("fenced").GetBoolean() ||
            receipt.GetProperty("process").Deserialize<DemoProcessRecord>(DemoJson.Options) != expected)
            throw new InvalidDataException($"Biên nhận dừng S{node} không khớp ca hoặc tiến trình. Không chuyển quyền.");
    }

    internal static bool Ready(JsonElement host, Guid dataset, int node, int leader) =>
        host.GetProperty("nodeId").GetInt32() == node && host.GetProperty("datasetId").GetGuid() == dataset &&
        host.GetProperty("sqlHealthy").GetBoolean() && host.GetProperty("acceptedLeaderId").GetInt32() == leader &&
        host.GetProperty("role").GetString() == (node == leader ? "PRIMARYREADY" : "BACKUPREADY");

    internal static async Task<JsonElement> AgentStatus(IHandoverCluster cluster, int node, CancellationToken token)
    {
        var profile = cluster.Profile;
        var result = await cluster.Agent(node, new { type = "STATUS" }, token);
        DemoEnvironment.Check(result);
        if (profile.Mode == "LAN") DemoLan.RequireAgentMatch(profile, node, result);
        if (result.GetProperty("activeProfileId").GetString() != profile.ProfileId ||
            result.GetProperty("nodeId").GetInt32() != node)
            throw new InvalidOperationException($"Agent S{node} đang chạy ca khác.");
        return result;
    }

    internal async Task<JsonElement> Crash(CancellationToken token, Func<bool>? stillPaused = null)
    {
        if (!cluster.IsRunning || !Profile.EnableFaults || Profile.Mode is not ("LOCAL" or "LAN") ||
            Profile.ProfileId == Profile.LanSessionId || cluster.HasPendingRecovery ||
            original != null || File.Exists(FencePath))
            throw new InvalidOperationException($"Cần một ca demo đang chạy, chưa ngắt S{former} và không có phục hồi dở.");
        var checks = await Task.WhenAll(new[] { 1, 2, 3 }.Select(async id =>
        {
            var agent = await AgentStatus(cluster, id, token);
            var host = await cluster.Status(id, token);
            if (!agent.GetProperty("hostAlive").GetBoolean() || !Ready(host, Profile.DatasetId, id, former))
                throw new InvalidOperationException($"S{id} chưa sẵn sàng hoặc S{former} không còn là Primary.");
            return (agent, epoch: host.GetProperty("epoch").GetInt64());
        }));
        if (checks.Select(x => x.epoch).Distinct().Count() != 1)
            throw new InvalidOperationException("Ba Host chưa cùng epoch.");
        var identity = checks[former - 1].agent.GetProperty("host").Deserialize<DemoProcessRecord>(DemoJson.Options)
            ?? throw new InvalidDataException($"Không có định danh Host S{former}.");
        RequireProcess(checks[former - 1].agent, Profile.ProfileId, identity, true, former);
        token.ThrowIfCancellationRequested();
        if (stillPaused != null && !stillPaused())
            throw new InvalidOperationException("HOLD đã kết thúc hoặc hết giờ chờ. Không ngắt S3, hãy chuẩn bị lại T10.");
        original = identity;
        var receipt = await cluster.Agent(former, new { type = "CRASH_HOST", expectedHost = identity }, token);
        RequireFence(receipt, Profile.ProfileId, Profile.DatasetId, identity, former);
        DemoJson.Save(FencePath, receipt);
        fenceHash = DemoEvidence.FenceReference(FencePath);
        log($"S{former} · Đã dừng Host PID {identity.Pid}. Đang chờ Bully đề cử S{successor}.");
        return receipt;
    }

    internal async Task<string> VerifyStopped(CancellationToken token)
    {
        if (original == null || fenceHash == null || DemoEvidence.FenceReference(FencePath) != fenceHash)
            throw new InvalidDataException("Thiếu biên nhận gốc hoặc biên nhận đã thay đổi.");
        RequireFence(DemoJson.Read<JsonElement>(FencePath), Profile.ProfileId, Profile.DatasetId, original, former);
        RequireProcess(await AgentStatus(cluster, former, token), Profile.ProfileId, original, false, former);
        return fenceHash;
    }

    // The journal reuses the same request and checkpoint on retries. Never repeat the crash.
    public async Task RunManual(bool approved, CancellationToken token)
    {
        if (!approved) throw new UnauthorizedAccessException($"Chưa xác nhận ngắt S{former} và cấp quyền S{successor}.");
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Đang chuyển quyền.");
        try
        {
            if (completed) throw new InvalidOperationException("Lượt chuyển quyền đã hoàn tất.");
            DemoManualHosts.RequireSale(cluster);
            if (original == null)
            {
                DemoJson.Save(Path.Combine(folder, "approval.json"), new { Profile.ProfileId, Profile.DatasetId,
                    utc = DateTimeOffset.UtcNow, rejoinMode = RejoinMode.ToString(),
                    action = RejoinMode == DemoRejoinMode.Manual
                        ? $"manual-crash-s{former}-promote-s{successor}"
                        : $"manual-crash-s{former}-promote-s{successor}-rejoin-s{former}" });
                await Crash(token);
            }
            if (!promoted)
            {
                if (!cluster.HasPendingRecovery)
                {
                    await DemoEnvironment.Wait(async () =>
                    {
                        var candidate = await cluster.Status(successor, token);
                        if (!Ready(candidate, Profile.DatasetId, successor, former) ||
                            !candidate.TryGetProperty("electionCandidateId", out var id) ||
                            id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int value) || value != successor) return false;
                        DemoJson.Save(Path.Combine(folder, $"candidate-s{successor}.json"), candidate);
                        return true;
                    }, $"Bully candidate S{successor}", 30, token);
                }
                var reference = await VerifyStopped(token);
                log($"Đã xác minh S{former} dừng. Đối soát S1/S{successor} trước khi cấp quyền S{successor}.");
                await cluster.Promote($"promote-s{successor}-{operation}", former, successor, reference, token);
                promoted = true;
            }
            if (!started)
            {
                JsonElement[] pair = [];
                await DemoEnvironment.Wait(async () =>
                {
                    pair = await Task.WhenAll(cluster.Status(successor, token), cluster.Status(1, token));
                    return Ready(pair[0], Profile.DatasetId, successor, successor) && Ready(pair[1], Profile.DatasetId, 1, successor)
                        && pair[0].GetProperty("epoch").GetInt64() > 0
                        && pair[0].GetProperty("epoch").GetInt64() == pair[1].GetProperty("epoch").GetInt64();
                }, $"S{successor} Primary, S1 Backup", 40, token);
                if (RejoinMode == DemoRejoinMode.Manual)
                {
                    // The former Primary is now a stopped Backup in the newly verified epoch.
                    await VerifyStopped(token);
                    DemoJson.Save(Path.Combine(folder, "roles-before-manual-rejoin.json"), pair);
                    DeferredHost = (original!, pair[0].GetProperty("epoch").GetInt64());
                    completed = true;
                    return;
                }
                log($"S{successor} đã nhận quyền Primary. Đang mở lại S{former} ở RECOVERING.");
                var agent = await AgentStatus(cluster, former, token);
                if (!agent.GetProperty("hostAlive").GetBoolean())
                {
                    RequireProcess(agent, Profile.ProfileId, original!, false, former);
                    DemoEnvironment.Check(await cluster.Agent(former, new { type = "START_HOST", expectedStoppedHost = original }, token));
                }
                started = true;
            }
            if (!rejoined)
            {
                if (!cluster.HasPendingRecovery)
                    await DemoEnvironment.Wait(async () =>
                    {
                        var state = await cluster.Status(former, token);
                        return state.GetProperty("nodeId").GetInt32() == former && state.GetProperty("datasetId").GetGuid() == Profile.DatasetId &&
                            state.GetProperty("sqlHealthy").GetBoolean() &&
                            state.GetProperty("role").GetString() == "RECOVERING";
                    }, $"S{former} RECOVERING", 75, token);
                log($"Đồng bộ S{former} từ S{successor} và kiểm tra ba vai trò.");
                await cluster.Rejoin($"rejoin-s{former}-{operation}", successor, former, token);
                rejoined = true;
            }
            await DemoEnvironment.Wait(async () =>
            {
                var nodes = await Task.WhenAll(new[] { 1, 2, 3 }.Select(i => cluster.Status(i, token)));
                if (!nodes.Select((node, i) => Ready(node, Profile.DatasetId, i + 1, successor)).All(valid => valid) ||
                    nodes.Select(n => n.GetProperty("epoch").GetInt64()).Distinct().Count() != 1) return false;
                DemoJson.Save(Path.Combine(folder, "roles-after-rejoin.json"), nodes);
                return true;
            }, $"S1/S{former} Backup, S{successor} Primary", 40, token);
            completed = true;
            log($"S{successor} Primary · S1 và S{former} Backup. Phiên thao tác tay không tự chấm PASS.");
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
    Task Promote(string key, int former, int candidate, string fence, CancellationToken token);
    Task Rejoin(string key, int source, int target, CancellationToken token);
}

internal sealed class HandoverCluster(DemoEnvironment environment) : IHandoverCluster
{
    public DemoProfile Profile => environment.Profile;
    public bool IsRunning => environment.IsRunning;
    public bool HasPendingRecovery => environment.HasPendingRecovery;
    public Task<JsonElement> Status(int node, CancellationToken token) => environment.Rpc.Status(node, token);
    public Task<JsonElement> Agent(int node, object payload, CancellationToken token) => environment.Rpc.Agent(node, payload, token);
    public Task Promote(string key, int former, int candidate, string fence, CancellationToken token) =>
        environment.Recover(key, "Promotion", candidate: candidate, fence: fence, token: token, formerLeader: former);
    public Task Rejoin(string key, int source, int target, CancellationToken token) =>
        environment.Recover(key, "Rejoin", source, target, token: token);
}
