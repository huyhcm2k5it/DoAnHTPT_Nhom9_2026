using De6.Client.Sdk;
using De6.Client.Simulation;
using De6.Contracts;
using System.Text.Json;

internal static class PlanRegressionCases
{
    internal static IEnumerable<(string Name, Func<Task<bool>> Run)> All(Guid dataset, NodeEndpoint[] nodes)
    {
        foreach (string error in new[] { "INVALID_COMMAND_FIELDS", "UNAUTHORIZED", ResultCodes.RequestConflict })
            yield return ($"rejection lifecycle and reconnect: {error}", async () =>
            {
                string root = Path.Combine(Path.GetTempPath(), "de6-rejection-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(root);
                try
                {
                    var options = new ClientOptions(1, "A", dataset, nodes, "data/clients/c1");
                    var cluster = new SimulatedCluster(Path.Combine(root, "cluster"), dataset);
                    string clientRoot = Path.Combine(root, "client");
                    var factory = new RejectOnceFactory(new SimulatedNodeConnectionFactory(cluster, "A", new(), 0), error);
                    await using (var controller = new BookingController(new SdkBookingGateway(options, "A",
                        new FileClientPendingStore(clientRoot, dataset, "A"), new ClientRouteManager(options, factory)), "A", dataset, 1))
                    {
                        await controller.StartAsync();
                        var outcome = await controller.SubmitAsync(BookingAction.Hold, 1);
                        if (error == "INVALID_COMMAND_FIELDS")
                        {
                            if (outcome?.IsTerminalRejection != true || controller.Pending.Count != 0 ||
                                !controller.GetActions(1).CanHold || controller.Last is not null || cluster.AppliedIndex != 0) return false;
                        }
                        else
                        {
                            if (error == ResultCodes.RequestConflict)
                            {
                                if (controller.Pending.Single().Phase != PendingPhase.Rejected || cluster.AppliedIndex != 0) return false;
                                await controller.ResolvePendingAsync();
                            }
                            if (error != ResultCodes.RequestConflict && (controller.Pending.Count != 0 || controller.Last?.Code != ResultCodes.OkHeld ||
                                controller.Last.RequestId != outcome!.RequestId || cluster.AppliedIndex != 1)) return false;
                        }
                    }
                    await using var restored = new BookingController(new SdkBookingGateway(options, "A",
                        new FileClientPendingStore(clientRoot, dataset, "A"), new ClientRouteManager(options,
                            new SimulatedNodeConnectionFactory(cluster, "A", new(), 0))), "A", dataset, 1);
                    await restored.StartAsync();
                    if (error == ResultCodes.RequestConflict)
                        return restored.Pending.Single().Phase == PendingPhase.Rejected &&
                            restored.Pending.Single().Detail == ResultCodes.RequestConflict && cluster.AppliedIndex == 0;
                    return restored.Pending.Count == 0 && cluster.AppliedIndex == (error == "INVALID_COMMAND_FIELDS" ? 0 : 1);
                }
                finally { Directory.Delete(root, true); }
            });

        foreach (string mode in new[] { "before", "after", "readback", "final", "finalafter" })
            yield return ($"pending storage failure {mode} never leaves Sending or duplicates the command", async () =>
            {
                string root = Path.Combine(Path.GetTempPath(), "de6-storage-" + Guid.NewGuid().ToString("N"));
                var store = new FaultStore(new FileClientPendingStore(Path.Combine(root, "client"), dataset, "A"));
                var cluster = new SimulatedCluster(Path.Combine(root, "cluster"), dataset);
                var options = new ClientOptions(1, "A", dataset, nodes, "data/clients/c1");
                await using var controller = new BookingController(new SdkBookingGateway(options, "A", store,
                    new ClientRouteManager(options, new SimulatedNodeConnectionFactory(cluster, "A", new(), 0))), "A", dataset, 1);
                await controller.StartAsync();
                store.Mode = mode;
                var outcome = await controller.SubmitAsync(BookingAction.Hold, 1);
                if (mode == "before") return outcome?.Kind == CommandOutcomeKind.NotSubmitted &&
                    controller.Pending.Count == 0 && controller.LocalError is not null && controller.GetActions(1).CanHold && cluster.AppliedIndex == 0;
                if (outcome?.Kind != CommandOutcomeKind.StorageError || controller.Pending.Single().Phase != PendingPhase.StorageError)
                    return false;
                var id = controller.Pending.Single().RequestId;
                store.Mode = "";
                await controller.ResolvePendingAsync();
                return controller.Pending.Count == 0 && controller.Last?.RequestId == id &&
                    controller.Last.Code == ResultCodes.OkHeld && cluster.AppliedIndex == 1;
            });
        yield return ("pending read failure at startup blocks new commands until restore succeeds", async () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "de6-restore-" + Guid.NewGuid().ToString("N"));
            var store = new FaultStore(new FileClientPendingStore(Path.Combine(root, "client"), dataset, "A"));
            var command = new CommandData(BookingAction.Hold, 1, 1, null);
            var id = new CommandIdentity(dataset, Guid.NewGuid(), "A", BookingCanonical.CommandHash(dataset, "A", command), command);
            await store.SaveBeforeSendAsync(id, ReadModelCodec.WriteCanonicalCommand(command), default);
            store.DenyReads = true;
            var cluster = new SimulatedCluster(Path.Combine(root, "cluster"), dataset);
            var options = new ClientOptions(1, "A", dataset, nodes, "data/clients/c1");
            await using var controller = new BookingController(new SdkBookingGateway(options, "A", store,
                new ClientRouteManager(options, new SimulatedNodeConnectionFactory(cluster, "A", new(), 0))), "A", dataset, 1);
            try { await controller.StartAsync(); return false; }
            catch (IOException) { }
            if (controller.GetActions(1) != SeatActions.None || cluster.AppliedIndex != 0) return false;
            store.DenyReads = false;
            await controller.RefreshAsync();
            return controller.Pending.Count == 0 && controller.Last?.RequestId == id.RequestId && cluster.AppliedIndex == 1;
        });
        foreach (string mode in new[] { "normal", "epoch", "duplicate", "cursor" })
            yield return ($"reservations paging 6000 rows: {mode}", async () =>
            {
                string root = Path.Combine(Path.GetTempPath(), "de6-page-" + Guid.NewGuid().ToString("N"));
                var options = new ClientOptions(1, "A", dataset, nodes, "data/clients/c1");
                var factory = new PagesFactory(dataset, mode);
                await using var gateway = new SdkBookingGateway(options, "A", new FileClientPendingStore(root, dataset, "A"),
                    new ClientRouteManager(options, factory));
                try
                {
                    var snapshot = await gateway.ReadMyReservationsAsync(default);
                    return mode == "normal" && snapshot.Reservations.Count == 6000 && factory.MaxBytes < PagingLimits.TargetPayloadBytes;
                }
                catch (InvalidDataException) { return mode != "normal"; }
            });
    }
}

internal sealed class RejectOnceFactory(IClientNodeConnectionFactory inner, string error) : IClientNodeConnectionFactory
{
    private int _rejected;
    public async Task<IClientNodeConnection> ConnectAsync(NodeEndpoint endpoint, CancellationToken token) =>
        new Connection(await inner.ConnectAsync(endpoint, token), this);

    private sealed class Connection(IClientNodeConnection inner, RejectOnceFactory owner) : IClientNodeConnection
    {
        public int NodeId => inner.NodeId;
        public Task<ClientNodeStatus> GetClusterStatusAsync(Guid dataset, CancellationToken token) => inner.GetClusterStatusAsync(dataset, token);
        public Task<ClientEnvelope> SendAsync(ClientEnvelope request, CancellationToken token)
        {
            if (request.Payload.TryGetProperty("action", out var action) && action.GetString() == "HOLD" &&
                Interlocked.Exchange(ref owner._rejected, 1) == 0)
                return Task.FromResult(new ClientEnvelope(1, request.DatasetId, Guid.NewGuid(), request.CorrelationId, NodeId,
                    JsonSerializer.SerializeToElement(new { status = "REJECTED", error = owner.Error }), request.RequestId));
            return inner.SendAsync(request, token);
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
    private string Error => error;
}

internal sealed class FaultStore(IClientPendingStore inner) : IClientPendingStore
{
    internal string Mode = "";
    private bool _saved;
    internal bool DenyReads;
    public async ValueTask SaveBeforeSendAsync(CommandIdentity id, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        if (Mode == "before") throw new UnauthorizedAccessException("Injected denied pending write");
        await inner.SaveBeforeSendAsync(id, bytes, token);
        _saved = true;
        if (Mode is "after" or "readback") throw new IOException("Injected failure after atomic pending replace");
    }
    public ValueTask<IReadOnlyList<CommandIdentity>> ReadUnresolvedAsync(CancellationToken token) => inner.ReadUnresolvedAsync(token);
    public ValueTask<IReadOnlyList<PendingCommand>> ReadUnresolvedCommandsAsync(CancellationToken token) =>
        (DenyReads || _saved && Mode == "readback") ? throw new IOException("Injected unavailable local readback") : inner.ReadUnresolvedCommandsAsync(token);
    public ValueTask<IReadOnlyList<ResolvedCommand>> ReadResolvedAsync(CancellationToken token) => inner.ReadResolvedAsync(token);
    public async ValueTask SaveResolvedAsync(Guid id, ReadOnlyMemory<byte> result, CancellationToken token)
    {
        if (Mode == "final") throw new IOException("Injected denied result write");
        await inner.SaveResolvedAsync(id, result, token);
        if (Mode == "finalafter") throw new IOException("Injected failure after atomic result replace");
    }
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

internal sealed class PagesFactory(Guid dataset, string mode) : IClientNodeConnectionFactory
{
    internal int MaxBytes;
    private Guid Dataset => dataset;
    private string Mode => mode;
    public Task<IClientNodeConnection> ConnectAsync(NodeEndpoint endpoint, CancellationToken token) =>
        Task.FromResult<IClientNodeConnection>(new Connection(endpoint.NodeId, this));
    private sealed class Connection(int node, PagesFactory factory) : IClientNodeConnection
    {
        public int NodeId => node;
        public Task<ClientNodeStatus> GetClusterStatusAsync(Guid datasetId, CancellationToken token) => Task.FromResult(
            new ClientNodeStatus(node, factory.Dataset, node == 3 ? ClientNodeRole.PrimaryReady : ClientNodeRole.BackupReady, 1, 3, true, 6000, 6000, 0));
        public Task<ClientEnvelope> SendAsync(ClientEnvelope request, CancellationToken token)
        {
            int offset = request.Payload.TryGetProperty("cursor", out var cursor) ? int.Parse(cursor.GetString()!) : 0;
            var rows = Enumerable.Range(offset, Math.Min(128, 6000 - offset)).Select(i => new ReservationReadRow(
                Guid.Parse($"00000000-0000-0000-0000-{(factory.Mode == "duplicate" && offset > 0 ? i - offset : i + 1):D12}"),
                1, 1, "A", ReservationStatus.Cancelled, DateTime.UnixEpoch, 6000)).ToArray();
            using var document = JsonDocument.Parse(ReadModelCodec.WriteReservations(new(factory.Dataset,
                factory.Mode == "epoch" && offset > 0 ? 2 : 1, 6000, rows)));
            var fields = document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
            fields["status"] = "FINAL";
            fields["nextCursor"] = offset + rows.Length < 6000 ? (factory.Mode == "cursor" ? "0" : (offset + rows.Length).ToString()) : null;
            var payload = JsonSerializer.SerializeToElement(fields);
            factory.MaxBytes = Math.Max(factory.MaxBytes, JsonSerializer.SerializeToUtf8Bytes(payload).Length);
            return Task.FromResult(new ClientEnvelope(1, factory.Dataset, Guid.NewGuid(), request.CorrelationId, node, payload, request.RequestId));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
