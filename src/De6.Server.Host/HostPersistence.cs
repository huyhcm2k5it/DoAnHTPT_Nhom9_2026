using De6.Booking.Domain;
using De6.Booking.Persistence;
using De6.Cluster.Control;
using De6.Cluster.Replication;
using De6.Contracts;

namespace De6.Server.Host;

public sealed record HostPersistence(ClusterControl Control, SqlBookingStore Store, ReplicaReceiver Receiver)
{
    public CommandCoordinator CreateCoordinator(IReadOnlyList<IPeerChannel> peerChannels,
        Func<AcceptedAuthority, long, CancellationToken, Task<bool>>? backupPreflight = null)
    {
        var local = Control.Snapshot;
        return new CommandCoordinator(local.DatasetId, Control, new SqlCoordinatorStore(Store, Control),
            new SynchronousReplicaSender(peerChannels, local.NodeId, response => Console.WriteLine(
                System.Text.Json.JsonSerializer.Serialize(new { category = "replication", nodeId = local.NodeId, peer = response.NodeId,
                    status = response.Status, error = response.Error, expectedIndex = response.ExpectedIndex,
                    localAppliedIndex = Control.Snapshot.LastAppliedIndex }))), backupPreflight: backupPreflight);
    }

    public static HostPersistence Compose(SqlStoreOptions options, SqlStorageHealthReport health, TimeProvider? timeProvider = null)
    {
        if (health.NodeId != options.NodeId || health.DatasetId != options.DatasetId)
            throw new InvalidDataException("SQL probe identity does not match the local Host.");
        var control = new ClusterControl(options.NodeId, options.DatasetId,
            health.AcceptedAuthority, health.LastAppliedIndex);
        var store = new SqlBookingStore(options, control, new ExpiringBookingDecisionEngine(), timeProvider: timeProvider);
        return new(control, store, new ReplicaReceiver(options.DatasetId, options.NodeId, store));
    }

}
