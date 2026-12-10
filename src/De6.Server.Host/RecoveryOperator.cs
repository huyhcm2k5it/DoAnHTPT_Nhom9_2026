using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using De6.Cluster.Control;
using De6.Contracts;
using De6.Transport.Tcp;

namespace De6.Server.Host;

internal sealed record RecoveryOperatorRequest(Guid RunId, string Kind, int[] Participants,
    string AdminCertificatePath, string OperatorId, Dictionary<int, string> ServerPins,
    int CandidateNodeId = 0, int SourceNodeId = 0, int ReturningNodeId = 0, string? FenceEvidenceReference = null,
    ArchiveRepairPlan? RepairPlan = null);
internal sealed record RecoveryCheckpoint(ManifestData Manifest, RecoveryContext? ReplayContext);

/// <summary>Runs on the operator's computer. All storage work stays inside the participant Hosts.</summary>
internal static class RecoveryOperator
{
    internal static async Task RunAsync(ServerOptions cluster, string requestPath, CancellationToken token,
        Func<string, int, Task>? afterAction = null)
    {
        var request = JsonSerializer.Deserialize<RecoveryOperatorRequest>(await File.ReadAllTextAsync(requestPath, token), RecoveryWire.Json)
            ?? throw new InvalidDataException("Missing recovery request.");
        if (request.RunId == Guid.Empty || string.IsNullOrWhiteSpace(request.Kind) || request.Participants is null ||
            request.Participants.Length is < 1 or > 3 ||
            request.Participants.Distinct().Count() != request.Participants.Length ||
            request.Participants.Any(id => id is < 1 or > 3) || request.ServerPins is null ||
            !cluster.Nodes.All(node => request.ServerPins.ContainsKey(node.NodeId)) ||
            string.IsNullOrWhiteSpace(request.OperatorId)) throw new InvalidDataException("Invalid recovery participants or pins.");
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(request.AdminCertificatePath,
            Environment.GetEnvironmentVariable("DE6_ADMIN_CERTIFICATE_PASSWORD"),
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet);
        if (!certificate.HasPrivateKey) throw new InvalidDataException("An operator certificate with a private key is required.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        token = deadline.Token;
        string checkpointPath = Path.GetFullPath(requestPath) + ".checkpoint.json";
        var histories = new List<VerifiedRecoveryHistory>();
        foreach (int id in request.Participants)
        {
            var history = await FreezeAndReadHistory(id);
            if (history.NodeId != id || history.DatasetId != cluster.DatasetId)
                throw new InvalidDataException("Frozen history identity does not match the authenticated endpoint.");
            histories.Add(history);
        }
        await File.WriteAllBytesAsync(Path.GetFullPath(requestPath) + ".histories.json",
            JsonSerializer.SerializeToUtf8Bytes(histories.Select(RecoveryWire.Pack).ToArray(), RecoveryWire.Json), token);
        if (request.Kind.Equals("Inspect", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"Participants frozen under {request.RunId:N}. Evidence: {Path.GetFullPath(requestPath)}.histories.json. Continue the intended recovery with this RunId.");
            return;
        }
        RecoveryCheckpoint checkpoint;
        if (File.Exists(checkpointPath))
        {
            checkpoint = JsonSerializer.Deserialize<RecoveryCheckpoint>(await File.ReadAllTextAsync(checkpointPath, token), RecoveryWire.Json)
                ?? throw new InvalidDataException("Invalid recovery checkpoint.");
        }
        else
        {
            RecoveryManifest manifest;
            RecoveryContext? context = null;
            if (request.Kind.Equals("Bootstrap", StringComparison.OrdinalIgnoreCase))
                manifest = ClusterRecoveryPlanner.PlanBootstrap(request.RunId, histories);
            else if (request.Kind.Equals("Promotion", StringComparison.OrdinalIgnoreCase) && histories.Count == 2)
            {
                var authority = histories[0].AcceptedAuthority ?? throw new InvalidDataException("No previous authority.");
                var evidence = new FenceEvidence(authority.LeaderId, request.FenceEvidenceReference ?? "", request.OperatorId);
                var plan = ClusterRecoveryPlanner.PlanPromotion(request.RunId, request.CandidateNodeId, histories[0], histories[1],
                    evidence, new OperatorFenceVerifier(request.OperatorId, request.FenceEvidenceReference ?? ""));
                manifest = plan.Manifest;
                context = plan.ReplayContext;
            }
            else if ((request.Kind.Equals("Rejoin", StringComparison.OrdinalIgnoreCase) || request.Kind.Equals("CatchUp", StringComparison.OrdinalIgnoreCase)) && histories.Count == 2)
            {
                var source = histories.Single(h => h.NodeId == request.SourceNodeId);
                var returning = histories.Single(h => h.NodeId == request.ReturningNodeId);
                var plan = ClusterRecoveryPlanner.PlanRejoin(request.RunId, source, returning);
                if (plan.Status == RejoinPlanStatus.RequiresArchiveRepair && request.RepairPlan is { } repair)
                {
                    if (repair.RunId != request.RunId || repair.NodeId != returning.NodeId ||
                        repair.DatasetId != cluster.DatasetId || repair.OperatorId != request.OperatorId ||
                        repair.ObservedIndex != returning.LastAppliedIndex ||
                        !repair.ObservedHeadHash.Span.SequenceEqual(returning.HeadHash.Span) ||
                        !repair.ObservedBusinessDigest.Span.SequenceEqual(returning.BusinessDigest.Span))
                        throw new InvalidDataException("RepairPlan differs from the observed returning history.");
                    var archived = await Send(returning.NodeId, new { type = "ADMIN_REPAIR", runId = request.RunId, plan = repair });
                    Console.WriteLine($"Archived returning branch: {archived.GetProperty("receipt").GetRawText()}");
                    returning = await FreezeAndReadHistory(returning.NodeId);
                    plan = ClusterRecoveryPlanner.PlanRejoin(request.RunId, source, returning);
                }
                if (plan.Status != RejoinPlanStatus.Ready)
                    throw new InvalidDataException(plan.Reason);
                manifest = plan.Manifest!;
                context = plan.ReplayContext;
            }
            else throw new InvalidDataException("Expected Bootstrap(3), Promotion(2), or Rejoin(2).");
            checkpoint = new(RecoveryWire.Pack(manifest), context);
            // Write the decision before any replay/staging. Re-run the same request to resume it.
            string temporary = checkpointPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(file, checkpoint, RecoveryWire.Json, token);
                await file.FlushAsync(token);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, checkpointPath, overwrite: false);
        }
        var selected = RecoveryWire.Unpack(checkpoint.Manifest);
        if (selected.RunId != request.RunId || selected.DatasetId != cluster.DatasetId ||
            !selected.ParticipantNodeIds.Order().SequenceEqual(request.Participants.Order()) ||
            !(selected.Kind.ToString().Equals(request.Kind, StringComparison.OrdinalIgnoreCase) ||
                selected.Kind == RecoveryRunKind.Rejoin && request.Kind.Equals("CatchUp", StringComparison.OrdinalIgnoreCase)) ||
            selected.Kind == RecoveryRunKind.Promotion && (selected.FenceOperatorId != request.OperatorId ||
                selected.FenceEvidenceReference != request.FenceEvidenceReference || selected.NewAuthority.LeaderId != request.CandidateNodeId))
            throw new InvalidDataException("Checkpoint does not match this request; keep nodes closed.");
        if (checkpoint.ReplayContext is { } replay)
        {
            await Send(replay.TargetNodeId, new { type = "ADMIN_CONTEXT", runId = request.RunId, context = replay });
            await Send(replay.SourceNodeId, new { type = "ADMIN_CONTEXT", runId = request.RunId, context = replay });
            await Send(replay.SourceNodeId, new { type = "ADMIN_REPLAY", runId = request.RunId });
        }
        foreach (int id in request.Participants) await Send(id, new { type = "ADMIN_STAGE", runId = request.RunId, manifest = checkpoint.Manifest });
        await VerifyReadbacks(completed: false);
        foreach (int id in request.Participants) await Send(id, new { type = "ADMIN_COMPLETE", runId = request.RunId, manifest = checkpoint.Manifest });
        await VerifyReadbacks(completed: true);
        // Backups first; primary remains closed until all completed readbacks exist.
        foreach (int id in request.Participants.OrderBy(id => id == selected.NewAuthority.LeaderId ? 1 : 0))
            await Send(id, new { type = "ADMIN_ACTIVATE", runId = request.RunId, manifest = checkpoint.Manifest });
        Console.WriteLine($"Recovery {request.RunId:N} completed: epoch={selected.NewAuthority.Epoch}, leader=S{selected.NewAuthority.LeaderId}, K={selected.TargetIndex}. Checkpoint: {checkpointPath}");

        async Task<VerifiedRecoveryHistory> FreezeAndReadHistory(int id)
        {
            var response = await Send(id, new { type = "ADMIN_FREEZE", runId = request.RunId });
            var summary = RecoveryWire.Read<RecoveryHistorySummary>(response.GetProperty("summary"));
            if (summary.RunId != request.RunId || summary.NodeId != id || summary.DatasetId != cluster.DatasetId ||
                summary.LastAppliedIndex < 0 || summary.LastAppliedIndex >= int.MaxValue ||
                summary.CheckpointCount != summary.LastAppliedIndex + 1 || !summary.Frozen || !summary.AuditVerified)
                throw new InvalidDataException("Invalid frozen history summary.");
            var assembler = new RecoveryHistoryAssembler(summary);
            while (!assembler.Complete)
            {
                var reply = await Send(id, new { type = "ADMIN_HISTORY_PAGE", runId = request.RunId,
                    index = summary.LastAppliedIndex, startIndex = assembler.Count });
                assembler.Add(RecoveryWire.Read<RecoveryCheckpointPage>(reply.GetProperty("page")));
            }
            var history = new VerifiedRecoveryHistory(id, cluster.DatasetId, summary.SchemaVersion, summary.AcceptedAuthority,
                summary.LastAppliedIndex, summary.HeadHash, summary.BusinessDigest, true, true, assembler.Checkpoints);
            history.Validate();
            return history;
        }

        async Task VerifyReadbacks(bool completed)
        {
            var reports = new List<RecoveryManifestReadback>();
            foreach (int id in request.Participants)
            {
                var response = await Send(id, new { type = "ADMIN_READBACK", runId = request.RunId, index = selected.TargetIndex });
                var report = RecoveryWire.Unpack(RecoveryWire.Read<ReadbackData>(response.GetProperty("readback")));
                if (report.NodeId != id || completed && !report.IsCompleted) throw new InvalidDataException("Invalid participant readback.");
                reports.Add(report);
            }
            var evidence = selected.Kind == RecoveryRunKind.Promotion
                ? new FenceEvidence(selected.PreviousAuthority!.LeaderId, selected.FenceEvidenceReference!, request.OperatorId) : null;
            RecoveryManifestReadbackVerifier.Verify(selected, reports, evidence,
                new OperatorFenceVerifier(request.OperatorId, request.FenceEvidenceReference ?? ""));
        }

        async Task<JsonElement> Send(int id, object payload)
        {
            var endpoint = cluster.Nodes.Single(n => n.NodeId == id);
            using var call = CancellationTokenSource.CreateLinkedTokenSource(token);
            call.CancelAfter(TimeSpan.FromSeconds(60));
            await using var connection = await TlsClientConnector.ConnectAsync(endpoint.Host, endpoint.PeerPort,
                request.ServerPins[id], call.Token, certificate, endpoint.TlsName);
            var envelope = new ClientEnvelope(1, cluster.DatasetId, Guid.NewGuid(), Guid.NewGuid(), 0, RecoveryWire.Element(payload));
            await connection.Channel.WriteFrameAsync(WireCodec.SerializeEnvelope(envelope), call.Token);
            var response = WireCodec.DeserializeEnvelope(await connection.Channel.ReadFrameAsync(call.Token));
            if (response.DatasetId != cluster.DatasetId || response.SenderId != id ||
                response.CorrelationId != envelope.CorrelationId || response.Payload.GetProperty("status").GetString() != "OK")
                throw new InvalidDataException($"S{id} rejected administrative action: {response.Payload.GetRawText()}");
            if (afterAction is not null)
                await afterAction(RecoveryWire.Element(payload).GetProperty("type").GetString()!, id);
            return response.Payload;
        }
    }
}
