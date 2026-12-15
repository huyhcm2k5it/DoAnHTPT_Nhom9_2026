using System.Text.Json;
using static De6.Demo.DemoS3Handover;

namespace De6.Demo;

public enum DemoRejoinMode { Automatic, Manual }

// An instance is scoped to one bootstrapped manual sale, never to a monitor or scripted case.
public sealed class DemoManualHosts
{
    private sealed class Outage(DemoProcessRecord process, long epoch)
    {
        public DemoProcessRecord Process { get; } = process;
        public long Epoch { get; } = epoch;
        public string Key { get; } = "backup-" + Guid.NewGuid().ToString("N");
        public DemoS3Handover? Handover { get; init; }
        public long? RequiredIndex;
        public bool RestartRequested, Rejoined, StopUncertain;
    }

    private readonly IHandoverCluster cluster;
    private readonly Action<string> log;
    private readonly Dictionary<int, Outage> stopped = [];
    private DemoS3Handover? transfer;
    private int busy;
    private DemoProfile Profile => cluster.Profile;
    public int Primary { get; private set; } = 3;
    public int Candidate => Primary == 3 ? 2 : 3;
    public int StoppedCount => stopped.Count;
    public DemoRejoinMode? PendingRejoinMode => transfer?.RejoinMode;
    public int? DeferredNode => stopped.Where(item => item.Value.Handover != null).Select(item => (int?)item.Key).SingleOrDefault();
    public bool CanResume => transfer?.CanResume == true;
    public bool TransferBlocked => transfer != null && !transfer.CanStart && !transfer.CanResume;
    public bool CanTransfer => transfer == null && stopped.Count == 0;
    public bool IsStopped(int node) => stopped.ContainsKey(node);
    public bool CanRestore(int node) => transfer == null && stopped.ContainsKey(node) &&
        !stopped.Any(item => item.Key != node && item.Value.RestartRequested);
    public bool CanStop(int node) => node is >= 1 and <= 3 && node != Primary && !IsStopped(node) &&
        transfer == null && !stopped.Values.Any(item => item.RestartRequested || item.StopUncertain);

    public DemoManualHosts(DemoEnvironment environment, Action<string> log) : this(new HandoverCluster(environment), log) { }
    internal DemoManualHosts(IHandoverCluster cluster, Action<string> log)
    {
        this.cluster = cluster;
        this.log = log;
    }

    public static bool IsReady(JsonElement state, Guid dataset, int node, int leader) =>
        Ready(state, dataset, node, leader) && state.GetProperty("epoch").GetInt64() > 0;

    // A Primary with no reachable Backup may still supply a frozen history to Rejoin.
    // This never counts as ready for writes, promotion or another crash.
    public static bool IsIsolatedPrimary(JsonElement state, Guid dataset, int primary) =>
        state.GetProperty("nodeId").GetInt32() == primary && state.GetProperty("datasetId").GetGuid() == dataset &&
        state.GetProperty("acceptedLeaderId").GetInt32() == primary && state.GetProperty("epoch").GetInt64() > 0 &&
        state.GetProperty("sqlHealthy").GetBoolean() && state.GetProperty("role").GetString() == "BACKUPUNAVAILABLE";

    internal static void RequireSale(IHandoverCluster cluster)
    {
        var p = cluster.Profile;
        string marker = Path.Combine(p.Root, "manual-sale.json");
        if (!cluster.IsRunning || !p.EnableFaults || p.Mode is not ("LOCAL" or "LAN") ||
            p.ProfileId == p.LanSessionId || !File.Exists(marker))
            throw new InvalidOperationException("Cần mở bán vé thủ công trên một ca demo riêng.");
        var sale = DemoJson.Read<JsonElement>(marker);
        if (sale.GetProperty("mode").GetString() != $"MANUAL_{p.Mode}" || sale.GetProperty("datasetId").GetGuid() != p.DatasetId)
            throw new InvalidDataException("Hồ sơ bán vé không khớp ca hiện tại.");
    }

    private async Task Run(bool approved, CancellationToken token, Func<Task> action)
    {
        if (!approved) throw new UnauthorizedAccessException("Người vận hành chưa xác nhận thao tác Host.");
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("Đang xử lý một Host.");
        try
        {
            token.ThrowIfCancellationRequested();
            RequireSale(cluster);
            await action();
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    public Task Transfer(bool approved, bool resume, CancellationToken token,
        DemoRejoinMode rejoinMode = DemoRejoinMode.Automatic) => Run(approved, token, async () =>
    {
        if (resume ? !CanResume : !CanTransfer || cluster.HasPendingRecovery)
            throw new InvalidOperationException("Cần đủ ba Host hoặc tiếp tục đúng lần chuyển quyền đang dở.");
        // A retry keeps the original operator choice even if the caller passes the default.
        transfer ??= new(cluster, Path.Combine(Profile.Root, "manual-handover", Guid.NewGuid().ToString("N")), log, Primary, rejoinMode);
        try
        {
            await transfer.RunManual(true, token);
            int former = Primary;
            if (transfer.DeferredHost is { } deferred)
                stopped.Add(former, new Outage(deferred.Process, deferred.Epoch) { Handover = transfer });
            Primary = Candidate;
            transfer = null;
            if (IsStopped(former))
                log($"S{Primary} Primary · S1 Backup · Host S{former} đã dừng. Có thể bán vé trên 2/3 máy. Bấm Phục hồi trên S{former} khi muốn đồng bộ.");
        }
        catch
        {
            // No crash was attempted. A fresh preflight is safe after the operator fixes the cause.
            if (transfer?.CanStart == true) transfer = null;
            throw;
        }
    });

    private async Task<(DemoProcessRecord Process, long Epoch, JsonElement State)> CheckReady(int id, CancellationToken token, bool forRejoin = false)
    {
        var agent = await AgentStatus(cluster, id, token);
        var process = agent.GetProperty("host").Deserialize<DemoProcessRecord>(DemoJson.Options)
            ?? throw new InvalidDataException($"S{id} thiếu PID Host.");
        RequireProcess(agent, Profile.ProfileId, process, true, id);
        var status = await cluster.Status(id, token);
        if (!IsReady(status, Profile.DatasetId, id, Primary) &&
            !(forRejoin && id == Primary && IsIsolatedPrimary(status, Profile.DatasetId, Primary)))
            throw new InvalidOperationException($"S{id} chưa sẵn sàng hoặc đã đổi vai trò.");
        return (process, status.GetProperty("epoch").GetInt64(), status);
    }

    public Task StopBackup(int node, bool approved, bool allowLossOfQuorum, CancellationToken token) =>
        Run(approved, token, async () =>
        {
            if (!CanStop(node) || cluster.HasPendingRecovery)
                throw new InvalidOperationException("Chỉ ngắt Backup đang phục vụ khi không có phục hồi dở.");
            if (stopped.Count > 0 && !allowLossOfQuorum)
                throw new InvalidOperationException("Cần xác nhận riêng việc mất quorum.");
            var source = await CheckReady(Primary, token);
            var target = await CheckReady(node, token);
            int peer = 6 - node - Primary;
            if (source.Epoch != target.Epoch) throw new InvalidOperationException("Hai Host khác epoch.");
            if (stopped.TryGetValue(peer, out var other))
                RequireProcess(await AgentStatus(cluster, peer, token), Profile.ProfileId, other.Process, false, peer);
            else if ((await CheckReady(peer, token)).Epoch != source.Epoch)
                throw new InvalidOperationException("Backup còn lại chưa cùng epoch.");
            token.ThrowIfCancellationRequested();
            var outage = new Outage(target.Process, target.Epoch);
            var folder = Path.Combine(Profile.Root, "manual-backups", outage.Key);
            DemoJson.Save(Path.Combine(folder, "approved.json"), new { node, Primary, Profile.DatasetId, target.Epoch,
                target.Process, allowLossOfQuorum, utc = DateTimeOffset.UtcNow });
            try
            {
                var receipt = await cluster.Agent(node, new { type = "CRASH_HOST", expectedHost = target.Process }, token);
                RequireFence(receipt, Profile.ProfileId, Profile.DatasetId, target.Process, node);
                DemoJson.Save(Path.Combine(folder, "stopped.json"), receipt);
                RequireProcess(await AgentStatus(cluster, node, token), Profile.ProfileId, target.Process, false, node);
                stopped.Add(node, outage);
            }
            catch
            {
                // A lost reply is not a stop receipt. Permit a Backup restart only after independent verification.
                outage.StopUncertain = true;
                stopped[node] = outage;
                if (!token.IsCancellationRequested)
                {
                    var observed = await AgentStatus(cluster, node, token);
                    if (observed.GetProperty("hostAlive").GetBoolean()) stopped.Remove(node);
                    else
                    {
                        RequireProcess(observed, Profile.ProfileId, target.Process, false, node);
                        outage.StopUncertain = false;
                        DemoJson.Save(Path.Combine(folder, "observed-stop.json"), observed);
                    }
                }
                throw;
            }
            log($"S{node} · Agent xác minh Host PID {target.Process.Pid} đã dừng. " +
                (stopped.Count == 2 ? "Chỉ còn Primary. Không đủ 2/3 để ghi giao dịch mới." : "Còn Primary và một Backup."));
        });

    public Task RestoreBackup(int node, bool approved, CancellationToken token) => Run(approved, token, async () =>
    {
        if (!CanRestore(node)) throw new InvalidOperationException("Chọn đúng Backup đã ngắt trong ca này.");
        var outage = stopped[node];
        if (cluster.HasPendingRecovery && !outage.RestartRequested)
            throw new InvalidOperationException("Cần hoàn tất yêu cầu phục hồi đang dở.");
        if (!cluster.HasPendingRecovery)
        {
            var source = await CheckReady(Primary, token, forRejoin: true);
            if (source.Epoch != outage.Epoch) throw new InvalidOperationException("Quyền Primary đã thay đổi.");
            // Pin the stable prefix once. New sales during Rejoin must not move the goal on retries.
            if (outage.Handover != null && !outage.RestartRequested)
                outage.RequiredIndex = source.State.GetProperty("stableIndex").GetInt64();
        }
        var agent = await AgentStatus(cluster, node, token);
        if (!agent.GetProperty("hostAlive").GetBoolean())
        {
            RequireProcess(agent, Profile.ProfileId, outage.Process, false, node);
            if (outage.Handover != null)
            {
                var fence = await outage.Handover.VerifyStopped(token);
                DemoJson.Save(Path.Combine(Profile.Root, "manual-backups", outage.Key, "restore-approved.json"),
                    new { node, Primary, Profile.DatasetId, outage.Epoch, outage.Process, outage.RequiredIndex, fence, utc = DateTimeOffset.UtcNow });
                log($"S{node} · Cần đồng bộ đến ít nhất Log {outage.RequiredIndex} của Primary S{Primary}.");
            }
            outage.RestartRequested = true;
            DemoEnvironment.Check(await cluster.Agent(node, new { type = "START_HOST", expectedStoppedHost = outage.Process }, token));
        }
        else if (!outage.RestartRequested)
        {
            if (!outage.StopUncertain) throw new InvalidOperationException("Host được bật ngoài thao tác này.");
            RequireProcess(agent, Profile.ProfileId, outage.Process, true, node);
            if ((await CheckReady(node, token)).Epoch != outage.Epoch) throw new InvalidOperationException("Epoch đã đổi.");
            stopped.Remove(node);
            log($"S{node} · Tiến trình gốc vẫn chạy, không cần mở lại.");
            return;
        }
        if (!outage.Rejoined)
        {
            if (!cluster.HasPendingRecovery)
                await DemoEnvironment.Wait(async () =>
                {
                    var status = await cluster.Status(node, token);
                    return status.GetProperty("nodeId").GetInt32() == node && status.GetProperty("datasetId").GetGuid() == Profile.DatasetId
                        && status.GetProperty("sqlHealthy").GetBoolean() && status.GetProperty("role").GetString() == "RECOVERING";
                }, $"S{node} RECOVERING", 75, token);
            log($"S{node} · Rejoin từ S{Primary}, đối soát lịch sử và đồng bộ SQL.");
            await cluster.Rejoin(outage.Key, Primary, node, token);
            outage.Rejoined = true;
        }
        await DemoEnvironment.Wait(async () =>
        {
            var pair = await Task.WhenAll(cluster.Status(Primary, token), cluster.Status(node, token));
            if (!Ready(pair[0], Profile.DatasetId, Primary, Primary) || !Ready(pair[1], Profile.DatasetId, node, Primary) ||
                pair.Any(h => h.GetProperty("epoch").GetInt64() != outage.Epoch)) return false;
            if (outage.RequiredIndex is long required && pair[1].GetProperty("localAppliedIndex").GetInt64() < required)
                return false;
            DemoJson.Save(Path.Combine(Profile.Root, "manual-backups", outage.Key, "rejoined.json"), pair);
            return true;
        }, $"S{node} BackupReady", 40, token);
        stopped.Remove(node);
        log($"S{node} · Đã xác minh BackupReady, cùng epoch với Primary S{Primary}." +
            (outage.RequiredIndex is long index ? $" Đã áp dụng ít nhất đến Log {index}." : ""));
    });
}
