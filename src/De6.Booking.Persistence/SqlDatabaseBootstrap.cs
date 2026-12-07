using System.Data;
using System.Security.Cryptography;
using System.Text;
using De6.Contracts;
using Microsoft.Data.SqlClient;

namespace De6.Booking.Persistence;

public sealed class SqlDatabaseBootstrap(string connectionString)
{
    public async Task InitializeAsync(Guid datasetId, int nodeId, CancellationToken cancellation = default)
    {
        if (datasetId == Guid.Empty || nodeId is < 1 or > 3) throw new ArgumentException("Invalid dataset or NodeId");
        await using var connection = SqlSupport.Connection(connectionString);
        await connection.OpenAsync(cancellation);
        await SqlSupport.RequireDurable(connection, cancellation);
        var schema = await SqlSchemaDefinition.LoadAsync(cancellation);

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.Serializable, cancellation);
        await SqlSupport.Execute(connection, transaction,
            "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource='De6.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; IF @r<0 THROW 51000,'Cannot acquire schema lock',1;", cancellation);
        var versionValue = await SqlSupport.Scalar(connection, transaction,
            "SELECT CONVERT(int,value) FROM sys.extended_properties WHERE class=0 AND name=N'De6.SchemaVersion'", cancellation);

        if (versionValue is null or DBNull)
        {
            if (Convert.ToInt32(await SqlSupport.Scalar(connection, transaction,
                "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0", cancellation)) != 0)
                throw new InvalidDataException("Refusing to initialize a database containing unrecognized tables");

            await SqlSupport.Execute(connection, transaction, schema.MigrationOne, cancellation);
            var seedHash = SeedHash(datasetId);
            await SqlSupport.Execute(connection, transaction, schema.Seed, cancellation,
                ("@node", nodeId), ("@dataset", datasetId), ("@hash", seedHash));
            await SqlSupport.Execute(connection, transaction, schema.MigrationTwo, cancellation);
            await SqlSupport.Execute(connection, transaction, schema.MigrationThree, cancellation);
            await SqlSupport.Execute(connection, transaction,
                "EXEC sys.sp_addextendedproperty @name=N'De6.SchemaVersion',@value=@version; EXEC sys.sp_addextendedproperty @name=N'De6.SchemaChecksum',@value=@checksum;",
                cancellation, ("@version", StorageSchema.CurrentVersion), ("@checksum", schema.CurrentChecksum));
        }
        else
        {
            var version = Convert.ToInt32(versionValue);
            var oldChecksum = Convert.ToString(await SqlSupport.Scalar(connection, transaction,
                "SELECT CONVERT(nvarchar(64),value) FROM sys.extended_properties WHERE class=0 AND name=N'De6.SchemaChecksum'", cancellation));
            var baseTableCount = Convert.ToInt32(await SqlSupport.Scalar(connection, transaction,
                "SELECT COUNT(*) FROM sys.tables WHERE schema_id=SCHEMA_ID('dbo') AND name IN ('Trips','Seats','Reservations','Tickets','OperationLog','RequestResults','NodeState','RecoveryManifest')", cancellation));

            var expectedChecksum = version switch
            {
                1 => schema.VersionOneChecksum,
                2 => schema.VersionTwoChecksum,
                StorageSchema.CurrentVersion => schema.CurrentChecksum,
                _ => null
            };
            if (expectedChecksum is null || oldChecksum != expectedChecksum || baseTableCount != (version == 1 ? 7 : 8))
            {
                throw new InvalidDataException("Migration version/checksum/schema mismatch; no automatic reset");
            }

            // Validate the old identity before applying DDL; any later failure rolls the entire
            // transaction back. A coordinated rollout must stop all old Host binaries first.
            using (var command = SqlSupport.Command(connection, transaction,
                "SELECT DatasetId,NodeId,SchemaVersion FROM dbo.NodeState WITH(UPDLOCK,HOLDLOCK) WHERE RowId=1"))
            await using (var state = await command.ExecuteReaderAsync(cancellation))
            {
                if (!await state.ReadAsync(cancellation) || state.GetGuid(0) != datasetId ||
                    state.GetInt32(1) != nodeId || state.GetInt32(2) != version || await state.ReadAsync(cancellation))
                    throw new InvalidDataException("DatasetId/NodeId/schema mismatch; existing data preserved");
            }
            if (version == 1)
                await SqlSupport.Execute(connection, transaction, schema.MigrationTwo, cancellation);
            if (version < StorageSchema.CurrentVersion)
            {
                var active = await SqlSupport.Scalar(connection, transaction,
                    "SELECT COUNT(*) FROM dbo.RecoveryManifest WITH(UPDLOCK,HOLDLOCK) WHERE IsActive=1", cancellation);
                if (Convert.ToInt32(active) != 0)
                    throw new InvalidDataException("Complete the existing recovery run with its matching old binary before schema migration; no authority or history was changed.");
                await SqlSupport.Execute(connection, transaction, schema.MigrationThree, cancellation);
                await SqlSupport.Execute(connection, transaction,
                    "EXEC sys.sp_updateextendedproperty @name=N'De6.SchemaVersion',@value=@version; EXEC sys.sp_updateextendedproperty @name=N'De6.SchemaChecksum',@value=@checksum;",
                    cancellation, ("@version", StorageSchema.CurrentVersion), ("@checksum", schema.CurrentChecksum));
            }
        }

        using (var command = SqlSupport.Command(connection, transaction,
            "SELECT DatasetId,NodeId,SchemaVersion FROM dbo.NodeState WITH (UPDLOCK,HOLDLOCK) WHERE RowId=1"))
        await using (var state = await command.ExecuteReaderAsync(cancellation))
        {
            if (!await state.ReadAsync(cancellation) || state.GetGuid(0) != datasetId ||
                state.GetInt32(1) != nodeId || state.GetInt32(2) != StorageSchema.CurrentVersion)
                throw new InvalidDataException("DatasetId/NodeId/schema mismatch; existing data preserved");
            if (await state.ReadAsync(cancellation))
                throw new InvalidDataException("NodeState must have exactly one row.");
        }
        if (!await SqlSchemaDefinition.HasCurrentExpiryShape(connection, transaction, cancellation))
            throw new InvalidDataException("Expiry schema columns/index/constraints do not match; no automatic repair");
        if (Convert.ToInt32(await SqlSupport.Scalar(connection, transaction,
            "SELECT COUNT(*) FROM dbo.Seats WHERE TripId=1 AND SeatNo BETWEEN 1 AND 10", cancellation)) != 10)
            throw new InvalidDataException("Seed integrity failure; existing data preserved");
        await transaction.CommitAsync(cancellation);
    }

    private static byte[] SeedHash(Guid datasetId)
        => SHA256.HashData(Encoding.ASCII.GetBytes("PTIT-DE6-V12-SEED|" + datasetId.ToString("N")));

}
