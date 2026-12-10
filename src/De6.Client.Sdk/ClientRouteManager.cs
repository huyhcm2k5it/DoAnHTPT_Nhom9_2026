using De6.Contracts;
using System.Text.Json;

namespace De6.Client.Sdk;

public sealed class ClientRouteManager : IAsyncDisposable
{
    private readonly ClientOptions _options;
    private readonly IClientNodeConnectionFactory _connectionFactory;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _stateGate = new();
    private IClientNodeConnection? _activeConnection;
    private ClientNodeStatus? _activeStatus;
    private long _generation;
    private int _nextEndpointIndex;
    private bool _disposed;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly HashSet<Task> _cleanup = [];
    public static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(10);

    public ClientRouteManager(ClientOptions options, IClientNodeConnectionFactory connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(connectionFactory);
        IReadOnlyList<string> errors = ConfigurationValidator.Validate(options);
        if (errors.Count != 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors), nameof(options));
        _options = options;
        _connectionFactory = connectionFactory;
    }

    public ClientNodeStatus? ActiveStatus
    {
        get
        {
            lock (_stateGate)
                return _activeStatus;
        }
    }

    public async Task<ClientNodeStatus> RefreshPrimaryAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        deadline.CancelAfter(OperationTimeout);
        cancellationToken = deadline.Token;
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        List<IClientNodeConnection> candidates = [];
        IClientNodeConnection? selectedConnection = null;
        try
        {
            IClientNodeConnection? previous;
            lock (_stateGate)
            {
                previous = _activeConnection;
                _activeConnection = null;
                _activeStatus = null;
                _generation++;
            }
            if (previous is not null)
                ScheduleDispose(previous);

            NodeEndpoint[] endpoints = RotateEndpoints(_options.Servers, _nextEndpointIndex);
            List<(IClientNodeConnection Connection, ClientNodeStatus Status)> primaryCandidates = [];
            List<ClientEndpointFailure> failures = [];
            foreach (NodeEndpoint endpoint in endpoints)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IClientNodeConnection? connection = null;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    connection = await ConnectWithinDeadlineAsync(endpoint, attempt.Token).ConfigureAwait(false);
                    candidates.Add(connection);
                    if (connection.NodeId != endpoint.NodeId)
                    { failures.Add(new(endpoint.NodeId, "PROTOCOL_ERROR")); continue; }
                    ClientNodeStatus status = await connection.GetClusterStatusAsync(_options.DatasetId, attempt.Token).WaitAsync(attempt.Token).ConfigureAwait(false);
                    if (status.NodeId != endpoint.NodeId || status.DatasetId != _options.DatasetId)
                    { failures.Add(new(endpoint.NodeId, "DATASET_OR_PROTOCOL_ERROR")); continue; }
                    if (status.Epoch < 1 || !status.SqlHealthy || status.StableIndex < 0 ||
                        status.LocalAppliedIndex < status.StableIndex || status.FollowerLag < 0)
                    { failures.Add(new(endpoint.NodeId, "NOT_PRIMARY_READY")); continue; }
                    if (status.Role == ClientNodeRole.PrimaryReady && status.AcceptedLeaderId == status.NodeId)
                        primaryCandidates.Add((connection, status));
                    else failures.Add(new(endpoint.NodeId, "NOT_PRIMARY_READY"));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error)
                {
                    failures.Add(new(endpoint.NodeId, ClientEndpointFailure.Classify(error)));
                    if (connection is not null)
                    {
                        candidates.Remove(connection);
                        ScheduleDispose(connection);
                    }
                }
            }

            if (primaryCandidates.Count > 1)
                throw new ClientRouteException("More than one endpoint reports PRIMARY_READY. The SDK refuses to route while cluster authority is ambiguous.");
            if (primaryCandidates.Count == 0)
                throw new ClientRouteException("Không kết nối được quầy: " + string.Join("; ", failures.Select(f => $"S{f.NodeId}: {f.Code}")));

            var selected = primaryCandidates[0];
            selectedConnection = selected.Connection;
            candidates.Remove(selected.Connection);
            foreach (IClientNodeConnection candidate in candidates)
                ScheduleDispose(candidate);
            candidates.Clear();
            lock (_stateGate)
            {
                _activeConnection = selected.Connection;
                _activeStatus = selected.Status;
                _generation++;
                _nextEndpointIndex = Array.FindIndex(_options.Servers, x => x.NodeId == selected.Status.NodeId) + 1;
                if (_nextEndpointIndex >= _options.Servers.Length)
                    _nextEndpointIndex = 0;
            }
            return selected.Status;
        }
        catch
        {
            if (selectedConnection is not null)
                ScheduleDispose(selectedConnection);
            foreach (IClientNodeConnection candidate in candidates)
                ScheduleDispose(candidate);
            throw;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public async Task<ClientEnvelope> SendAsync(ClientRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfDisposed();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        deadline.CancelAfter(OperationTimeout);
        cancellationToken = deadline.Token;
        if (request.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            throw new ArgumentException("Request payload must be a JSON value.", nameof(request));

        IClientNodeConnection? connection;
        long generation;
        lock (_stateGate)
        {
            connection = _activeConnection;
            generation = _generation;
        }
        if (connection is null)
        {
            await RefreshPrimaryAsync(cancellationToken).ConfigureAwait(false);
            lock (_stateGate)
            {
                connection = _activeConnection;
                generation = _generation;
            }
        }
        if (connection is null)
            throw new ClientRouteException("No active PRIMARY_READY connection is available.");

        IClientNodeConnection checkedConnection = connection;
        try
        {
            ClientNodeStatus currentStatus = await checkedConnection.GetClusterStatusAsync(_options.DatasetId, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            bool authorityChanged;
            lock (_stateGate)
            {
                authorityChanged = ReferenceEquals(_activeConnection, checkedConnection) &&
                    _activeStatus is not null &&
                    (_activeStatus.Epoch != currentStatus.Epoch ||
                     _activeStatus.AcceptedLeaderId != currentStatus.AcceptedLeaderId);
                if (ReferenceEquals(_activeConnection, checkedConnection) && !authorityChanged)
                    _activeStatus = currentStatus;
            }
            if (currentStatus.NodeId != checkedConnection.NodeId || currentStatus.DatasetId != _options.DatasetId ||
                currentStatus.Role != ClientNodeRole.PrimaryReady || currentStatus.AcceptedLeaderId != currentStatus.NodeId ||
                currentStatus.Epoch < 1 || !currentStatus.SqlHealthy || currentStatus.StableIndex < 0 ||
                currentStatus.LocalAppliedIndex < currentStatus.StableIndex || currentStatus.FollowerLag < 0 || authorityChanged)
            {
                await InvalidateAndReconnectAsync(checkedConnection, cancellationToken).ConfigureAwait(false);
                lock (_stateGate)
                {
                    connection = _activeConnection;
                    generation = _generation;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            await InvalidateAndReconnectAsync(checkedConnection, cancellationToken).ConfigureAwait(false);
            lock (_stateGate)
            {
                connection = _activeConnection;
                generation = _generation;
            }
        }
        lock (_stateGate)
        {
            if (!ReferenceEquals(_activeConnection, connection) || _generation != generation)
            {
                connection = _activeConnection;
                generation = _generation;
            }
        }
        if (connection is null)
        {
            await RefreshPrimaryAsync(cancellationToken).ConfigureAwait(false);
            lock (_stateGate)
            {
                connection = _activeConnection;
                generation = _generation;
            }
        }
        if (connection is null)
            throw new ClientRouteException("No valid PRIMARY_READY connection is available after route refresh.");

        Guid correlationId = Guid.NewGuid();
        ClientEnvelope outbound = new(
            1,
            _options.DatasetId,
            Guid.NewGuid(),
            correlationId,
            _options.ClientId,
            request.Payload,
            request.RequestId);

        try
        {
            ClientEnvelope response = await connection.SendAsync(outbound, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (response.ProtocolVersion != 1 || response.DatasetId != _options.DatasetId ||
                response.SenderId != connection.NodeId || response.MessageId == Guid.Empty || response.CorrelationId != correlationId)
                throw new InvalidDataException("Response envelope does not match the active request.");

            lock (_stateGate)
            {
                if (!ReferenceEquals(_activeConnection, connection) || _generation != generation)
                    throw new StaleClientResponseException(request.RequestId, correlationId);
            }
            if (response.Payload.ValueKind == JsonValueKind.Object &&
                response.Payload.TryGetProperty("status", out var replyStatus) && replyStatus.ValueKind == JsonValueKind.String &&
                replyStatus.GetString() == "REJECTED" && response.Payload.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String && error.GetString() == "UNAUTHORIZED")
            {
                // The factory authenticates every new connection. The resolver will query the same RequestId.
                Invalidate(connection);
                throw new ClientRouteException("The session expired. Reconnect and resolve the original request.");
            }
            return response;
        }
        catch (StaleClientResponseException)
        {
            throw;
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            Invalidate(connection);
            throw new ClientTransportUncertainException(request.RequestId, correlationId, exception);
        }
        catch (Exception exception)
        {
            Invalidate(connection);
            throw new ClientTransportUncertainException(request.RequestId, correlationId, exception);
        }
    }

    public async Task InvalidateAndReconnectAsync(CancellationToken cancellationToken = default)
    {
        IClientNodeConnection? connection;
        lock (_stateGate)
        {
            connection = _activeConnection;
            _activeConnection = null;
            _activeStatus = null;
            _generation++;
        }
        if (connection is not null)
            ScheduleDispose(connection);
        await RefreshPrimaryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task InvalidateAndReconnectAsync(IClientNodeConnection failedConnection, CancellationToken cancellationToken)
    {
        bool wasActive;
        lock (_stateGate)
        {
            wasActive = ReferenceEquals(_activeConnection, failedConnection);
            if (wasActive)
            {
                _activeConnection = null;
                _activeStatus = null;
                _generation++;
            }
        }
        if (wasActive)
        {
            ScheduleDispose(failedConnection);
            try
            {
                await RefreshPrimaryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }
    }

    private static NodeEndpoint[] RotateEndpoints(NodeEndpoint[] endpoints, int startIndex)
    {
        if (endpoints.Length == 0)
            return [];
        int start = ((startIndex % endpoints.Length) + endpoints.Length) % endpoints.Length;
        return Enumerable.Range(0, endpoints.Length)
            .Select(offset => endpoints[(start + offset) % endpoints.Length])
            .ToArray();
    }

    private void Invalidate(IClientNodeConnection failed)
    {
        lock (_stateGate)
        {
            if (!ReferenceEquals(_activeConnection, failed)) return;
            _activeConnection = null;
            _activeStatus = null;
            _generation++;
        }
        ScheduleDispose(failed);
    }

    private async Task<IClientNodeConnection> ConnectWithinDeadlineAsync(NodeEndpoint endpoint, CancellationToken token)
    {
        var task = _connectionFactory.ConnectAsync(endpoint, token);
        try { return await task.WaitAsync(token).ConfigureAwait(false); }
        catch
        {
            // An adapter may complete after cancellation; never leak that connection or publish its status.
            _ = task.ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion) ScheduleDispose(t.Result);
                else _ = t.Exception;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private void ScheduleDispose(IClientNodeConnection connection)
    {
        var task = Task.Run(async () =>
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch { /* Cleanup must not hold up an UNKNOWN response. */ }
        });
        lock (_stateGate) _cleanup.Add(task);
        _ = task.ContinueWith(t => { lock (_stateGate) _cleanup.Remove(t); }, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _shutdown.Cancel();
        await _refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            IClientNodeConnection? connection;
            lock (_stateGate)
            {
                connection = _activeConnection;
                _activeConnection = null;
                _activeStatus = null;
                _generation++;
            }
            if (connection is not null)
                ScheduleDispose(connection);
        }
        finally
        {
            _refreshGate.Release();
            // Waiters can still be unwinding from shutdown; do not dispose the semaphore here.
        }
        Task[] cleanup;
        lock (_stateGate) cleanup = _cleanup.ToArray();
        try { await Task.WhenAll(cleanup).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch (TimeoutException) { }
    }
}
