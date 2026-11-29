using System.Text.Json;
using De6.Contracts;
using De6.Transport.Tcp;

namespace De6.Cluster.Replication;

/// <summary>
/// Network-backed implementation of IPeerChannel over framed length-prefixed TLS/TCP streams (G2).
/// Encapsulates wire envelope framing, canonical serialization of PersistedEvent,
/// correlation matching, target node verification, and AppliedReceipt decoding.
/// </summary>
public sealed class NetworkPeerChannel : IPeerChannel, IAsyncDisposable
{
    private readonly int _targetNodeId;
    private readonly int _localNodeId;
    private readonly Guid _datasetId;
    private readonly IFrameChannel _channel;
    private readonly SemaphoreSlim _rpcGate = new(1, 1);

    public NetworkPeerChannel(int targetNodeId, int localNodeId, Guid datasetId, IFrameChannel channel)
    {
        if (targetNodeId is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(targetNodeId), "TargetNodeId must be 1..3.");
        if (targetNodeId == localNodeId)
            throw new ArgumentException("TargetNodeId must be distinct from local NodeId.", nameof(targetNodeId));
        if (datasetId == Guid.Empty)
            throw new ArgumentException("DatasetId cannot be empty.", nameof(datasetId));

        _targetNodeId = targetNodeId;
        _localNodeId = localNodeId;
        _datasetId = datasetId;
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public int TargetNodeId => _targetNodeId;

    public async Task<AppliedReceipt?> SendAppendApplyAsync(PersistedEvent entry, TimeSpan timeout, CancellationToken token) =>
        (await SendAppendApplyDetailedAsync(entry, timeout, token).ConfigureAwait(false)).Receipt;

    public async Task<PeerAppendResponse> SendAppendApplyDetailedAsync(
        PersistedEvent persistedEvent,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(persistedEvent);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        bool entered = false;
        try
        {
            await _rpcGate.WaitAsync(cts.Token).ConfigureAwait(false);
            entered = true;
            var correlationId = Guid.NewGuid();
            var payloadJson = WireCodec.CreateAppendApplyPayloadJson(persistedEvent.Epoch, persistedEvent);
            using var doc = JsonDocument.Parse(payloadJson);

            var envelope = new ClientEnvelope(
                ProtocolVersion: 1,
                DatasetId: _datasetId,
                MessageId: Guid.NewGuid(),
                CorrelationId: correlationId,
                SenderId: _localNodeId,
                Payload: doc.RootElement.Clone(),
                RequestId: null);

            var frameBytes = WireCodec.SerializeEnvelope(envelope);
            await _channel.WriteFrameAsync(frameBytes, cts.Token).ConfigureAwait(false);

            var replyFrame = await _channel.ReadFrameAsync(cts.Token).ConfigureAwait(false);
            var replyEnv = WireCodec.DeserializeEnvelope(replyFrame);

            if (replyEnv.ProtocolVersion != 1 ||
                replyEnv.DatasetId != _datasetId ||
                replyEnv.CorrelationId != correlationId ||
                replyEnv.SenderId != _targetNodeId)
            {
                return new(_targetNodeId, "REJECTED", null, Error: "REPLY_IDENTITY_MISMATCH");
            }

            var root = replyEnv.Payload;
            string status = root.TryGetProperty("status", out var stProp) ? stProp.GetString() ?? "" : "";
            if (!string.Equals(status, "OK", StringComparison.OrdinalIgnoreCase))
            {
                long? expectedIndex = root.TryGetProperty("expectedIndex", out var index) && index.ValueKind == JsonValueKind.Number
                    ? index.GetInt64() : null;
                string? error = root.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.String
                    ? code.GetString() : null;
                return new(_targetNodeId, status, null, expectedIndex, error);
            }

            if (!root.TryGetProperty("receipt", out var receiptProp))
            {
                return new(_targetNodeId, "REJECTED", null, Error: "MISSING_RECEIPT");
            }

            var receipt = WireCodec.DecodeAppliedReceipt(receiptProp);
            return new(_targetNodeId, "OK", receipt);
        }
        catch (Exception)
        {
            // Network fault, timeout, or frame truncation returns null to indicate no durable ACK
            return new(_targetNodeId, "UNAVAILABLE", null);
        }
        finally { if (entered) _rpcGate.Release(); }
    }

    public ValueTask DisposeAsync() => _channel.DisposeAsync();
}
