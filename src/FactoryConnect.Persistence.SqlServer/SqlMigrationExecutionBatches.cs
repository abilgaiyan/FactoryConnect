namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Explicit compilation boundaries for reviewed migrations.</summary>
internal static class SqlMigrationExecutionBatches
{
    internal const string Marker = "-- FACTORYCONNECT MIGRATION BATCH --";
    internal const string ContainmentMigrationName = "DurableOperationalMetricContainment";

    public static string[] For(SqlMigrationDescriptor migration)
    {
        ArgumentNullException.ThrowIfNull(migration);
        if (migration.MigrationId == 54)
        {
            if (migration.Name != "SupervisorPublicationPosition" ||
                migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "054_SupervisorPublicationPosition.sql" ||
                migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned)
                throw new InvalidDataException("Migration 054 does not match its reviewed execution identity.");
            var publicationBatches = migration.CanonicalSql.ReplaceLineEndings("\n").Split("\n" + Marker + "\n", StringSplitOptions.None);
            if (publicationBatches.Length != 2 || publicationBatches.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Migration 054 requires exactly two nonempty compilation batches.");
            foreach (var batch in publicationBatches) SqlMigrationLexicalPolicy.Validate(batch, migration.TransactionPolicy);
            return publicationBatches;
        }
        if (migration.MigrationId == 63)
        {
            if (migration.Name != "OperationalMetricDomainOutcome" ||
                migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "063_OperationalMetricDomainOutcome.sql" ||
                migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned)
                throw new InvalidDataException("Migration 063 does not match its reviewed execution identity.");
            var domainBatches = migration.CanonicalSql.ReplaceLineEndings("\n").Split("\n" + Marker + "\n", StringSplitOptions.None);
            if (domainBatches.Length != 2 || domainBatches.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Migration 063 requires exactly two nonempty compilation batches.");
            foreach (var batch in domainBatches) SqlMigrationLexicalPolicy.Validate(batch, migration.TransactionPolicy);
            return domainBatches;
        }
        if (migration.MigrationId == 72)
        {
            if (migration.Name != "HistoricalVerificationRequestAttempts" ||
                migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "072_HistoricalVerificationRequestAttempts.sql" ||
                migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned)
                throw new InvalidDataException("Unexpected migration 072 identity.");
            var parts = migration.CanonicalSql.ReplaceLineEndings("\n").Split("\n" + Marker + "\n", StringSplitOptions.None);
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) ||
                !parts[1].StartsWith("CREATE TRIGGER dbo.TR_HVRA_Immutable\n", StringComparison.Ordinal))
                throw new InvalidDataException("Migration 072 requires the reviewed request attempt trigger batch.");
            SqlMigrationLexicalPolicy.Validate(migration.CanonicalSql, migration.TransactionPolicy);
            foreach (var part in parts)
                SqlMigrationLexicalPolicy.Validate(part, migration.TransactionPolicy);
            return parts;
        }
        if (migration.MigrationId == 71)
        {
            if (migration.Name != "HistoricalVerificationLifecycle" ||
                migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "071_HistoricalVerificationLifecycle.sql" ||
                migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned)
                throw new InvalidDataException("Unexpected migration 071 identity.");
            var parts = migration.CanonicalSql.ReplaceLineEndings("\n").Split("\n" + Marker + "\n", StringSplitOptions.None);
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) ||
                !parts[1].StartsWith("CREATE TRIGGER dbo.TR_HVL_Immutable\n", StringComparison.Ordinal))
                throw new InvalidDataException("Migration 071 requires the reviewed lifecycle trigger batch.");
            SqlMigrationLexicalPolicy.Validate(migration.CanonicalSql, migration.TransactionPolicy);
            foreach (var part in parts)
                SqlMigrationLexicalPolicy.Validate(part, migration.TransactionPolicy);
            return parts;
        }
        if (migration.MigrationId == 70)
        {
            if (migration.Name != "HistoricalVerificationRequests" ||
                migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "070_HistoricalVerificationRequests.sql" ||
                migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned)
                throw new InvalidDataException("Unexpected migration 070 identity.");
            var sql = migration.CanonicalSql.ReplaceLineEndings("\n");
            var parts = sql.Split("\n" + Marker + "\n", StringSplitOptions.None);
            if (parts.Length != 3 || string.IsNullOrWhiteSpace(parts[0]) ||
                !parts[1].StartsWith("CREATE TRIGGER dbo.TR_HVR_Immutable\n", StringComparison.Ordinal) ||
                !parts[2].StartsWith("CREATE TRIGGER dbo.TR_HVT_Immutable\n", StringComparison.Ordinal))
                throw new InvalidDataException("Migration 070 requires both reviewed trigger batches.");
            SqlMigrationLexicalPolicy.Validate(migration.CanonicalSql, migration.TransactionPolicy);
            foreach (var part in parts)
                SqlMigrationLexicalPolicy.Validate(part, migration.TransactionPolicy);
            return parts;
        }
        if (migration.MigrationId == 68)
        {
            if (migration.Name != "HistoricalVerificationAttempts" ||
                migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "068_HistoricalVerificationAttempts.sql" ||
                migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned)
                throw new InvalidDataException("Migration 068 does not match its reviewed execution identity.");

            var verificationBatches = migration.CanonicalSql.ReplaceLineEndings("\n").Split("\n" + Marker + "\n", StringSplitOptions.None);
            if (verificationBatches.Length != 2 || verificationBatches.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Migration 068 requires exactly two nonempty compilation batches.");

            SqlMigrationLexicalPolicy.Validate(migration.CanonicalSql, migration.TransactionPolicy);
            foreach (var batch in verificationBatches)
                SqlMigrationLexicalPolicy.Validate(batch, migration.TransactionPolicy);

            if (!verificationBatches[1].TrimStart().StartsWith("CREATE TRIGGER", StringComparison.Ordinal))
                throw new InvalidDataException("Migration 068 trigger definition must start its own batch.");

            return verificationBatches;
        }

        if (migration.MigrationId != 21)
        {
            if (migration.CanonicalSql.Contains(Marker, StringComparison.Ordinal))
                throw new InvalidDataException("Execution delimiters require an explicitly reviewed migration plan.");
            return [migration.CanonicalSql];
        }
        if (migration.Name != ContainmentMigrationName || migration.TransactionPolicy != SqlMigrationTransactionPolicy.EngineOwned ||
            migration.ResourceName != SqlMigrationCatalog.ResourcePrefix + "021_" + ContainmentMigrationName + ".sql")
            throw new InvalidDataException("Migration 021 does not match its reviewed execution identity.");

        var batches = migration.CanonicalSql.ReplaceLineEndings("\n").Split("\n" + Marker + "\n", StringSplitOptions.None);
        if (batches.Length != 12 || batches.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Migration 021 requires exactly twelve nonempty compilation batches.");
        // Validate the complete resource and each command. No GO, transaction
        // control, connection change or per-command commit is introduced.
        SqlMigrationLexicalPolicy.Validate(migration.CanonicalSql, migration.TransactionPolicy);
        foreach (var batch in batches) SqlMigrationLexicalPolicy.Validate(batch, migration.TransactionPolicy);
        if (batches.Skip(9).Any(static batch => !batch.TrimStart().StartsWith("CREATE TRIGGER", StringComparison.Ordinal)))
            throw new InvalidDataException("Migration 021 trigger definitions must start their own batches.");
        return batches;
    }
}
