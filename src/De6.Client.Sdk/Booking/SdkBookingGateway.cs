using System.Text;
using System.Text.Json;
using De6.Contracts;

namespace De6.Client.Sdk;

/// <summary>Adapter from the UI controller to the K3-K5 SDK (pending store, route manager, result resolver).</summary>
public sealed class SdkBookingGateway : IBookingGateway
{
    private static readonly byte[] GetSeatsBytes = Encoding.UTF8.GetBytes("{\"type\":\"GET_SEATS\"}");
    private static readonly byte[] GetReservationsBytes = Encoding.UTF8.GetBytes("{\"type\":\"GET_MY_RESERVATIONS\"}");

    private readonly IClientPendingStore _store;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, bool> _neverSent = new();
    private readonly ClientRouteManager _routes;
    private readonly ClientCommandExecutor _executor;

    public SdkBookingGateway(ClientOptions options, string ownerId, IClientPendingStore store, ClientRouteManager routes)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(routes);
        _store = store;
        _routes = routes;
        _executor = new ClientCommandExecutor(store, routes, options.DatasetId, ownerId);
    }

    public ClientNodeStatus? ActiveStatus => _routes.ActiveStatus;

    public async Task<StableSnapshot> ReadSeatsAsync(CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> result = await ReadAsync(GetSeatsBytes, cancellationToken).ConfigureAwait(false);
        return ReadModelCodec.ParseSeats(result);
    }

    public async Task<ReservationsSnapshot> ReadMyReservationsAsync(CancellationToken cancellationToken)
    {
        var rows = new List<ReservationReadRow>();
        var seen = new HashSet<Guid>();
        var tickets = new HashSet<Guid>();
        var cursors = new HashSet<string>();
        ReservationsSnapshot? baseline = null;
        string? cursor = null;
        do
        {
            byte[] bytes = cursor is null ? GetReservationsBytes : JsonSerializer.SerializeToUtf8Bytes(new { type = "GET_MY_RESERVATIONS", cursor });
            var result = await ReadAsync(bytes, cancellationToken).ConfigureAwait(false);
            var page = ReadModelCodec.ParseReservations(result);
            baseline ??= page;
            if (page.DatasetId != baseline.DatasetId || page.Epoch != baseline.Epoch || page.AppliedIndex != baseline.AppliedIndex)
                throw new InvalidDataException("Reservation pages changed their snapshot prefix.");
            using var doc = JsonDocument.Parse(result);
            bool paged = doc.RootElement.TryGetProperty("nextCursor", out var next);
            if (paged && page.Reservations.Count > PagingLimits.Reservations)
                throw new InvalidDataException("Reservation page exceeds row limit.");
            foreach (var row in page.Reservations)
            {
                if (!seen.Add(row.ReservationId)) throw new InvalidDataException("Duplicated reservation across pages.");
                if (row.TicketId is { } ticketId && !tickets.Add(ticketId))
                    throw new InvalidDataException("Duplicated ticket across reservation pages.");
                rows.Add(row);
            }
            if (paged && next.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                throw new InvalidDataException("Invalid reservation cursor.");
            cursor = paged && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (cursor is not null && (page.Reservations.Count == 0 || !cursors.Add(cursor)))
                throw new InvalidDataException("Reservation cursor does not advance.");
        } while (cursor is not null);
        return new(baseline!.DatasetId, baseline.Epoch, baseline.AppliedIndex, rows);
    }

    public async Task<CommandOutcome> ExecuteAsync(CommandIdentity identity, ReadOnlyMemory<byte> canonicalCommand, CancellationToken cancellationToken)
    {
        try
        {
            ClientEnvelope response = await _executor.ExecuteAsync(identity, canonicalCommand, _ => null, cancellationToken).ConfigureAwait(false);
            return Map(identity.RequestId, ClientReplyPayload.Parse(response.Payload), _store is IClientRejectionStore);
        }
        catch (ClientStorageException exception)
        {
            if (!exception.MayHaveBeenSent) _neverSent[identity.RequestId] = true;
            return await StorageOutcomeAsync(identity.RequestId).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsTransport(exception))
        {
            return new CommandOutcome(identity.RequestId, CommandOutcomeKind.Unresolved, null, TransportStatus.Unknown, Describe(exception));
        }
    }

    public async Task<IReadOnlyList<PendingCommand>> ReadPendingAsync(CancellationToken cancellationToken) =>
        await _executor.RestorePendingAsync(cancellationToken).ConfigureAwait(false);

    public async Task<CommandOutcome> ResolveAsync(Guid requestId, CancellationToken cancellationToken)
    {
        try
        {
            if (_neverSent.ContainsKey(requestId))
            {
                var stored = await _store.ReadUnresolvedCommandsAsync(cancellationToken).ConfigureAwait(false);
                var resolved = await _store.ReadResolvedAsync(cancellationToken).ConfigureAwait(false);
                if (!stored.Any(p => p.Identity.RequestId == requestId) && !resolved.Any(p => p.RequestId == requestId))
                {
                    _neverSent.TryRemove(requestId, out _);
                    return new(requestId, CommandOutcomeKind.NotSubmitted, null, null, "Kh\u00f4ng ghi \u0111\u01b0\u1ee3c pending; l\u1ec7nh ch\u01b0a \u0111\u01b0\u1ee3c g\u1eedi.");
                }
                _neverSent.TryRemove(requestId, out _);
            }
            ClientResultResolution resolution = await _executor.ResolvePendingAsync(requestId, cancellationToken).ConfigureAwait(false);
            if (resolution.IsFinal)
                return new CommandOutcome(requestId, CommandOutcomeKind.Final,
                    CanonicalProtocol.DeserializeBusinessResult(resolution.ResultPayload!.Value.Span), TransportStatus.Final, null);
            string detail = resolution.TransportError is { } error ? Describe(error) : resolution.ErrorCode ?? $"Cluster trả {resolution.Status}";
            CommandOutcomeKind kind = resolution.Status == TransportStatus.Rejected ? CommandOutcomeKind.Rejected : CommandOutcomeKind.Unresolved;
            return new CommandOutcome(requestId, kind, null, resolution.Status, detail)
                { IsTerminalRejection = resolution.IsTerminalRejection };
        }
        catch (Exception exception) when (exception is ClientStorageException || ClientStorageException.IsStorage(exception))
        {
            return new(requestId, CommandOutcomeKind.StorageError, null, null, "L\u1ed7i l\u01b0u tr\u1eef local; gi\u1eef RequestId \u0111\u1ec3 ki\u1ec3m tra l\u1ea1i.");
        }
        catch (Exception exception) when (IsTransport(exception))
        {
            return new CommandOutcome(requestId, CommandOutcomeKind.Unresolved, null, TransportStatus.Unknown, Describe(exception));
        }
    }

    private async Task<CommandOutcome> StorageOutcomeAsync(Guid requestId)
    {
        // Do not reuse an expired network timeout to decide whether an atomic file write committed.
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        if (_neverSent.ContainsKey(requestId))
        {
            try
            {
                var pending = await _store.ReadUnresolvedCommandsAsync(probe.Token).ConfigureAwait(false);
                var resolved = await _store.ReadResolvedAsync(probe.Token).ConfigureAwait(false);
                if (!pending.Any(p => p.Identity.RequestId == requestId) && !resolved.Any(p => p.RequestId == requestId))
                {
                    _neverSent.TryRemove(requestId, out _);
                    return new(requestId, CommandOutcomeKind.NotSubmitted, null, null, "Kh\u00f4ng ghi \u0111\u01b0\u1ee3c pending; l\u1ec7nh ch\u01b0a \u0111\u01b0\u1ee3c g\u1eedi.");
                }
            }
            catch (Exception e) when (ClientStorageException.IsStorage(e) || e is OperationCanceledException) { }
        }
        return new(requestId, CommandOutcomeKind.StorageError, null, null, "L\u1ed7i l\u01b0u tr\u1eef local; gi\u1eef RequestId \u0111\u1ec3 ki\u1ec3m tra l\u1ea1i.");
    }

    public async ValueTask DisposeAsync()
    {
        await _routes.DisposeAsync().ConfigureAwait(false);
        await _store.DisposeAsync().ConfigureAwait(false);
    }

    private async Task<ReadOnlyMemory<byte>> ReadAsync(byte[] payloadBytes, CancellationToken cancellationToken)
    {
        using JsonDocument document = JsonDocument.Parse(payloadBytes);
        ClientEnvelope response = await _routes.SendAsync(new ClientRequest(null, document.RootElement.Clone()), cancellationToken).ConfigureAwait(false);
        // Reads carry snapshot metadata directly; FINAL mutation replies carry a business result.
        JsonElement payload = response.Payload;
        string status = payload.GetProperty("status").GetString()!;
        if (status != "FINAL")
            throw new ClientReadNotReadyException(ClientReplyPayload.Parse(payload).Status);
        return Encoding.UTF8.GetBytes(payload.GetRawText());
    }

    private static CommandOutcome Map(Guid requestId, ClientReplyPayload reply, bool supportsRejections) => reply.Status switch
    {
        TransportStatus.Final => new CommandOutcome(requestId, CommandOutcomeKind.Final,
            CanonicalProtocol.DeserializeBusinessResult(reply.ResultPayload!.Value.Span), TransportStatus.Final, null),
        TransportStatus.Rejected => new CommandOutcome(requestId, CommandOutcomeKind.Rejected, null, reply.Status,
            reply.ErrorCode ?? "Cluster từ chối khung lệnh.")
            { IsTerminalRejection = supportsRejections && ClientReplyPayload.IsTerminalRejectionCode(reply.ErrorCode) },
        _ => new CommandOutcome(requestId, CommandOutcomeKind.Unresolved, null, reply.Status, $"Cluster trả {reply.Status}; lệnh được giữ để tra lại cùng RequestId.")
    };

    private static bool IsTransport(Exception e) =>
        e is ClientTransportUncertainException or StaleClientResponseException or ClientRouteException or IOException or TimeoutException or OperationCanceledException;

    private static string Describe(Exception e) => e switch
    {
        ClientRouteException => "Không có node PRIMARY_READY hợp lệ.",
        StaleClientResponseException => "Response đến từ kết nối cũ đã bị bỏ.",
        _ => "Mất kết nối khi chờ phản hồi; kết quả chưa xác định."
    };
}
