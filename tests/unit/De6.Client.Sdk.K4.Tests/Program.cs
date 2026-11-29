using System.Text.Json;
using De6.Client.Sdk;
using De6.Contracts;

int passed = 0;
int failed = 0;

async Task Check(string name, Func<Task<bool>> test)
{
    try
    {
        if (await test())
        {
            Console.WriteLine($"[PASS] {name}");
            passed++;
        }
        else
        {
            Console.WriteLine($"[FAIL] {name}");
            failed++;
        }
    }
    catch (Exception exception)
    {
        Console.WriteLine($"[FAIL] {name}: {exception.GetType().Name}: {exception.Message}");
        failed++;
    }
}

ClientOptions CreateOptions(Guid datasetId) => new(
    1,
    "A",
    datasetId,
    [
        new NodeEndpoint(1, "127.0.0.1", 9001, 9101),
        new NodeEndpoint(2, "127.0.0.1", 9002, 9102),
        new NodeEndpoint(3, "127.0.0.1", 9003, 9103)
    ],
    "data/clients/c1");

JsonElement Payload(string value) => JsonDocument.Parse(value).RootElement.Clone();

var dataset = Guid.Parse("124a4f06-4ac1-4c12-8b27-202600000009");

await Check("K4-T01 - Chỉ chọn node PRIMARY_READY", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.BackupReady,
        [2] = ClientNodeRole.PrimaryReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    ClientNodeStatus status = await router.RefreshPrimaryAsync();
    await router.DisposeAsync();
    return status.NodeId == 2 && factory.Created.Count == 3 && factory.Created[0].Disposed && factory.Created[2].Disposed;
});

await Check("K4-T02 - Không route khi có hai PRIMARY_READY", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.PrimaryReady,
        [3] = ClientNodeRole.BackupReady
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    try
    {
        await router.RefreshPrimaryAsync();
        return false;
    }
    catch (ClientRouteException)
    {
        return router.ActiveStatus is null;
    }
});

await Check("K4-T03 - Response đúng CorrelationId được nhận", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    ClientEnvelope response = await router.SendAsync(new ClientRequest(Guid.NewGuid(), Payload("{\"type\":\"PING\"}")));
    return response.CorrelationId != Guid.Empty && response.DatasetId == dataset;
});

await Check("K4-T04 - Mất kết nối trả trạng thái outcome uncertain và reconnect", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    Guid requestId = Guid.NewGuid();
    factory.Created[0].FailNextSend = true;
    try
    {
        await router.SendAsync(new ClientRequest(requestId, Payload("{\"requestId\":\"" + requestId.ToString("D") + "\"}")));
        return false;
    }
    catch (ClientTransportUncertainException exception)
    {
        return exception.RequestId == requestId && router.ActiveStatus is null && factory.Created.Count == 3;
    }
});

await Check("K4-T05 - Bỏ response đến muộn từ connection cũ", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    FakeConnection oldConnection = factory.Created[0];
    TaskCompletionSource<bool> blockedSend = new(TaskCreationOptions.RunContinuationsAsynchronously);
    TaskCompletionSource<bool> sendStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    oldConnection.BlockedSend = blockedSend;
    oldConnection.SendStarted = sendStarted;
    Guid staleRequestId = Guid.NewGuid();
    Task<ClientEnvelope> send = router.SendAsync(new ClientRequest(staleRequestId, Payload("{\"type\":\"PING\"}")));
    await sendStarted.Task;
    await router.RefreshPrimaryAsync();
    blockedSend.SetResult(true);
    try
    {
        await send;
        return false;
    }
    catch (StaleClientResponseException exception)
    {
        await Task.Delay(50);
        return exception.RequestId == staleRequestId && exception.CorrelationId != Guid.Empty &&
            oldConnection.Disposed && router.ActiveStatus?.NodeId == 1;
    }
});

await Check("K4-T06 - Từ chối response có CorrelationId không khớp", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    factory.Created[0].WrongCorrelation = true;
    try
    {
        await router.SendAsync(new ClientRequest(null, Payload("{\"type\":\"PING\"}")));
        return false;
    }
    catch (ClientTransportUncertainException)
    {
        return true;
    }
});

await Check("K4-T07 - Không route tới PRIMARY_READY khi SQL không khỏe", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    }) { SqlHealthy = false };
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    try
    {
        await router.RefreshPrimaryAsync();
        return false;
    }
    catch (ClientRouteException)
    {
        return router.ActiveStatus is null;
    }
});

await Check("K4-T08 - Đổi epoch buộc thay connection generation trước khi gửi", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    FakeConnection oldConnection = factory.Created[0];
    factory.Epoch = 2;
    oldConnection.Epoch = 2;
    ClientEnvelope response = await router.SendAsync(new ClientRequest(Guid.NewGuid(), Payload("{\"type\":\"PING\"}")));
    await Task.Delay(50);
    return oldConnection.Disposed && factory.Created.Count == 6 &&
        router.ActiveStatus?.Epoch == 2 && response.CorrelationId != Guid.Empty;
});

await Check("K4-T09 - Hủy trong lúc chờ response vẫn báo outcome uncertain", async () =>
{
    var factory = new FakeFactory(dataset, new Dictionary<int, ClientNodeRole>
    {
        [1] = ClientNodeRole.PrimaryReady,
        [2] = ClientNodeRole.BackupReady,
        [3] = ClientNodeRole.Recovering
    });
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    using var cancellation = new CancellationTokenSource();
    factory.Created[0].CancelSource = cancellation;
    Guid requestId = Guid.NewGuid();
    try
    {
        await router.SendAsync(new ClientRequest(requestId, Payload("{\"type\":\"PING\"}")), cancellation.Token);
        return false;
    }
    catch (ClientTransportUncertainException exception)
    {
        return exception.RequestId == requestId && router.ActiveStatus is null && factory.Created.Count == 3;
    }
});

await Check("K4-T10 timeout returns UNKNOWN without awaiting reconnect or blocked disposal", async () =>
{
    var factory = new TimeoutFactory(dataset);
    var router = new ClientRouteManager(CreateOptions(dataset), factory);
    await router.RefreshPrimaryAsync();
    using var timeout = new CancellationTokenSource(50);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    bool uncertain = false;
    try { await router.SendAsync(new ClientRequest(Guid.NewGuid(), Payload("{\"type\":\"PING\"}")), timeout.Token).WaitAsync(TimeSpan.FromSeconds(2)); }
    catch (ClientTransportUncertainException) { uncertain = true; }
    bool bounded = watch.Elapsed < TimeSpan.FromSeconds(2) && factory.Calls == 3 && router.ActiveStatus is null;
    factory.Release.TrySetResult(true);
    await router.DisposeAsync();
    return uncertain && bounded;
});
await Check("K4-T11 refresh obeys caller cancellation even if adapter ignores it", async () =>
{
    var factory = new TimeoutFactory(dataset) { HangConnect = true };
    await using var router = new ClientRouteManager(CreateOptions(dataset), factory);
    using var timeout = new CancellationTokenSource(50);
    bool cancelled = false;
    try { await router.RefreshPrimaryAsync(timeout.Token).WaitAsync(TimeSpan.FromSeconds(2)); }
    catch (OperationCanceledException) { cancelled = true; }
    factory.Release.TrySetResult(true);
    return cancelled && router.ActiveStatus is null;
});

await Check("K4-T12 unknown follower lag does not invent a routing failure", async () =>
{
    var factory=new FakeFactory(dataset,new Dictionary<int,ClientNodeRole> {
        [1]=ClientNodeRole.PrimaryReady,[2]=ClientNodeRole.BackupReady,[3]=ClientNodeRole.BackupReady }) { FollowerLag=null };
    await using var router=new ClientRouteManager(CreateOptions(dataset),factory);
    var status=await router.RefreshPrimaryAsync();
    var response=await router.SendAsync(new ClientRequest(Guid.NewGuid(),Payload("{\"type\":\"HOLD\",\"tripId\":1,\"seatNo\":1}")));
    return status.FollowerLag is null && response.SenderId==1;
});
Console.WriteLine($"K4 result: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class FakeFactory : IClientNodeConnectionFactory
{
    private readonly Guid _datasetId;
    private readonly IReadOnlyDictionary<int, ClientNodeRole> _roles;
    public List<FakeConnection> Created { get; } = [];
    public bool SqlHealthy { get; set; } = true;
    public long Epoch { get; set; } = 1;
    public long? FollowerLag { get; set; } = 0;

    public FakeFactory(Guid datasetId, IReadOnlyDictionary<int, ClientNodeRole> roles)
    {
        _datasetId = datasetId;
        _roles = roles;
    }

    public Task<IClientNodeConnection> ConnectAsync(NodeEndpoint endpoint, CancellationToken cancellationToken)
    {
        var connection = new FakeConnection(endpoint.NodeId, _datasetId, _roles[endpoint.NodeId], SqlHealthy, Epoch);
        connection.FollowerLag=FollowerLag;
        Created.Add(connection);
        return Task.FromResult<IClientNodeConnection>(connection);
    }
}

sealed class FakeConnection : IClientNodeConnection
{
    private readonly Guid _datasetId;
    private readonly ClientNodeRole _role;
    private readonly bool _sqlHealthy;
    public long Epoch { get; set; }
    public long? FollowerLag { get; set; } = 0;
    public int NodeId { get; }
    public bool Disposed { get; private set; }
    public bool FailNextSend { get; set; }
    public bool WrongCorrelation { get; set; }
    public TaskCompletionSource<bool>? BlockedSend { get; set; }
    public TaskCompletionSource<bool>? SendStarted { get; set; }
    public CancellationTokenSource? CancelSource { get; set; }

    public FakeConnection(int nodeId, Guid datasetId, ClientNodeRole role, bool sqlHealthy, long epoch)
    {
        NodeId = nodeId;
        _datasetId = datasetId;
        _role = role;
        _sqlHealthy = sqlHealthy;
        Epoch = epoch;
    }

    public Task<ClientNodeStatus> GetClusterStatusAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        return Task.FromResult(new ClientNodeStatus(NodeId, _datasetId, _role, Epoch,
            _role == ClientNodeRole.PrimaryReady ? NodeId : 1, _sqlHealthy, 10, 10, FollowerLag));
    }

    public async Task<ClientEnvelope> SendAsync(ClientEnvelope request, CancellationToken cancellationToken)
    {
        CancellationTokenSource? cancelSource = CancelSource;
        if (cancelSource is not null)
        {
            cancelSource.Cancel();
            throw new OperationCanceledException(cancellationToken);
        }
        TaskCompletionSource<bool>? blockedSend = BlockedSend;
        if (blockedSend is not null)
        {
            SendStarted?.TrySetResult(true);
            await blockedSend.Task.WaitAsync(cancellationToken);
        }
        if (FailNextSend)
        {
            FailNextSend = false;
            throw new IOException("Simulated disconnect");
        }
        return new ClientEnvelope(
            1,
            _datasetId,
            Guid.NewGuid(),
            WrongCorrelation ? Guid.NewGuid() : request.CorrelationId,
            NodeId,
            JsonDocument.Parse("{\"type\":\"ACK\"}").RootElement.Clone());
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

sealed class TimeoutFactory(Guid dataset) : IClientNodeConnectionFactory
{
    public int Calls;
    public bool HangConnect;
    public TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<IClientNodeConnection> ConnectAsync(NodeEndpoint endpoint, CancellationToken token)
    {
        Calls++;
        if (HangConnect || Calls > 3) await Release.Task; // Deliberately uncooperative test adapter.
        return new TimeoutConnection(endpoint.NodeId, dataset, Release.Task);
    }
}
sealed class TimeoutConnection(int node, Guid dataset, Task release) : IClientNodeConnection
{
    public int NodeId => node;
    public Task<ClientNodeStatus> GetClusterStatusAsync(Guid id, CancellationToken token) => Task.FromResult(
        new ClientNodeStatus(node, dataset, node == 1 ? ClientNodeRole.PrimaryReady : ClientNodeRole.BackupReady, 1, 1, true, 0, 0, 0));
    public async Task<ClientEnvelope> SendAsync(ClientEnvelope request, CancellationToken token)
    { await Task.Delay(Timeout.Infinite, token); throw new Exception(); }
    public async ValueTask DisposeAsync() => await release;
}
