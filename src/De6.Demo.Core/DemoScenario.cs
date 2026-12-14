using System.Net;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using De6.Contracts;

namespace De6.Demo;

public sealed record DemoStep(string Title, string Expected, Func<Task> Execute, bool RequiresAuthority = false);
public sealed record DemoScenarioOptions(int MutationTimeoutSeconds = 60);
public sealed class DemoAssertionException(string message) : Exception(message);
public sealed class DemoScenario : IAsyncDisposable
{
    public static readonly string[] CaseIds = DemoCase.Automated.Select(item => item.TechnicalId).ToArray();
    public static readonly Dictionary<string, string> Names =
        DemoCase.Automated.ToDictionary(item => item.TechnicalId, item => item.Title);
    public string DisplayId => DemoCase.FromTechnicalId(CaseId).DisplayId;
    public DemoEnvironment Environment { get; }
    public string CaseId { get; }
    public Guid RunId { get; } = Guid.NewGuid();
    public Guid RequestId { get; } = Guid.NewGuid();
    public List<DemoStep> Steps { get; } = [];
    public int NextStep { get; private set; }
    public string Verdict { get; private set; } = "READY";
    public string Cleanup { get; private set; } = "NOT_STARTED";
    public string? Error { get; private set; }
    public void MarkCleanup(string status) { Cleanup = status; Save(); }
    public bool RecoveryNeedsAuthority => Environment.PendingNeedsAuthority || NextStep < Steps.Count && Steps[NextStep].RequiresAuthority;
    public bool CanResumeRecovery => !lifetime.IsCancellationRequested && Verdict == "BLOCKED" && Environment.HasPendingRecovery && NextStep < Steps.Count;
    public CancellationToken Cancellation => lifetime.Token;
    public void CancelActiveStep() => lifetime.Cancel();
    public async Task ResumeRecovery(bool authorityApproved)
    {
        if (!await stepGate.WaitAsync(0)) throw new InvalidOperationException("A scenario step is already running.");
        try
        {
            if (!CanResumeRecovery) throw new InvalidOperationException("No interrupted recovery step is available.");
            if (RecoveryNeedsAuthority && !authorityApproved) throw new UnauthorizedAccessException("Approval required.");
            try
            {
                Log("RESUME", "Continuing the exact pending request before replaying completed substeps.");
                if (handover != null && Environment.PendingNeedsAuthority) await handover.VerifyStopped(lifetime.Token);
                await Environment.ResumePending(lifetime.Token);
                Verdict = "READY"; Error = null;
            }
            catch (Exception e) { Verdict = "BLOCKED"; Error = e.Message; Save(); throw; }
        }
        finally { stepGate.Release(); }
        await Advance(authorityApproved);
    }
    public event Action<string>? Changed;
    private readonly List<object> trace = [];
    private readonly List<object> durations = [];
    private readonly SemaphoreSlim stepGate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task renew;
    private Task<JsonElement>? mutation, read;
    private JsonElement? expectedResult;
    private JsonElement? stableSeats;
    private readonly DemoScenarioOptions options;
    private int disposed;
    private readonly DemoRpc rpc;
    private DemoS3Handover? handover;

    public bool CanRunT10Handover => CaseId == "T16" && NextStep == 2 && Verdict == "READY" &&
        Environment.IsRunning && !lifetime.IsCancellationRequested;

    // Approval is scoped to this run and this operator-initiated crash. Bootstrap is still separate.
    public async Task RunT10Handover(bool approved)
    {
        if (!approved) throw new UnauthorizedAccessException("Operator approval required for S2 promotion.");
        if (!CanRunT10Handover) throw new InvalidOperationException("Chỉ chuyển quyền tại bước ngắt S3 của T10.");
        Evidence("handover-approval", new { RunId, Environment.Profile.DatasetId, utc = DateTimeOffset.UtcNow, candidate = 2 });
        for (int index = 2; index < 6; index++)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (Verdict != "READY" || NextStep != index || Steps.Count != 6 || Steps[index].RequiresAuthority != (index == 3))
                throw new InvalidOperationException("T10 đã đổi bước. Dừng chuỗi tự động.");
            await Advance(authorityApproved: index == 3);
        }
    }
    public DemoScenario(DemoEnvironment environment, string caseId, DemoScenarioOptions? options = null)
    {
        if (environment.Profile.Mode is not ("LOCAL" or "LAN")) throw new InvalidOperationException("Monitor profiles cannot run fault scenarios.");
        if (!CaseIds.Contains(caseId)) throw new ArgumentException("Unsupported case.");
        this.options = options ?? new();
        if (this.options.MutationTimeoutSeconds is < 1 or > 60) throw new ArgumentOutOfRangeException(nameof(options));
        Environment = environment; rpc = new(environment.Profile, lifetime.Token); CaseId = caseId; Build(); Save(); renew = Renew();
    }
    public string Folder => Path.Combine(Environment.Profile.Root, CaseId, RunId.ToString("N"));
    private void Add(string title, string expected, Func<Task> action, bool authority = false) => Steps.Add(new(title, expected, action, authority));
    public async Task Advance(bool authorityApproved = false)
    {
        if (!await stepGate.WaitAsync(0)) throw new InvalidOperationException("A scenario step is already running.");
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if (NextStep >= Steps.Count || Verdict is "FAIL" or "BLOCKED") return;
            var step = Steps[NextStep];
            if (step.RequiresAuthority && !authorityApproved) throw new UnauthorizedAccessException("Operator approval is required for this authority action.");
            Verdict = "RUNNING"; Log("GO", step.Title); Save();
            var stepWatch = Stopwatch.StartNew();
            try
            {
                await CheckExpired(); await step.Execute(); lifetime.Token.ThrowIfCancellationRequested(); await CheckExpired(); Log("DONE", step.Title); NextStep++;
                Verdict = NextStep == Steps.Count ? "PASS" : "READY";
            }
            catch (Exception e) { Verdict = e is DemoAssertionException ? "FAIL" : "BLOCKED"; Error = e.Message; Log(Verdict, e.GetType().Name + ": " + e.Message); throw; }
            finally { lock (trace) durations.Add(new { step = step.Title, elapsedMs = stepWatch.Elapsed.TotalMilliseconds, verdict = Verdict }); Save(); }
        }
        finally { stepGate.Release(); }
    }
    private void Build()
    {
        Add("Bootstrap ba DB seed", "S3 PrimaryReady, S1/S2 BackupReady; K=0", async () =>
        {
            await Environment.Recover("bootstrap", "Bootstrap", token: lifetime.Token); await Ready(3); await Snapshot("seed");
        }, true);
        switch (CaseId)
        {
            case "T07":
                Add("Gửi đồng thời hai bản cùng identity", "Hai kết nối dùng cùng owner/hash/payload/RequestId", async () =>
                {
                    var replies = await Task.WhenAll(Hold(3), Hold(3)); Evidence("concurrent-replies", replies);
                    Assert(replies.All(x => Status(x) is "FINAL" or "UNKNOWN"), "Unexpected duplicate response.");
                    await WaitStable(3, 1); var durable = await Result(3); Final(durable);
                    DemoEvidence.RequireDuplicateReplies(replies, durable); await OneEvent();
                }); break;
            case "T08":
                Add("Gửi lệnh gốc", "Một HOLD được FINAL", async () => { Final(await Hold(3)); await OneEvent(); });
                Add("Đổi ghế, giữ nguyên RequestId", "REQUEST_CONFLICT; không thêm event/result", async () =>
                {
                    var r = await Hold(3, 2); Evidence("conflict", r); Assert(Status(r) == "REJECTED" && r.GetProperty("error").GetString() == "REQUEST_CONFLICT", "Conflict was not rejected.");
                    var owner = await rpc.Client(3, new { type = "HOLD", tripId = 1, seatNo = 1 }, RequestId, owner: "B"); Evidence("owner-conflict", owner);
                    Assert(Status(owner) == "REJECTED" && owner.GetProperty("error").GetString() == "REQUEST_CONFLICT", "Owner conflict was not rejected."); await OneEvent();
                }); break;
            case "T10":
            case "T29":
                Add("Dừng sau LocalApplied, trước replication", "Hook đã chạm; local K=1, Stable=0", async () =>
                {
                    if (CaseId == "T29")
                    {
                        stableSeats = await rpc.Client(3, new { type = "GET_SEATS" });
                        DemoEvidence.ParseSeats(stableSeats.Value); Evidence("published-baseline", stableSeats.Value);
                    }
                    await rpc.Arm(3, RunId, "BeforeReplication", RequestId, mode: "Pause");
                    if (CaseId == "T10") { await rpc.Arm(3, RunId, "Append", RequestId, 1); await rpc.Arm(3, RunId, "Append", RequestId, 2); }
                    mutation = Hold(3); await Hook(3, "BeforeReplication"); await AssertUnstable();
                });
                if (CaseId == "T10")
                {
                    Add("Cho chạy tiếp nhưng chặn cả hai bản sao", "Không FINAL, Stable=0, lệnh mới không Apply", async () =>
                    {
                        await ReleasePoint(3, "BeforeReplication"); var r = await MutationOutcome(); Evidence("unknown", r); Assert(Status(r) != "FINAL", "FINAL without durable backup.");
                        await DemoEnvironment.Wait(async () =>
                        {
                            var state = await rpc.Status(3);
                            Assert(state.GetProperty("stableIndex").GetInt64() == 0, "Stable advanced while both APPEND paths were blocked.");
                            return state.GetProperty("role").GetString() == "BLOCKEDUNCERTAIN";
                        }, "Primary records uncertain replication", token: lifetime.Token);
                        await AssertUnstable(); var next = await rpc.Client(3, new { type = "HOLD", tripId = 1, seatNo = 2 }, Guid.NewGuid()); Evidence("next-command", next);
                        Assert(Status(next) != "FINAL", "Cluster accepted a new mutation while unstable.");
                        var sql = await Sql(3, "no-second-event"); Assert(sql.GetProperty("events").GetArrayLength() == 1, "A later command was applied.");
                    });
                    Add("Gỡ lỗi và tra lại cùng RequestId", "Background retry đưa K=1 thành Stable/FINAL", async () => { await rpc.Release(3, RunId); await WaitStable(3, 1, 40); Final(await Result(3)); });
                }
                else
                {
                    Add("Đọc ghế khi chưa Stable", "Không trả snapshot chứa HOLD vừa commit", async () =>
                    {
                        Guid correlation = Guid.Empty;
                        read = rpc.Client(3, new { type = "GET_SEATS" }, null, timeout: 2, onSent: id => correlation = id);
                        try
                        {
                            var reply = await read; Evidence("read-before-stable", reply);
                            if (Status(reply) == "FINAL") DemoEvidence.RequireSameSeats(stableSeats!.Value, reply);
                            else if (Status(reply) != "CLUSTER_NOT_READY") throw new InvalidOperationException("Read failed before a valid unstable-read observation.");
                        }
                        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
                        {
                            var observed = await rpc.Admin(3, new { type = "ADMIN_DEMO_STATUS", runId = RunId });
                            DemoEvidence.RequireReadObserved(observed, correlation); Evidence("read-reached-host", observed);
                            Evidence("read-before-stable", new { status = "TIMEOUT", correlationId = correlation, reason = "Host observed GET_SEATS while mutation was paused" });
                        }
                        await AssertUnstable();
                    });
                    Add("Cho replication tiếp tục", "FINAL rồi mới đọc được HELD hoặc expiry đã Stable", async () =>
                    {
                        await rpc.Release(3, RunId);
                        var outcome = await MutationOutcome();
                        await WaitStable(3, 1, 40);
                        Final(Status(outcome) == "FINAL" ? outcome : await Result(3));
                        var reply = await rpc.Client(3, new { type = "GET_SEATS" }); Evidence("read-after-stable", reply);
                        var board = DemoEvidence.ParseSeats(reply);
                        if (board.Seats.Single(s => s.SeatNo == 1).Status == SeatStatus.Held)
                            DemoEvidence.RequireHeldSeats(stableSeats!.Value, reply, expectedResult!.Value, "C");
                        else
                        {
                            var sql = await Sql(3, "expired-after-stable");
                            var expired = DemoEvidence.RequireSingleHoldWithOptionalExpiry(sql, Environment.Profile.DatasetId, RequestId)
                                ?? throw new DemoAssertionException("Available seat has no matching durable expiry event.");
                            DemoEvidence.RequireExpiredSeats(stableSeats!.Value, reply, expectedResult!.Value, expired.LogIndex);
                        }
                        await OneEvent();
                    });
                }
                break;
            case "T11":
                Add("Backup S1 commit nhưng không trả ACK", "SQL S1 có event, Primary chưa Stable", async () =>
                {
                    await rpc.Arm(1, RunId, "Ack", RequestId, 3); await rpc.Arm(3, RunId, "Append", RequestId, 2);
                    mutation = Hold(3); await Hook(1, "Ack"); var before = await Sql(1, "backup-committed"); expectedResult = StoredResult(before);
                    var reply = await MutationOutcome(); Evidence("missing-ack-response", reply); Assert(Status(reply) != "FINAL", "FINAL without receipt."); await AssertUnstable();
                });
                Add("Gỡ chặn ACK và replication", "Retry không Apply lần hai; cùng business result", async () =>
                {
                    await rpc.Release(3, RunId); await rpc.Release(1, RunId);
                    await WaitStable(3, 1, 40); Final(await Result(3));
                    foreach (int id in new[] { 1, 3 })
                    {
                        var sql = await Sql(id, "ack-restored");
                        DemoEvidence.RequireSingleHoldWithOptionalExpiry(sql, Environment.Profile.DatasetId, RequestId);
                        Assert(DemoEvidence.SameBusinessResult(StoredResult(sql), expectedResult!.Value),
                            "ACK retry changed the durable result.");
                    }
                });
                Add("Bắt kịp Backup S2 bị chặn riêng", "Ghi nhận độ trễ; Rejoin tường minh nếu cần; đủ ba bản sao", async () =>
                {
                    var before = await Snapshot("before-explicit-catchup");
                    bool lagging = before[1].GetProperty("audit").GetProperty("localAppliedIndex").GetInt64() <
                        before[2].GetProperty("audit").GetProperty("localAppliedIndex").GetInt64();
                    Evidence("catchup-policy", new { lagging, automaticRepairInFinalAudit = false });
                    if (lagging) await Environment.Recover("t11-rejoin-s2", "Rejoin", 3, 2, token: lifetime.Token);
                    await OneEvent();
                }); break;
            case "T16":
                Add("Giữ FINAL sau khi đã có receipt", "SQL có kết quả; response chưa gửi tới client", async () =>
                {
                    await rpc.Arm(3, RunId, "BeforeFinalResponse", RequestId, mode: "Pause"); mutation = Hold(3);
                    await Hook(3, "BeforeFinalResponse"); expectedResult = StoredResult(await Sql(3, "before-crash")); await WaitStable(3, 1);
                    Assert(!mutation.IsCompleted, "Client already received its response.");
                });
                Add("Crash Primary S3", "Process S3 đã dừng; không dùng timeout làm fence", async () =>
                {
                    handover = new(Environment, Folder, message => Log("HOST", message));
                    var receipt = await handover.Crash(lifetime.Token, () => mutation is { IsCompleted: false });
                    Evidence("fence", receipt);
                    try { await mutation!; throw new DemoAssertionException("Response unexpectedly delivered."); }
                    catch (Exception e) when (e is IOException or OperationCanceledException or System.Net.Sockets.SocketException) { }
                });
                PromotionSteps(); break;
            case "T17":
                Add("Worker lưu pending và gửi HOLD", "Host dừng trước response FINAL; pending đã ghi bền", async () =>
                {
                    await rpc.Arm(3, RunId, "BeforeFinalResponse", RequestId, mode: "Pause");
                    DemoEnvironment.Check(await rpc.Agent(3, new { type = "START_WORKER", job = new WorkerJob(RunId, RequestId, "Send") }));
                    await Hook(3, "BeforeFinalResponse"); expectedResult = StoredResult(await Sql(3, "committed-before-client-crash"));
                    var pending = await rpc.Agent(3, new { type = "WORKER_EVIDENCE", runId = RunId }); Evidence("worker-pending", pending); Assert(pending.GetProperty("pendingSaved").GetBoolean(), "Worker did not persist pending before send.");
                });
                Add("Dừng Worker và làm mất response", "Process client cũ dừng; giữ nguyên pending", async () =>
                { await Agent(3, "STOP_WORKER"); await rpc.Release(3, RunId); });
                Add("Mở Worker và resolve pending cũ", "Cùng RequestId và ReservationId; không tạo event mới", async () =>
                {
                    DemoEnvironment.Check(await rpc.Agent(3, new { type = "START_WORKER", job = new WorkerJob(RunId, RequestId, "Resolve") }));
                    JsonElement r = default;
                    await DemoEnvironment.Wait(async () => { var e = await rpc.Agent(3, new { type = "WORKER_EVIDENCE", runId = RunId }); r = e.GetProperty("resolved"); return r.ValueKind != JsonValueKind.Null; }, "SDK pending recovery", token: lifetime.Token);
                    Evidence("sdk-recovered", r);
                    Assert(r.GetProperty("requestId").GetGuid() == RequestId && DemoEvidence.SameBusinessResult(r.GetProperty("result"), expectedResult!.Value), "SDK restored a different result."); await OneEvent();
                }); break;
            case "T18":
                Add("Làm S2 chậm nhưng giữ S2 sống", "S3/S1 K=1; S2 K=0, vẫn BackupReady", async () =>
                {
                    await rpc.Arm(3, RunId, "Append", RequestId, 2); Final(await Hold(3));
                    var s = await rpc.Status(2); Evidence("stale-candidate-status", s); Assert(s.GetProperty("role").GetString() == "BACKUPREADY" && s.GetProperty("localAppliedIndex").GetInt64() == 0, "Candidate is not alive and stale.");
                    var newer = await Sql(1, "newer-survivor"); Assert(newer.GetProperty("events").GetArrayLength() == 1, "Survivor S1 lacks FINAL event.");
                });
                Add("Crash S3, giữ cả S1/S2 sống", "Bully chọn candidate S2; S2 chưa được cấp quyền", async () =>
                { Evidence("fence", await Agent(3, "CRASH_HOST")); await Candidate(); });
                PromotionSteps(); break;
            case "T20":
                Add("Crash Backup S1", "S3/S2 tiếp tục phục vụ", async () => { await Agent(1, "CRASH_HOST"); Final(await Hold(3)); Evidence("healthy-pair", await rpc.Status(3)); });
                Add("Mở lại S1", "S1 Recovering, chưa tự phục vụ", async () => { await Agent(1, "START_HOST"); await DemoEnvironment.Wait(async () => { var s = await rpc.Status(1); return s.GetProperty("role").GetString() == "RECOVERING"; }, "Backup restart", token: lifetime.Token); });
                Add("Rejoin S1", "Replay và audit trước khi mở BackupReady", async () => { await Environment.Recover("rejoin-s1", "Rejoin", 3, 1, token: lifetime.Token); await Ready(3); }); break;
            case "T22":
                Add("Chặn heartbeat S3, không dừng S3", "Candidate S2 xuất hiện nhưng authority vẫn là S3", async () =>
                { await rpc.Arm(3, RunId, "Heartbeat", peer: 1); await rpc.Arm(3, RunId, "Heartbeat", peer: 2); await Candidate(); var s = await rpc.Status(3); Evidence("old-writer-alive", s); Assert(s.GetProperty("acceptedLeaderId").GetInt32() == 3, "Authority changed without fence."); });
                Add("Thử promotion thiếu fence", "Bị từ chối; không có writer S2", async () =>
                {
                    try { await Environment.Recover("promotion-without-fence", "Promotion", token: lifetime.Token); throw new DemoAssertionException("Promotion accepted without fence."); }
                    catch (DemoRecoveryException e) { Assert(e.Reason.Contains("Promotion requires verified physical fencing", StringComparison.Ordinal), "Promotion failed for an unrelated reason: " + e.Reason); Environment.ClearExpectedRejection(); }
                    var statuses = await Task.WhenAll(rpc.Status(1), rpc.Status(2), rpc.Status(3)); Evidence("after-refused-promotion", statuses);
                    Assert(statuses.All(s => s.GetProperty("acceptedLeaderId").GetInt32() == 3) && statuses.Count(s => s.GetProperty("role").GetString() == "PRIMARYREADY") <= 1, "Unauthorized writer detected.");
                    var process = await rpc.Agent(3, new { type = "STATUS" }); Assert(process.GetProperty("hostAlive").GetBoolean(), "Old primary was stopped; not T22.");
                });
                Add("Gỡ lỗi và khôi phục hai Backup", "Giữ authority S3, không reset SQL", async () =>
                {
                    await rpc.Release(3, RunId);
                    foreach (var id in new[] { 1, 2 }) { await Agent(id, "STOP_HOST"); await Agent(id, "START_HOST"); await DemoEnvironment.Wait(async () => { await rpc.Status(id); return true; }, "Backup TLS restart", token: lifetime.Token); await Environment.Recover("restore-s" + id, "Rejoin", 3, id, token: lifetime.Token); }
                    await Ready(3);
                }); break;
        }
        Add("Đối chiếu cuối ca và xuất bằng chứng", "Ba node cùng K/hash/digest, local oracle hợp lệ", async () =>
        {
            var observed = await DemoStatusObservation.ReadAsync(token => rpc.Status(3, token), lifetime.Token);
            Evidence("final-authority-status", observed);
            int primary = observed.GetProperty("acceptedLeaderId").GetInt32();
            await Ready(primary);
            Evidence("final-audit-policy", new { readOnly = true, automaticRejoin = false,
                note = "Compare natural convergence after the scenario's explicit recovery steps; never repair before deciding PASS." });
            JsonElement[] snapshots = [];
            await DemoEnvironment.Wait(async () =>
            {
                snapshots = await Snapshot("final");
                var samples = snapshots.Select(x => x.GetProperty("audit")).ToArray();
                Assert(samples.All(a => a.GetProperty("matchesHistory").GetBoolean()), "SQL oracle mismatch.");
                foreach (var group in samples.GroupBy(a => a.GetProperty("localAppliedIndex").GetInt64()))
                    Assert(group.Select(a => a.GetProperty("headHash").GetString()).Distinct().Count() == 1 &&
                        group.Select(a => a.GetProperty("digest").GetString()).Distinct().Count() == 1,
                        "Same K but different hash/digest.");
                return samples.Select(a => a.GetProperty("localAppliedIndex").GetInt64()).Distinct().Count() == 1;
            }, "Replicas converge", 40, token: lifetime.Token);
            var audits = snapshots.Select(x => x.GetProperty("audit")).ToArray();
            Assert(audits.All(a => a.GetProperty("matchesHistory").GetBoolean()), "SQL oracle mismatch.");
            Assert(audits.Select(a => a.GetProperty("localAppliedIndex").GetInt64()).Distinct().Count() == 1 &&
                audits.Select(a => a.GetProperty("headHash").GetString()).Distinct().Count() == 1 &&
                audits.Select(a => a.GetProperty("digest").GetString()).Distinct().Count() == 1, "Replicas have different K/hash/digest.");
            foreach (var snapshot in snapshots)
            {
                if (CaseId == "T22")
                    Assert(snapshot.GetProperty("events").GetArrayLength() == 0 && snapshot.GetProperty("results").GetArrayLength() == 0 &&
                        snapshot.GetProperty("reservations").GetArrayLength() == 0 && snapshot.GetProperty("tickets").GetArrayLength() == 0 &&
                        snapshot.GetProperty("audit").GetProperty("localAppliedIndex").GetInt64() == 0,
                        "Refused promotion created business data.");
                else
                {
                    DemoEvidence.RequireSingleHoldWithOptionalExpiry(snapshot, Environment.Profile.DatasetId, RequestId);
                    Assert(expectedResult is not null && DemoEvidence.SameBusinessResult(StoredResult(snapshot), expectedResult.Value),
                        "Observed FINAL differs from SQL's original result.");
                }

            }
            Cleanup = "READY_FOR_NEXT_CASE";
        });
    }
    private void PromotionSteps()
    {
        Add("Đối soát survivor và cấp Primary S2", "Xác nhận fence; audit/replay trước khi S2 READY", async () =>
        {
            await Candidate(); var fence = await rpc.Agent(3, new { type = "STATUS" }); Assert(!fence.GetProperty("hostAlive").GetBoolean(), "Primary S3 is not fenced.");
            var fencePath = Path.Combine(Folder, "fence.json"); var receipt = DemoJson.Read<JsonElement>(fencePath);
            Assert(receipt.GetProperty("status").GetString() == "OK" && receipt.GetProperty("fenced").GetBoolean() && receipt.GetProperty("process").ValueKind == JsonValueKind.Object, "Missing successful physical process-stop receipt.");
            string reference = handover is null ? DemoEvidence.FenceReference(fencePath) : await handover.VerifyStopped(lifetime.Token);
            Evidence("fence-reference", new { reference, path = fencePath, RunId, Environment.Profile.DatasetId });
            await Environment.Recover("promotion-s2", "Promotion", candidate: 2, fence: reference, token: lifetime.Token);
            await WaitStable(2, 1); Final(await Result(2));
        }, true);
        Add("Mở và Rejoin S3", "S3 nhận authority mới và trở thành Backup", async () =>
        { await Agent(3, "START_HOST"); await DemoEnvironment.Wait(async () => { await rpc.Status(3); return true; }, "S3 restart", token: lifetime.Token); await Environment.Recover("rejoin-old-s3", "Rejoin", 2, 3, token: lifetime.Token); await Ready(2); });
    }
    private string WorkerFolder => Path.Combine(Environment.Profile.Root, "workers", RunId.ToString("N"));
    private Task<JsonElement> Hold(int node, int seat = 1)
    {
        Evidence("submitted-command", new { RequestId, owner = "C", tripId = 1, seatNo = seat, commandHash = BookingCanonical.CommandHash(Environment.Profile.DatasetId, "C", new(BookingAction.Hold, 1, seat, null)) });
        return rpc.Client(node, new { type = "HOLD", tripId = 1, seatNo = seat, reservationId = (Guid?)null }, RequestId, timeout: options.MutationTimeoutSeconds);
    }
    private async Task<JsonElement> MutationOutcome()
    {
        try { return await (mutation ?? throw new InvalidOperationException("No original mutation exists.")); }
        catch (Exception e) when (!lifetime.IsCancellationRequested && e is OperationCanceledException or IOException or System.Net.Sockets.SocketException)
        {
            var unknown = DemoJson.Element(new { status = "UNKNOWN", requestId = RequestId, reason = e.GetType().Name });
            Evidence("original-mutation-unknown", unknown); return unknown;
        }
    }
    private Task<JsonElement> Result(int node) => rpc.Client(node, new { type = "GET_RESULT", requestId = RequestId, commandHash = BookingCanonical.CommandHash(Environment.Profile.DatasetId, "C", new(BookingAction.Hold, 1, 1, null)) }, RequestId);
    private static string? Status(JsonElement r) => r.GetProperty("status").GetString();
    private void Final(JsonElement reply)
    {
        Evidence("final-result", reply); Assert(Status(reply) == "FINAL", "Expected FINAL."); var result = reply.GetProperty("result");
        if (expectedResult is { } old) Assert(DemoEvidence.SameBusinessResult(old, result), "Business result changed across retry/recovery."); expectedResult = result.Clone();
    }
    private static void Assert(bool ok, string why) { if (!ok) throw new DemoAssertionException(why); }
    private async Task<JsonElement> Agent(int id, string type) { var r = await rpc.Agent(id, new { type }); DemoEnvironment.Check(r); return r; }
    private async Task<JsonElement> Sql(int id, string name)
    { var r = await Agent(id, "SQL"); Evidence(name + "-s" + id, r); return r; }
    private async Task<JsonElement[]> Snapshot(string name) => await Task.WhenAll(Enumerable.Range(1, 3).Select(i => Sql(i, name)));
    private JsonElement StoredResult(JsonElement sql)
    {
        var r = sql.GetProperty("results").EnumerateArray().Single(x => x.GetProperty("RequestId").GetGuid() == RequestId);
        return JsonDocument.Parse(Convert.FromBase64String(r.GetProperty("ResultPayloadBytes").GetString()!)).RootElement.Clone();
    }
    private async Task OneEvent()
    {
        await DemoEnvironment.Wait(async () =>
        {
            var rows=await Snapshot("one-event");
            var counts=rows.Select(s=>(Events:s.GetProperty("events").EnumerateArray().Count(e=>e.GetProperty("RequestId").GetGuid()==RequestId),
                Results:s.GetProperty("results").EnumerateArray().Count(e=>e.GetProperty("RequestId").GetGuid()==RequestId))).ToArray();
            Assert(counts.All(c=>c.Events<=1 && c.Results<=1),"Duplicate durable event/result for RequestId.");
            return counts.All(c=>c.Events==1 && c.Results==1);
        },"All three replicas contain the single request result",40,token:lifetime.Token);
    }
    private async Task Ready(int primary) => await DemoEnvironment.Wait(async () =>
    {
        var s = await Task.WhenAll(Enumerable.Range(1, 3).Select(i => rpc.Status(i)));
        return s.All(r => r.GetProperty("acceptedLeaderId").GetInt32() == primary && r.GetProperty("sqlHealthy").GetBoolean() &&
            r.GetProperty("role").GetString() == (r.GetProperty("nodeId").GetInt32() == primary ? "PRIMARYREADY" : "BACKUPREADY"));
    }, "Cluster READY", token: lifetime.Token);
    private async Task WaitStable(int node, long index, int seconds = 20) => await DemoEnvironment.Wait(async () =>
    { var s = await rpc.Status(node); return s.GetProperty("stableIndex").GetInt64() >= index && s.GetProperty("role").GetString() == "PRIMARYREADY"; }, "Stable index", seconds, token: lifetime.Token);
    private async Task AssertUnstable()
    {
        var s = await rpc.Status(3); Evidence("unstable-status", s);
        Assert(s.GetProperty("localAppliedIndex").GetInt64() == 1 && s.GetProperty("stableIndex").GetInt64() == 0, "LocalApplied/Stable boundary not reached.");
    }
    private async Task Hook(int node, string point) => await DemoEnvironment.Wait(async () =>
    {
        var s = await rpc.Admin(node, new { type = "ADMIN_DEMO_STATUS", runId = RunId }); Evidence("hooks-s" + node, s);
        return s.GetProperty("rules").EnumerateArray().Any(r => r.GetProperty("rule").GetProperty("point").GetString() == point && r.GetProperty("hits").GetInt64() > 0);
    }, "Fault hook " + point, token: lifetime.Token);
    private async Task ReleasePoint(int node, string point)
    { var r = await rpc.Admin(node, new { type = "ADMIN_DEMO_RELEASE", runId = RunId, point }); DemoEnvironment.Check(r); }
    private async Task Candidate() => await DemoEnvironment.Wait(async () =>
    {
        var s = await rpc.Status(2); Evidence("candidate-s2", s);
        return s.TryGetProperty("electionCandidateId", out var c) && c.ValueKind == JsonValueKind.Number && c.GetInt32() == 2;
    }, "Bully candidate S2", 30, token: lifetime.Token);
    private async Task Renew()
    {
        try { while (!lifetime.IsCancellationRequested) { await Task.Delay(TimeSpan.FromSeconds(10), lifetime.Token); foreach (var n in Environment.Profile.Nodes) { try { await rpc.Admin(n.Id, new { type = "ADMIN_DEMO_RENEW", runId = RunId }, lifetime.Token); } catch (Exception) { } } } }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
    private async Task CheckExpired()
    {
        await Task.WhenAll(Environment.Profile.Nodes.Select(async n =>
        {
            JsonElement status;
            try { status = await rpc.Admin(n.Id, new { type = "ADMIN_DEMO_STATUS", runId = RunId }, lifetime.Token, timeout: 2); }
            catch (Exception) when (!lifetime.IsCancellationRequested) { return; }
            if (status.TryGetProperty("events", out var events) && events.EnumerateArray().Any(e => e.GetProperty("category").GetString() == "demo_lease_expired" && e.GetProperty("runId").GetGuid() == RunId))
                throw new InvalidOperationException("Fault lease expired; this run is BLOCKED. Preserve evidence.");
        }));
    }
    private readonly object evidenceGate = new();
    private void Evidence(string name, object value)
    {
        lock (evidenceGate)
        {
            DemoJson.Save(Path.Combine(Folder, name + ".json"), value);
            File.AppendAllText(Path.Combine(Folder, "observations.jsonl"), JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, name, value }) + "\n", new UTF8Encoding(false));
        }
    }
    private void Log(string phase, string message) { lock (trace) trace.Add(new { utc = DateTimeOffset.UtcNow, phase, message }); Changed?.Invoke(phase + " · " + message); }
    public void Save()
    {
        object[] events; lock (trace) events = trace.ToArray();
        var report = new
        {
            mode = Environment.Profile.Mode,
            sameMachine = Environment.Profile.Mode == "LOCAL" ? (bool?)true : null,
            sameSqlInstance = Environment.Profile.Mode == "LOCAL" ? (bool?)true : null,
            Environment.Profile.DatasetId,
            Environment.Profile.ProfileId,
            caseId = CaseId,
            runId = RunId,
            requestId = RequestId,
            mutationTimeoutSeconds = options.MutationTimeoutSeconds,
            nextStep = NextStep,
            verdict = Verdict,
            cleanup = Cleanup,
            error = Error,
            sourceManifest = Path.Combine(Environment.Profile.Root, "source-manifest.json"),
            steps = Steps.Select(s => new { s.Title, s.Expected, s.RequiresAuthority }),
            events,
            durations = durations.ToArray()
        };
        Evidence("report", report);
        var html = "<!doctype html><meta charset='utf-8'><title>" + DisplayId + "</title><style>body{font:16px Segoe UI;max-width:1000px;margin:40px auto}pre{white-space:pre-wrap;background:#f4f6fa;padding:20px}</style><h1>" + DisplayId + " — " + WebUtility.HtmlEncode(Names[CaseId]) + "</h1><p>Mã kỹ thuật trong log và thư mục bằng chứng: <code>" + CaseId + "</code></p><p>" + (Environment.Profile.Mode == "LOCAL" ? "LOCAL · ba tiến trình · chung máy và SQL instance" : "LAN · agent từng node · SQL local từng máy; nếu chạy mô phỏng cùng máy phải ghi rõ trong báo cáo") + "</p><pre>" + WebUtility.HtmlEncode(JsonSerializer.Serialize(report, DemoJson.Options)) + "</pre>";
        File.WriteAllText(Path.Combine(Folder, "report.html"), html, new UTF8Encoding(false));
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); await renew;
        await stepGate.WaitAsync();
        try
        {
            var cleanup = new DemoRpc(Environment.Profile);
            await Task.WhenAll(Environment.Profile.Nodes.Select(async n => { try { await cleanup.Release(n.Id, RunId, timeout: 2); } catch (Exception) { } }));
            if (mutation is not null) { try { await mutation; } catch (Exception) { } }
            if (read is not null) { try { await read; } catch (Exception) { } }
            if (Verdict is "RUNNING" or "READY") { Verdict = "BLOCKED"; Error = "Run interrupted; retain request/checkpoint and evidence."; }
            Cleanup = "FAULTS_RELEASE_ATTEMPTED"; Save();
        }
        finally { stepGate.Release(); }
    }
}
