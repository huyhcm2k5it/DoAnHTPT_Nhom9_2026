using System.Text.Json;
using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Contracts;
using De6.Transport.Tcp;

namespace De6.Server.Host;

/// <summary>Only the separately pinned operator certificate can enter the administrative path.</summary>
internal sealed class RecoveryAdminDispatcher(HostPersistence persistence,
    Func<int, object, CancellationToken, Task<ClientEnvelope>> exchange, string archiveDirectory)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Guid? _run;
    private RecoveryContext? _sourceContext;
    private VerifiedRecoveryHistory? _frozenHistory;
    private ClusterControl Control => persistence.Control;

    internal async Task HandleConnectionAsync(IFrameChannel channel, string operatorId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var request = WireCodec.DeserializeEnvelope(await channel.ReadFrameAsync(token));
            JsonElement reply;
            await _gate.WaitAsync(token);
            try
            {
                if (request.ProtocolVersion != 1 || request.DatasetId != Control.Snapshot.DatasetId || request.SenderId != 0)
                    throw new UnauthorizedAccessException("Invalid administrative envelope.");
                reply = await DispatchAsync(request.Payload, operatorId, token);
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
                StoreRejectedException or StorageUncertainException or ArgumentException or JsonException or KeyNotFoundException or IOException)
            {
                reply = RecoveryWire.Element(new { status = "REJECTED", error = e.Message });
            }
            finally { _gate.Release(); }
            // Outside _gate so the operator can release the hook while this reply is paused.
            if (DemoFaults.Enabled && request.Payload.GetProperty("type").GetString() == "ADMIN_STAGE" &&
                reply.GetProperty("status").GetString() == "OK")
                await DemoFaults.HitAsync("AfterRecoveryStage", request.Payload.GetProperty("runId").GetGuid(), null, token);
            var response = new ClientEnvelope(1, request.DatasetId, Guid.NewGuid(), request.CorrelationId,
                Control.Snapshot.NodeId, reply, request.RequestId);
            await channel.WriteFrameAsync(WireCodec.SerializeEnvelope(response), token);
        }
    }

    private async Task<JsonElement> DispatchAsync(JsonElement p, string operatorId, CancellationToken token)
    {
        string action = p.GetProperty("type").GetString()!;
        if (action.StartsWith("ADMIN_DEMO_", StringComparison.Ordinal)) return DemoFaults.Control(p);
        Guid run = p.GetProperty("runId").GetGuid();
        if (action == "ADMIN_FREEZE" && Control.Snapshot.Role is
            (ServingRole.PrimaryReady or ServingRole.BackupReady or ServingRole.BackupUnavailable))
        {
            _run = null;
            _sourceContext = null;
            _activatedReadback = null;
        }
        if (run == Guid.Empty || _run is { } previous && previous != run)
            throw new InvalidOperationException("Another recovery run owns this node.");
        if (action == "ADMIN_FREEZE")
        {
            _run = run;
            _activatedReadback = null;
            await Control.BeginMaintenanceAsync(Control.Snapshot.LastAppliedIndex, token);
            var active = await persistence.Store.ReadActiveRecoveryManifestAsync(token);
            if (active is not null && active.RunId != run)
            {
                _run = active.RunId;
                throw new InvalidOperationException("Resume the durable unfinished recovery run first.");
            }
            var history = await persistence.Store.GetVerifiedRecoveryHistoryAsync(Control.Snapshot.LastAppliedIndex, token);
            _frozenHistory = history;
            var summary = new RecoveryHistorySummary(run, history.NodeId, history.DatasetId, history.SchemaVersion,
                history.AcceptedAuthority, history.LastAppliedIndex, history.HeadHash, history.BusinessDigest,
                history.AuditVerified, history.Frozen, history.Checkpoints.Count);
            return RecoveryWire.Element(new { status = "OK", summary });
        }
        RequireRun(run);
        if (action == "ADMIN_HISTORY_PAGE")
        {
            var history = _frozenHistory ?? throw new InvalidOperationException("Freeze before reading history pages.");
            long index = p.GetProperty("index").GetInt64();
            long start = p.GetProperty("startIndex").GetInt64();
            if (Control.Snapshot.Role != ServingRole.Maintenance || Control.Snapshot.LastAppliedIndex != index ||
                history.LastAppliedIndex != index || start < 0 || start >= history.Checkpoints.Count)
                throw new InvalidDataException("History page does not match the frozen prefix.");
            var page = new RecoveryCheckpointPage(run, history.NodeId, history.DatasetId, index, start,
                history.Checkpoints.Skip(checked((int)start)).Take(PagingLimits.RecoveryCheckpoints).ToArray());
            var reply = RecoveryWire.Element(new { status = "OK", page });
            if (JsonSerializer.SerializeToUtf8Bytes(reply).Length > PagingLimits.TargetPayloadBytes)
                throw new InvalidDataException("Checkpoint page exceeds the wire budget.");
            return reply;
        }
        if (action == "ADMIN_REPAIR")
        {
            var plan = RecoveryWire.Read<ArchiveRepairPlan>(p.GetProperty("plan"));
            if (plan.RunId != run || plan.OperatorId != operatorId || plan.NodeId != Control.Snapshot.NodeId)
                throw new UnauthorizedAccessException("Repair must name this run, node and authenticated operator.");
            Directory.CreateDirectory(archiveDirectory);
            string archive = Path.Combine(Path.GetFullPath(archiveDirectory), $"s{plan.NodeId}-{run:N}.archive.json");
            var receipt = await persistence.Store.ArchiveAndResetForRepairAsync(plan, archive, token);
            _activatedReadback = null;
            return RecoveryWire.Element(new { status = "OK", receipt });
        }
        if (action == "ADMIN_CONTEXT")
        {
            var context = RecoveryWire.Read<RecoveryContext>(p.GetProperty("context"));
            if (context.RunId != run || context.DatasetId != Control.Snapshot.DatasetId)
                throw new InvalidDataException("Recovery context does not match this run.");
            if (context.TargetNodeId == Control.Snapshot.NodeId)
                Control.InstallRecoveryContext(context, DateTimeOffset.UtcNow.AddMinutes(10));
            else if (context.SourceNodeId == Control.Snapshot.NodeId)
            {
                var history = await persistence.Store.GetVerifiedRecoveryHistoryAsync(context.TargetIndex, token);
                if (context.BaseIndex < 0 || context.BaseIndex > context.TargetIndex ||
                    !history.HeadHash.Span.SequenceEqual(context.HeadHash.Span) ||
                    !history.Checkpoints[checked((int)context.BaseIndex)].HeadHash.Span.SequenceEqual(context.BaseHash.Span))
                    throw new InvalidDataException("Source context does not match the frozen history.");
                _sourceContext = context;
            }
            else throw new UnauthorizedAccessException("Node is not a replay participant.");
        }
        else if (action == "ADMIN_REPLAY")
        {
            var context = _sourceContext ?? throw new InvalidOperationException("Install a source context first.");
            long cursor = context.BaseIndex;
            while (cursor < context.TargetIndex)
            {
                var entries = await persistence.Store.ExportRecoveryBatchAsync(context.TargetIndex, cursor, 64, token);
                foreach (var entry in entries)
                {
                    using var document = JsonDocument.Parse(WireCodec.EncodePersistedEvent(entry));
                    var response = await exchange(context.TargetNodeId, new { type = "RECOVERY_REPLAY", runId = run,
                        context, entry = document.RootElement.Clone() }, token);
                    if (response.Payload.GetProperty("status").GetString() != "OK")
                        throw new InvalidDataException("Replay target rejected the event; keep both nodes closed.");
                    var receipt = WireCodec.DecodeAppliedReceipt(response.Payload.GetProperty("receipt"));
                    if (receipt.NodeId != context.TargetNodeId || receipt.RecoveryRunId != run ||
                        receipt.LogIndex != entry.LogIndex || receipt.EventId != entry.EventId ||
                        receipt.EventEpoch != entry.Epoch || receipt.AuthorityEpoch != context.TargetEpoch ||
                        !receipt.EventHash.Span.SequenceEqual(entry.EventHash.Span))
                        throw new InvalidDataException("Replay ACK does not match the historical event.");
                    cursor = entry.LogIndex;
                }
            }
        }
        else if (action is "ADMIN_STAGE" or "ADMIN_COMPLETE" or "ADMIN_ACTIVATE")
        {
            var manifest = RecoveryWire.Unpack(RecoveryWire.Read<ManifestData>(p.GetProperty("manifest")));
            if (manifest.RunId != run || manifest.DatasetId != Control.Snapshot.DatasetId)
                throw new InvalidDataException("Manifest does not match the admitted run.");
            FenceEvidence? fence = manifest.Kind == RecoveryRunKind.Promotion
                ? new(manifest.PreviousAuthority!.LeaderId, manifest.FenceEvidenceReference!, operatorId) : null;
            var verifier = new OperatorFenceVerifier(operatorId, manifest.FenceEvidenceReference ?? "");
            if (fence is not null && manifest.FenceOperatorId != operatorId)
                throw new UnauthorizedAccessException("Fence evidence must name the authenticated operator.");
            if (action == "ADMIN_STAGE") await persistence.Store.PersistRecoveryManifestAsync(manifest, token);
            else if (action == "ADMIN_COMPLETE") await persistence.Store.CompleteRecoveryManifestAsync(manifest, token);
            else
            {
                var reports = new List<RecoveryManifestReadback>();
                foreach (int id in manifest.ParticipantNodeIds)
                {
                    RecoveryManifestReadback report;
                    if (id == Control.Snapshot.NodeId)
                        report = await persistence.Store.ReadRecoveryManifestAsync(run, manifest.TargetIndex, token)
                            ?? throw new InvalidDataException("Missing local manifest.");
                    else
                    {
                        var response = await exchange(id, new { type = "RECOVERY_READBACK", runId = run,
                            index = manifest.TargetIndex }, token);
                        if (response.Payload.GetProperty("status").GetString() != "OK")
                            throw new InvalidDataException("Missing peer readback.");
                        report = RecoveryWire.Unpack(RecoveryWire.Read<ReadbackData>(response.Payload.GetProperty("readback")));
                    }
                    if (!report.IsCompleted || report.NodeId != id) throw new InvalidDataException("Participant is not durably complete.");
                    reports.Add(report);
                    if (id == Control.Snapshot.NodeId) _activatedReadback = report;
                }
                var authorization = RecoveryManifestReadbackVerifier.Verify(manifest, reports, fence, verifier);
                Control.ApplyVerifiedActivation(authorization);
                _sourceContext = null;
                // Retain RunId so the other participant can read back during activation.
            }
        }
        else if (action == "ADMIN_READBACK")
        {
            var report = await ReadbackAsync(run, p.GetProperty("index").GetInt64(), token);
            return RecoveryWire.Element(new { status = "OK", readback = RecoveryWire.Pack(report) });
        }
        else throw new InvalidDataException("Unknown administrative action.");
        return RecoveryWire.Element(new { status = "OK" });
    }

    internal async Task<string?> HandlePeerAsync(string type, ClientEnvelope request,
        AuthenticatedPeerIdentity peer, CancellationToken token)
    {
        if (type is not ("RECOVERY_REPLAY" or "RECOVERY_READBACK")) return null;
        await _gate.WaitAsync(token);
        try
        {
            var p = request.Payload;
            Guid run = p.GetProperty("runId").GetGuid();
            RequireRun(run);
            if (type == "RECOVERY_REPLAY")
            {
                var context = RecoveryWire.Read<RecoveryContext>(p.GetProperty("context"));
                if (context.RunId != run) throw new UnauthorizedAccessException("Replay run mismatch.");
                var entry = WireCodec.DecodePersistedEvent(p.GetProperty("entry"));
                var receipt = await persistence.Store.ApplyReplayEntryAsync(entry, peer, context, token);
                return WireCodec.CreateAckAppliedPayloadJson("OK", receipt);
            }
            var report = await ReadbackAsync(run, p.GetProperty("index").GetInt64(), token);
            if (!report.Manifest.ParticipantNodeIds.Contains(peer.NodeId))
                throw new UnauthorizedAccessException("Peer is not a manifest participant.");
            return JsonSerializer.Serialize(new { status = "OK", readback = RecoveryWire.Pack(report) }, RecoveryWire.Json);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or UnauthorizedAccessException or StoreRejectedException)
        { return JsonSerializer.Serialize(new { status = "REJECTED", error = e.Message }); }
        finally { _gate.Release(); }
    }

    private void RequireRun(Guid run)
    {
        if (_run != run) throw new UnauthorizedAccessException("Freeze this node under the same RunId first.");
    }

    private async Task<RecoveryManifestReadback> ReadbackAsync(Guid run, long index, CancellationToken token)
    {
        // SQL readback needs maintenance. Once activated, only return the previously verified
        // immutable manifest readback cached below; never refreeze a serving node for a peer.
        if (_activatedReadback is { } cached && cached.Manifest.RunId == run && cached.LastAppliedIndex == index)
            return cached;
        var report = await persistence.Store.ReadRecoveryManifestAsync(run, index, token)
            ?? throw new InvalidDataException("Manifest not found.");
        if (report.IsCompleted) _activatedReadback = report;
        return report;
    }
    private RecoveryManifestReadback? _activatedReadback;
}
