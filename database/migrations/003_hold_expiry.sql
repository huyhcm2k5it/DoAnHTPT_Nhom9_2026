-- Version 3 adds server-authoritative 60-second holds without rewriting legacy
-- reservations, event bytes, result bytes, hashes, authority, or completed manifests.
-- SqlDatabaseBootstrap verifies the old checksum and rejects unfinished recovery runs.
ALTER TABLE dbo.Reservations ADD
    ExpiresAtUtc datetime2(7) NULL,
    ExpiryRequestId uniqueidentifier NULL;

ALTER TABLE dbo.Reservations DROP CONSTRAINT CK_Reservations_State;
ALTER TABLE dbo.Reservations WITH CHECK ADD CONSTRAINT CK_Reservations_State CHECK (
    Status IN ('HELD','CONFIRMED','CANCELLED','EXPIRED')
);
-- Defer binding these new column names until ALTER ADD has executed. SqlClient
-- sends the resource as one batch; fixed EXEC DDL stays in the same transaction.
EXEC(N'ALTER TABLE dbo.Reservations WITH CHECK ADD CONSTRAINT CK_Reservations_Expiry CHECK (
    ((ExpiresAtUtc IS NULL AND ExpiryRequestId IS NULL) OR
     (ExpiresAtUtc IS NOT NULL AND ExpiryRequestId IS NOT NULL AND
      ExpiryRequestId<>''00000000-0000-0000-0000-000000000000'' AND
      ExpiresAtUtc=DATEADD(second,60,CreatedUtc))) AND
    (Status<>''EXPIRED'' OR (ExpiresAtUtc IS NOT NULL AND ExpiryRequestId IS NOT NULL))
)');
EXEC(N'CREATE UNIQUE INDEX UX_Reservations_ExpiryRequest
    ON dbo.Reservations(ExpiryRequestId) WHERE ExpiryRequestId IS NOT NULL');

ALTER TABLE dbo.NodeState DROP CONSTRAINT CK_NodeState_Metadata;
UPDATE dbo.NodeState SET SchemaVersion=3 WHERE RowId=1;
ALTER TABLE dbo.NodeState WITH CHECK ADD CONSTRAINT CK_NodeState_Metadata CHECK (
    LastAppliedIndex>=0 AND SchemaVersion=3 AND DatasetId<>'00000000-0000-0000-0000-000000000000'
);

-- Legacy completed schema-2 manifests retain their original content/hash. New
-- staging and activation require schema 3 in the current application contracts.
ALTER TABLE dbo.RecoveryManifest DROP CONSTRAINT CK_RecoveryManifest_Identity;
ALTER TABLE dbo.RecoveryManifest WITH CHECK ADD CONSTRAINT CK_RecoveryManifest_Identity CHECK (
    RunId<>'00000000-0000-0000-0000-000000000000' AND
    DatasetId<>'00000000-0000-0000-0000-000000000000' AND
    Participant1 BETWEEN 1 AND 3 AND Participant2 BETWEEN 1 AND 3 AND
    Participant1<>Participant2 AND NewEpoch>0 AND NewLeaderId BETWEEN 1 AND 3 AND
    SchemaVersion IN (2,3) AND TargetIndex>=0
);
