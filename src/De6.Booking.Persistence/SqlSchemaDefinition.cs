using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace De6.Booking.Persistence;

internal sealed record SqlSchemaDefinition(string MigrationOne, string MigrationTwo, string MigrationThree, string Seed)
{
    internal string VersionOneChecksum => Hash(MigrationOne + "\n--SEED--\n" + Seed);
    internal string VersionTwoChecksum => Hash(MigrationOne + "\n--MIGRATION-002--\n" + MigrationTwo + "\n--SEED--\n" + Seed);
    internal string CurrentChecksum => Hash(MigrationOne + "\n--MIGRATION-002--\n" + MigrationTwo +
        "\n--MIGRATION-003--\n" + MigrationThree + "\n--SEED--\n" + Seed);

    internal static async Task<SqlSchemaDefinition> LoadAsync(CancellationToken token)
    {
        var assembly = Assembly.GetExecutingAssembly();
        async Task<string> Read(string name)
        {
            using var resource = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("Missing embedded resource " + name);
            using var reader = new StreamReader(resource, Encoding.UTF8);
            return await reader.ReadToEndAsync(token);
        }
        return new(await Read("De6.Schema.001.sql"), await Read("De6.Schema.002.sql"),
            await Read("De6.Schema.003.sql"), await Read("De6.Seed.001.sql"));
    }

    internal static async Task<bool> HasCurrentExpiryShape(SqlConnection connection, SqlTransaction transaction, CancellationToken token)
    {
        var valid = await SqlSupport.Scalar(connection, transaction, """
            SELECT CASE WHEN
                (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.Reservations') AND
                    ((name=N'ExpiresAtUtc' AND system_type_id=TYPE_ID(N'datetime2') AND scale=7 AND is_nullable=1) OR
                     (name=N'ExpiryRequestId' AND system_type_id=TYPE_ID(N'uniqueidentifier') AND is_nullable=1)))=2
                AND EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.Reservations') AND
                    name=N'UX_Reservations_ExpiryRequest' AND is_unique=1 AND has_filter=1 AND is_disabled=0)
                AND (SELECT COUNT(*) FROM sys.check_constraints WHERE is_disabled=0 AND is_not_trusted=0 AND
                    ((parent_object_id=OBJECT_ID(N'dbo.Reservations') AND name IN (N'CK_Reservations_State',N'CK_Reservations_Expiry')) OR
                     (parent_object_id=OBJECT_ID(N'dbo.NodeState') AND name=N'CK_NodeState_Metadata') OR
                     (parent_object_id=OBJECT_ID(N'dbo.RecoveryManifest') AND name=N'CK_RecoveryManifest_Identity')))=4
                THEN 1 ELSE 0 END
            """, token);
        return Convert.ToInt32(valid) == 1;
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
