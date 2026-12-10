using System.Text;
using System.Text.Json;
using De6.Booking.Domain;
using De6.Cluster.Control;
using De6.Contracts;
using De6.Transport.Tcp;

namespace De6.Server.Host;

public sealed class ClientRequestDispatcher
{
    private readonly Guid _datasetId;
    private readonly int _nodeId;
    private readonly ClusterControl _control;
    private readonly ICommandCoordinator _coordinator;
    private readonly ClientSessionManager _sessionManager;
    private readonly Func<bool> _sqlHealthy;
    private readonly Action<string> _diagnostic;
    private readonly Func<long?> _followerLag;

    public ClientRequestDispatcher(
        Guid datasetId,
        int nodeId,
        ClusterControl control,
        ICommandCoordinator coordinator,
        ClientSessionManager sessionManager,
        Func<bool>? sqlHealthy = null, Action<string>? diagnostic = null, Func<long?>? followerLag = null)
    {
        _datasetId = datasetId;
        _nodeId = nodeId;
        _control = control ?? throw new ArgumentNullException(nameof(control));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _sqlHealthy = sqlHealthy ?? (() => false);
        _diagnostic = diagnostic ?? Console.Error.WriteLine;
        _followerLag = followerLag ?? (() => null);
    }

    public async Task HandleConnectionAsync(IFrameChannel channel, CancellationToken cancellationToken, Action? authenticated = null)
    {
        ClientSessionRecord? session = null;
        var loginDeadline = DateTime.UtcNow.AddSeconds(10);

        while (!cancellationToken.IsCancellationRequested)
        {
            ReadOnlyMemory<byte> frame;
            try
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var remaining = session is null ? loginDeadline - DateTime.UtcNow : TimeSpan.FromSeconds(30);
                if (remaining <= TimeSpan.Zero) break;
                read.CancelAfter(remaining);
                frame = await channel.ReadFrameAsync(read.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                break;
            }

            ClientEnvelope request;
            try
            {
                request = WireCodec.DeserializeEnvelope(frame);
            }
            catch (Exception)
            {
                break;
            }

            if (request.DatasetId != _datasetId)
            {
                var errEnv = CreateReplyEnvelope(request, "{\"status\":\"REJECTED\",\"error\":\"DATASET_MISMATCH\"}");
                using var rejectWrite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                rejectWrite.CancelAfter(TimeSpan.FromSeconds(10));
                await channel.WriteFrameAsync(WireCodec.SerializeEnvelope(errEnv), rejectWrite.Token).ConfigureAwait(false);
                continue;
            }

            var replyPayload = await DispatchAsync(request, session, s => { session = s; authenticated?.Invoke(); }, cancellationToken).ConfigureAwait(false);
            if (request.RequestId is not null && replyPayload.Contains("\"FINAL\"", StringComparison.Ordinal))
            {
                if (await DemoFaults.HitAsync("BeforeFinalResponse", request.RequestId, null, cancellationToken).ConfigureAwait(false))
                    throw new IOException("Demo response dropped.");
            }
            var replyEnv = CreateReplyEnvelope(request, replyPayload);
            using var write = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            write.CancelAfter(TimeSpan.FromSeconds(10));
            await channel.WriteFrameAsync(WireCodec.SerializeEnvelope(replyEnv), write.Token).ConfigureAwait(false);
        }
    }

    public async Task<string> DispatchAsync(
        ClientEnvelope request,
        ClientSessionRecord? currentSession,
        Action<ClientSessionRecord> setSession,
        CancellationToken cancellationToken)
    {
        var payload = request.Payload;
        if (payload.ValueKind != JsonValueKind.Object)
            return "{\"status\":\"REJECTED\",\"error\":\"INVALID_PAYLOAD\"}";
        string type = "";
        if (payload.TryGetProperty("type", out var tProp) || payload.TryGetProperty("action", out tProp))
        {
            if (tProp.ValueKind != JsonValueKind.String)
                return "{\"status\":\"REJECTED\",\"error\":\"INVALID_MESSAGE_TYPE\"}";
            type = tProp.GetString()?.ToUpperInvariant() ?? "";
        }

        // Rejection of Peer/Admin RPCs on client port per V12
        if (type is "APPEND_APPLY" or "REPLAY_ENTRY" or "ELECTION" or "ANSWER" or "COORDINATOR")
        {
            return "{\"status\":\"REJECTED\",\"error\":\"PEER_RPC_NOT_ALLOWED_ON_CLIENT_PORT\"}";
        }

        // 1. LOGIN
        if (type == WireMessageTypes.Login)
        {
            string username = payload.TryGetProperty("username", out var u) ? u.GetString() ?? "" : "";
            string password = payload.TryGetProperty("password", out var p) ? p.GetString() ?? "" : "";
            var newSession = _sessionManager.Authenticate(username, password, _datasetId);
            if (newSession is null)
            {
                return "{\"status\":\"REJECTED\",\"error\":\"INVALID_CREDENTIALS\"}";
            }

            setSession(newSession);
            return $"{{\"status\":\"OK\",\"sessionToken\":\"{newSession.Token}\",\"ownerId\":\"{newSession.OwnerId}\",\"authenticatedAt\":\"{newSession.AuthenticatedAt:O}\",\"expiresAt\":\"{newSession.ExpiresAt:O}\"}}";
        }

        // 2. GET_CLUSTER_STATUS (permitted before login per V12)
        if (type == WireMessageTypes.GetClusterStatus)
        {
            var snap = _control.Snapshot;
            string role = snap.Role.ToString().ToUpperInvariant();
            long epoch = snap.AcceptedAuthority?.Epoch ?? _control.CurrentEpoch;
            int leaderId = snap.AcceptedAuthority?.LeaderId ?? _control.LeaderId;
            var runtime = (_coordinator as CommandCoordinator)?.RuntimeStatus;
            return JsonSerializer.Serialize(new { status = "OK", nodeId = _nodeId, datasetId = _datasetId, role,
                epoch, electionCandidateId = snap.ElectionCandidateId, acceptedLeaderId = leaderId, sqlHealthy = _sqlHealthy(), localAppliedIndex = snap.LastAppliedIndex,
                stableIndex = snap.StableIndex, followerLag = _followerLag(), blockReason = snap.BlockReason,
                queueDepth = runtime?.QueueDepth, replicationRetryCount = runtime?.ReplicationRetryCount,
                pendingReplication = runtime?.PendingRequestId is not null });
        }

        // Check authentication for all business operations
        if (currentSession is null || currentSession.IsExpired())
        {
            return "{\"status\":\"REJECTED\",\"error\":\"UNAUTHORIZED\"}";
        }

        // 3. GET_SEATS
        if (type == WireMessageTypes.GetSeats)
        {
            DemoFaults.Observe("ReadSeats", request.CorrelationId);
            try
            {
                var seats = await _coordinator.GetSeatsAsync(cancellationToken).ConfigureAwait(false);
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("status", "FINAL");
                    writer.WriteString("datasetId", seats.DatasetId);
                    writer.WriteNumber("epoch", seats.Epoch);
                    writer.WriteNumber("appliedIndex", seats.AppliedIndex);
                    writer.WriteStartArray("seats");
                    foreach (var s in seats.Seats)
                    {
                        writer.WriteStartObject();
                        writer.WriteNumber("tripId", s.TripId);
                        writer.WriteNumber("seatNo", s.SeatNo);
                        writer.WriteString("status", s.Status.ToString().ToUpperInvariant());
                        if (s.ReservationId.HasValue) writer.WriteString("reservationId", s.ReservationId.Value);
                        else writer.WriteNull("reservationId");
                        if (s.OwnerId is not null) writer.WriteString("ownerId", s.OwnerId);
                        else writer.WriteNull("ownerId");
                        writer.WriteNumber("versionIndex", s.VersionIndex);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
            catch (InvalidOperationException)
            {
                return "{\"status\":\"CLUSTER_NOT_READY\"}";
            }
        }

        // 4. GET_MY_RESERVATIONS (Filtered by currentSession.OwnerId per V12)
        if (type == WireMessageTypes.GetMyReservations)
        {
            try
            {
                ReservationsCursor? cursor = null;
                if (payload.TryGetProperty("cursor", out var cursorElement) && cursorElement.ValueKind != JsonValueKind.Null)
                {
                    try
                    {
                        cursor = JsonSerializer.Deserialize<ReservationsCursor>(Convert.FromBase64String(cursorElement.GetString()!))
                            ?? throw new InvalidDataException("Missing cursor.");
                    }
                    catch (Exception e) when (e is FormatException or JsonException or InvalidDataException or InvalidOperationException)
                    { return "{\"status\":\"REJECTED\",\"error\":\"INVALID_CURSOR\"}"; }
                }
                var reservations = await _coordinator.GetMyReservationsPageAsync(currentSession.OwnerId, cursor, cancellationToken).ConfigureAwait(false);
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("status", "FINAL");
                    writer.WriteString("datasetId", reservations.DatasetId);
                    writer.WriteNumber("epoch", reservations.Epoch);
                    writer.WriteNumber("appliedIndex", reservations.AppliedIndex);
                    writer.WriteStartArray("reservations");
                    foreach (var r in reservations.Reservations)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("reservationId", r.ReservationId);
                        writer.WriteNumber("tripId", r.TripId);
                        writer.WriteNumber("seatNo", r.SeatNo);
                        writer.WriteString("ownerId", r.OwnerId);
                        writer.WriteString("status", r.Status.ToString().ToUpperInvariant());
                        writer.WriteString("createdUtc", r.CreatedUtc.ToString("O"));
                        writer.WriteNumber("updatedIndex", r.UpdatedIndex);
                        if (r.TicketId is { } ticketId) writer.WriteString("ticketId", ticketId);
                        else writer.WriteNull("ticketId");
                        if (r.ExpiresAtUtc is { } expiry) writer.WriteString("expiresAtUtc", expiry.ToString("O"));
                        else writer.WriteNull("expiresAtUtc");
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                    if (reservations.NextOffset is { } offset)
                        writer.WriteString("nextCursor", Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
                            new ReservationsCursor(reservations.DatasetId, reservations.Epoch, reservations.AppliedIndex, currentSession.OwnerId, offset))));
                    else writer.WriteNull("nextCursor");
                    writer.WriteEndObject();
                }
                if (stream.Length > PagingLimits.TargetPayloadBytes) throw new InvalidOperationException("Reservation page exceeds wire budget.");
                return Encoding.UTF8.GetString(stream.ToArray());
            }
            catch (InvalidOperationException)
            {
                return "{\"status\":\"CLUSTER_NOT_READY\"}";
            }
        }

        // 5. GET_RESULT
        if (type == WireMessageTypes.GetResult)
        {
            Guid reqId = request.RequestId ?? (payload.TryGetProperty("requestId", out var r) ? r.GetGuid() : Guid.Empty);
            if (reqId == Guid.Empty)
                return "{\"status\":\"REJECTED\",\"error\":\"MISSING_REQUEST_ID\"}";

            string? expectedHash = null;
            if (payload.TryGetProperty("commandHash", out var hashValue))
            {
                if (hashValue.ValueKind != JsonValueKind.String || hashValue.GetString() is not { Length: 64 } hash ||
                    hash.Any(c => !Uri.IsHexDigit(c)))
                    return "{\"status\":\"REJECTED\",\"error\":\"INVALID_COMMAND_HASH\"}";
                expectedHash = hash;
            }
            var reply = await _coordinator.GetResultAsync(reqId, currentSession.OwnerId, cancellationToken).ConfigureAwait(false);
            if (expectedHash is not null && reply.CommandHash is not null &&
                !StringComparer.OrdinalIgnoreCase.Equals(expectedHash, reply.CommandHash))
                return FormatCommandReply(new(TransportStatus.Rejected, null, ResultCodes.RequestConflict));
            return FormatCommandReply(reply);
        }

        // 6. HOLD, CONFIRM, CANCEL
        if (type is "HOLD" or "CONFIRM" or "CANCEL")
        {
            if (request.RequestId is not { } reqId || reqId == Guid.Empty)
                return "{\"status\":\"REJECTED\",\"error\":\"MISSING_REQUEST_ID\"}";

            if (!BookingCommandCodec.TryRead(payload, out var cmdData, out var error))
                return RejectCommand(request, type, error);

            string hash = BookingCanonical.CommandHash(_datasetId, currentSession.OwnerId, cmdData);
            var identity = new CommandIdentity(_datasetId, reqId, currentSession.OwnerId, hash, cmdData);
            var authCmd = new AuthenticatedCommand(identity);

            var reply = await _coordinator.SubmitAsync(authCmd, cancellationToken).ConfigureAwait(false);
            return FormatCommandReply(reply);
        }

        return "{\"status\":\"REJECTED\",\"error\":\"UNKNOWN_MESSAGE_TYPE\"}";
    }

    private string RejectCommand(ClientEnvelope request, string rpc, string error)
    {
        try
        {
            _diagnostic(JsonSerializer.Serialize(new { category = "request_rejected", nodeId = _nodeId,
                rpc, requestId = request.RequestId, error }));
        }
        catch { /* A diagnostic sink must not turn a validation error into a dropped socket. */ }
        return JsonSerializer.Serialize(new { status = "REJECTED", error });
    }

    private static string FormatCommandReply(CommandReply reply)
    {
        string statusStr = reply.Status switch
        {
            TransportStatus.Final => "FINAL",
            TransportStatus.Unknown => "UNKNOWN",
            TransportStatus.RetryLater => "RETRY_LATER",
            TransportStatus.ClusterNotReady => "CLUSTER_NOT_READY",
            TransportStatus.NotFound => "NOT_FOUND",
            TransportStatus.Rejected => "REJECTED",
            _ => reply.Status.ToString().ToUpperInvariant()
        };

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("status", statusStr);
            if (reply.CommandHash is { } commandHash) writer.WriteString("commandHash", commandHash);
            if (reply.AppliedIndex is { } index) writer.WriteNumber("appliedIndex", index);
            if (reply.ErrorCode is { } error) writer.WriteString("error", error);
            if (reply.Status == TransportStatus.Final && reply.Result is { } result)
            {
                writer.WritePropertyName("result");
                writer.WriteRawValue(CanonicalProtocol.SerializeBusinessResult(result));
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private ClientEnvelope CreateReplyEnvelope(ClientEnvelope request, string payloadJson)
    {
        using var doc = JsonDocument.Parse(payloadJson);
        return new ClientEnvelope(
            1,
            _datasetId,
            Guid.NewGuid(),
            request.CorrelationId,
            _nodeId,
            doc.RootElement.Clone(),
            request.RequestId);
    }
}
