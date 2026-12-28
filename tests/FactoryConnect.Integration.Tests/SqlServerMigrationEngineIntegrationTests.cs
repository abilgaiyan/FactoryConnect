using System.Collections.Immutable;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerMigrationEngineIntegrationTests
{
    private static readonly string[] ExpectedHistoricalShiftColumns =
    [
        "SiteId|nvarchar|512|0|Latin1_General_100_BIN2|0",
        "ScheduleAssignmentId|nvarchar|512|0|Latin1_General_100_BIN2|0",
        "ShiftId|nvarchar|512|0|Latin1_General_100_BIN2|0",
        "StartsAtUtc|datetimeoffset|10|7|-|0",
        "EndsAtUtc|datetimeoffset|10|7|-|0"
    ];

    private static readonly string[] ExpectedHistoricalShiftParameters =
    [
        "@ProcessorRowId|bigint|0|0|-",
        "@StreamRowId|bigint|0|0|-",
        "@ThroughPosition|decimal|0|0|20,0",
        "@AfterPosition|decimal|0|0|20,0",
        "@BatchSize|int|0|0|-",
        "@ExactShifts|ExactShiftRequest|1|0|dbo",
        "@PlannedDurationOnly|bit|0|0|-",
        "@DurationPlanned|nvarchar|0|0|512",
        "@DurationRunning|nvarchar|0|0|512",
        "@DurationIdle|nvarchar|0|0|512",
        "@DurationStopped|nvarchar|0|0|512",
        "@DurationAlarm|nvarchar|0|0|512",
        "@DurationOffline|nvarchar|0|0|512"
    ];

    [Fact]
    public async Task FreshInstallFromBlankDatabaseProducesExactCurrentState()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ExecuteAsync(connection, "CREATE TABLE dbo.CustomerOwnedProbe (Id int NOT NULL);");
        var engine = CreateEngine();

        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);

        await AssertCurrentStateAsync(connection);
        Assert.True(await ObjectExistsAsync(connection, "dbo.CustomerOwnedProbe"));
        Assert.True(await ObjectExistsAsync(connection, "dbo.OperationalMetricVerificationAttempt"));
        await AssertVerificationDiscoveryIndexAsync(connection);
    }

    [Fact]
    public async Task LegacyPost004DatabaseIsAdoptedAndPendingMigration005IsApplied()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await ApplySchemaPrefixWithoutLedgerAsync(
            connection,
            catalog,
            LegacyPost004MigrationHistory.Entries.Length);
        await ExecuteAsync(connection, "CREATE TABLE dbo.CustomerOwnedProbe (Id int NOT NULL);");
        var engine = CreateEngine();

        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);

        await AssertCurrentStateAsync(connection);
        Assert.True(await ObjectExistsAsync(connection, "dbo.CustomerOwnedProbe"));
        Assert.True(await ObjectExistsAsync(connection, "dbo.OperationalMetricProjection"));
    }

    [Fact]
    public async Task LegacyAdoptionRejectsDriftedFrozenPost004CatalogPrefixWithoutCreatingLedger()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var baseCatalog = SqlMigrationCatalog.Load();
        await ApplySchemaPrefixWithoutLedgerAsync(
            connection,
            baseCatalog,
            LegacyPost004MigrationHistory.Entries.Length);
        var driftedCatalog = SqlMigrationCatalog.Create(
            baseCatalog.Migrations.SetItem(
                0,
                baseCatalog.Migrations[0] with { Sha256Checksum = new string('A', 64) }));
        var engine = new SqlServerMigrationEngine(driftedCatalog, new FixedUtcClock());

        await Assert.ThrowsAsync<SqlMigrationHistoryException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.False(await ObjectExistsAsync(connection, "dbo.FactoryConnectMigrationHistory"));
        Assert.False(await ObjectExistsAsync(connection, "dbo.OperationalMetricProjection"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(67)]
    public async Task ExactLedgerPrefixExecutesOnlyPendingCatalogSuffix(int prefixLength)
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await CreateExactPrefixAsync(connection, catalog, prefixLength);
        var engine = CreateEngine();

        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);

        await AssertCurrentStateAsync(connection);
    }

    [Theory]
    [InlineData("MachineStateChangeHistory")]
    [InlineData("MachineActivityPeriodHistory")]
    public async Task Migration009RejectsPreCorrectionDurableHistoryAndRollsBackAtomically(string historyTable)
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await CreateExactPrefixAsync(connection, catalog, prefixLength: 8);
        await SeedPreCorrectionDurableHistoryAsync(connection, historyTable);
        var engine = CreateEngine();

        var failure = await Assert.ThrowsAsync<MigrationExecutionException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.Equal(9, failure.MigrationId);
        Assert.Equal("CorrectCurrentStateDurableOutputIdentity", failure.MigrationName);
        var sqlFailure = Assert.IsType<SqlException>(failure.InnerException);
        Assert.Equal(51009, sqlFailure.Number);

        Assert.False(await ColumnExistsAsync(connection, "dbo.MachineStateChangeHistory", "InstanceId"));
        Assert.False(await ColumnExistsAsync(connection, "dbo.MachineStateChangeHistory", "Sequence"));
        Assert.False(await ColumnExistsAsync(connection, "dbo.MachineActivityPeriodHistory", "InstanceId"));
        Assert.False(await ColumnExistsAsync(connection, "dbo.MachineActivityPeriodHistory", "Sequence"));

        await using var transaction = connection.BeginTransaction();
        var historyStore = new SqlServerMigrationHistoryStore(new FixedUtcClock());
        var history = await historyStore.ReadAsync(connection, transaction, CancellationToken.None);
        Assert.Equal(8, SqlMigrationHistoryPrefixValidator.ValidateExactPrefix(history, catalog));

        var schemaReader = new SqlServerSchemaMetadataReader();
        var schema = await schemaReader.ReadFactoryConnectOwnedSchemaInTransactionAsync(
            connection,
            transaction,
            CancellationToken.None);
        var comparison = SqlSchemaComparator.Compare(SqlRepositorySchemaDescriptors.Post008, schema);
        Assert.True(comparison.IsExactMatch, string.Join(Environment.NewLine, comparison.Differences));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task CompletedDatabaseSecondInvocationIsNoOp()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var engine = CreateEngine();

        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        var firstHistory = await ReadHistoryIdentityAsync(connection);
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        var secondHistory = await ReadHistoryIdentityAsync(connection);

        Assert.Equal(firstHistory, secondHistory);
        await AssertCurrentStateAsync(connection);
    }

    [Fact]
    public async Task PartialUnledgeredFactoryConnectSchemaIsRejectedWithoutMutation()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await ApplySchemaPrefixWithoutLedgerAsync(connection, catalog, prefixLength: 1);
        var engine = CreateEngine();

        await Assert.ThrowsAsync<UnledgeredSchemaIncompatibleException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        await using var transaction = connection.BeginTransaction();
        var ledgerReader = new SqlServerMigrationLedgerMetadataReader();
        var ledgerState = await ledgerReader.ResolveObjectAsync(connection, transaction, CancellationToken.None);
        Assert.Equal(SqlMigrationLedgerObjectKind.Absent, ledgerState.Kind);
        var schemaReader = new SqlServerSchemaMetadataReader();
        var actual = await schemaReader.ReadFactoryConnectOwnedSchemaInTransactionAsync(connection, transaction, CancellationToken.None);
        Assert.Equal(
            UnledgeredDatabaseClassification.PartialOrIncompatibleLegacy,
            SqlUnledgeredDatabaseClassifier.Classify(actual));
        await transaction.RollbackAsync();
    }

    [Theory]
    [InlineData("view")]
    [InlineData("synonym")]
    public async Task NonTableLedgerIdentityIsRejectedBeforeUnledgeredClassification(string occupant)
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ExecuteAsync(connection, "CREATE TABLE dbo.CustomerOwnedProbe (Id int NOT NULL);");
        await ExecuteAsync(
            connection,
            string.Equals(occupant, "view", StringComparison.Ordinal)
                ? "CREATE VIEW dbo.FactoryConnectMigrationHistory AS SELECT 1 AS MigrationId;"
                : "CREATE SYNONYM dbo.FactoryConnectMigrationHistory FOR dbo.CustomerOwnedProbe;");
        var engine = CreateEngine();

        await Assert.ThrowsAsync<SqlMigrationLedgerSchemaException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.False(await ObjectExistsAsync(connection, "dbo.MachineObservation"));
    }

    [Fact]
    public async Task IncompatibleLedgerTableShapeIsRejectedBeforePendingDdl()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ExecuteAsync(connection, "CREATE TABLE dbo.FactoryConnectMigrationHistory (MigrationId int NOT NULL PRIMARY KEY);");
        var engine = CreateEngine();

        await Assert.ThrowsAsync<SqlMigrationLedgerSchemaException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.False(await ObjectExistsAsync(connection, "dbo.MachineObservation"));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("checksum")]
    [InlineData("offset")]
    public async Task InvalidExistingHistoryIsRejectedBeforePendingDdl(string corruption)
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await CreateExactPrefixAsync(connection, catalog, prefixLength: 1);
        await CorruptFirstHistoryRowAsync(connection, corruption);
        var engine = CreateEngine();

        await Assert.ThrowsAsync<SqlMigrationHistoryException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.False(await ObjectExistsAsync(connection, "dbo.MetricInputStream"));
    }

    [Fact]
    public async Task CompleteHistoryWithApplicationSchemaDriftFailsFinalValidation()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await CreateExactPrefixAsync(connection, catalog, catalog.Migrations.Length);
        await ExecuteAsync(connection, "ALTER TABLE dbo.MachineObservation ADD C3UnexpectedColumn int NULL;");
        var engine = CreateEngine();

        await Assert.ThrowsAsync<FinalSchemaValidationException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));

        Assert.True(await ObjectExistsAsync(connection, "dbo.FactoryConnectMigrationHistory"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migration067InstallsHistoricalEvidenceContractAndReruns(bool upgrade)
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        string[] prefix = [];
        if (upgrade)
        {
            await CreateExactPrefixAsync(connection, catalog, 66);
            prefix = await ReadHistoryIdentityAsync(connection);
            Assert.Equal(66, prefix.Length);
            Assert.False(await ObjectExistsAsync(connection, "dbo.ReadHistoricalShiftEvidence"));
        }
        var engine = CreateEngine();
        await engine.ApplyAsync(connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        await AssertCurrentStateAsync(connection);
        var history = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(SqlMigrationTestExpectations.CurrentMigrationVersion, history.Length);
        if (upgrade)
            Assert.Equal(prefix, history.Take(66).ToArray());

        await AssertHistoricalEvidenceContractAsync(connection);
        await engine.ApplyAsync(connection, TimeSpan.FromMinutes(2), CancellationToken.None);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
        await AssertCurrentStateAsync(connection);
        await AssertHistoricalEvidenceContractAsync(connection);
    }

    [Fact]
    public async Task Migration072Preserves071AndDetectsDisabledRequestAttemptTrigger()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await CreateExactPrefixAsync(connection, SqlMigrationCatalog.Load(), 71);
        var prefix = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(71, prefix.Length);
        Assert.False(await ObjectExistsAsync(connection, "dbo.HistoricalVerificationRequestAttempt"));
        var engine = CreateEngine();
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        await AssertCurrentStateAsync(connection);
        var history = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(prefix, history.Take(71).ToArray());
        await ExecuteAsync(connection, "DISABLE TRIGGER dbo.TR_HVRA_Immutable ON dbo.HistoricalVerificationRequestAttempt;");
        var failure = await Assert.ThrowsAsync<FinalSchemaValidationException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Contains("TR_HVRA_Immutable", failure.Message);
        await ExecuteAsync(connection, "ENABLE TRIGGER dbo.TR_HVRA_Immutable ON dbo.HistoricalVerificationRequestAttempt;");
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
    }

    [Fact]
    public async Task Migration071Preserves070AndDetectsDisabledLifecycleTrigger()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await CreateExactPrefixAsync(connection, SqlMigrationCatalog.Load(), 70);
        var prefix = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(70, prefix.Length);
        Assert.False(await ObjectExistsAsync(connection, "dbo.HistoricalVerificationLifecycle"));
        var engine = CreateEngine();
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        await AssertCurrentStateAsync(connection);
        var history = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(prefix, history.Take(70).ToArray());
        await ExecuteAsync(connection, "DISABLE TRIGGER dbo.TR_HVL_Immutable ON dbo.HistoricalVerificationLifecycle;");
        var failure = await Assert.ThrowsAsync<FinalSchemaValidationException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Contains("TR_HVL_Immutable", failure.Message);
        await ExecuteAsync(connection, "ENABLE TRIGGER dbo.TR_HVL_Immutable ON dbo.HistoricalVerificationLifecycle;");
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
    }

    [Fact]
    public async Task Migration070PreservesExact069HistoryAndReruns()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await CreateExactPrefixAsync(connection, SqlMigrationCatalog.Load(), 69);
        var prefix = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(69, prefix.Length);
        Assert.False(await ObjectExistsAsync(connection, "dbo.HistoricalVerificationRequest"));
        Assert.False(await ObjectExistsAsync(connection, "dbo.HistoricalVerificationTarget"));
        var engine = CreateEngine();
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        await AssertCurrentStateAsync(connection);
        Assert.True(await ObjectExistsAsync(connection, "dbo.HistoricalVerificationRequest"));
        Assert.True(await ObjectExistsAsync(connection, "dbo.HistoricalVerificationTarget"));
        var history = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(prefix, history.Take(69).ToArray());
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
        await AssertCurrentStateAsync(connection);

        // Exercise the real metadata reader against both disabled triggers in this isolated database.
        await ExecuteAsync(connection, """
            DISABLE TRIGGER dbo.TR_HVR_Immutable ON dbo.HistoricalVerificationRequest;
            DISABLE TRIGGER dbo.TR_HVT_Immutable ON dbo.HistoricalVerificationTarget;
            """);
        var failure = await Assert.ThrowsAsync<FinalSchemaValidationException>(() =>
            engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Contains("TR_HVR_Immutable", failure.Message);
        Assert.Contains("TR_HVT_Immutable", failure.Message);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
        await ExecuteAsync(connection, """
            ENABLE TRIGGER dbo.TR_HVR_Immutable ON dbo.HistoricalVerificationRequest;
            ENABLE TRIGGER dbo.TR_HVT_Immutable ON dbo.HistoricalVerificationTarget;
            """);
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
    }

    [Fact]
    public async Task Migration069UpgradesExact068PrefixAndReruns()
    {
        await using var database = await IsolatedMigrationDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var catalog = SqlMigrationCatalog.Load();
        await CreateExactPrefixAsync(connection, catalog, 68);
        var prefix = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(68, prefix.Length);
        await using var probe = connection.CreateCommand();
        probe.CommandText = """
            SELECT COUNT(*) FROM sys.indexes
            WHERE object_id=OBJECT_ID('dbo.OperationalMetricPublicationResultArchive')
              AND name='IX_OMPRA_VerificationDiscovery';
            """;
        Assert.Equal(0, (int)(await probe.ExecuteScalarAsync())!);

        var engine = CreateEngine();
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        await AssertCurrentStateAsync(connection);
        var history = await ReadHistoryIdentityAsync(connection);
        Assert.Equal(SqlMigrationTestExpectations.CurrentMigrationVersion, history.Length);
        Assert.Equal(prefix, history.Take(68).ToArray());
        await AssertVerificationDiscoveryIndexAsync(connection);
        await engine.ApplyAsync(connection, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(history, await ReadHistoryIdentityAsync(connection));
        await AssertCurrentStateAsync(connection);
        await AssertVerificationDiscoveryIndexAsync(connection);
    }

    private static async Task AssertVerificationDiscoveryIndexAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CONCAT(c.name, '|', ic.key_ordinal, '|', ic.is_descending_key, '|', ic.is_included_column,
                '|', i.type, '|', i.is_unique, '|', i.is_disabled, '|', i.has_filter)
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
            JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
            WHERE i.object_id=OBJECT_ID('dbo.OperationalMetricPublicationResultArchive')
              AND i.name='IX_OMPRA_VerificationDiscovery'
            ORDER BY ic.index_column_id;
            """;
        var columns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) columns.Add(reader.GetString(0));
        Assert.Equal(
            ["OperationalMetricProjectionProcessorRowId|1|0|0|2|0|0|0",
             "SourceRevisionPosition|2|0|0|2|0|0|0",
             "ResultId|3|0|0|2|0|0|0"],
            columns.ToArray());
    }

    private static async Task AssertHistoricalEvidenceContractAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CONCAT(c.name, '|', TYPE_NAME(c.user_type_id), '|', c.max_length, '|',
                c.scale, '|', COALESCE(c.collation_name, '-'), '|', c.is_nullable)
            FROM sys.table_types t JOIN sys.columns c ON c.object_id = t.type_table_object_id
            WHERE t.schema_id = SCHEMA_ID('dbo') AND t.name = 'ExactShiftRequest'
            ORDER BY c.column_id;
            """;
        var columns = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) columns.Add(reader.GetString(0));
       Assert.Equal(
        ExpectedHistoricalShiftColumns,
        columns.ToArray());
        command.CommandText = """
            SELECT CONCAT(p.name, '|', TYPE_NAME(p.user_type_id), '|', p.is_readonly, '|', p.is_output,
                '|', CASE WHEN TYPE_NAME(p.user_type_id) = 'decimal' THEN CONCAT(p.precision, ',', p.scale)
                          WHEN TYPE_NAME(p.user_type_id) = 'nvarchar' THEN CONVERT(varchar(10), p.max_length)
                          WHEN p.is_readonly = 1 THEN (SELECT SCHEMA_NAME(t.schema_id) FROM sys.types t WHERE t.user_type_id = p.user_type_id) ELSE '-' END)
            FROM sys.parameters p WHERE p.object_id = OBJECT_ID('dbo.ReadHistoricalShiftEvidence', 'P')
            ORDER BY p.parameter_id;
            """;
        var parameters = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) parameters.Add(reader.GetString(0));
      Assert.Equal(
        ExpectedHistoricalShiftParameters,
        parameters.ToArray());
        foreach (var page in new[] { "NULL", "0", "-1", "2049" })
        {
            command.CommandText = "DECLARE @s dbo.ExactShiftRequest; EXEC dbo.ReadHistoricalShiftEvidence 0, 0, 0, 0, " + page + ", @s, 0;";
            var error = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(50001, error.Number);
        }
        command.CommandText = """
            DECLARE @s dbo.ExactShiftRequest;
            DECLARE @i int = 0;
            WHILE @i < 129
            BEGIN
                INSERT @s VALUES ('S', 'A', CONVERT(nvarchar(256), @i), '2026-01-01T00:00:00+00:00', '2026-01-01T08:00:00+00:00');
                SET @i += 1;
            END;
            EXEC dbo.ReadHistoricalShiftEvidence 0, 0, 0, 0, 2048, @s, 0;
            """;
        var batchError = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(50002, batchError.Number);
        command.CommandText = "DECLARE @s dbo.ExactShiftRequest; EXEC dbo.ReadHistoricalShiftEvidence 0, 0, 0, 0, 2048, @s, 0;";
        await using var empty = await command.ExecuteReaderAsync();
        Assert.False(await empty.ReadAsync());
    }

    private static SqlServerMigrationEngine CreateEngine() =>
        new(SqlMigrationCatalog.Load(), new FixedUtcClock());

    private static async Task CreateExactPrefixAsync(SqlConnection connection, SqlMigrationCatalog catalog, int prefixLength)
    {
        Assert.InRange(prefixLength, 0, catalog.Migrations.Length);
        await using var transaction = connection.BeginTransaction();
        await SqlServerMigrationLedgerCreator.CreateAsync(connection, transaction, CancellationToken.None);
        var historyStore = new SqlServerMigrationHistoryStore(new FixedUtcClock());
        for (var index = 0; index < prefixLength; index++)
        {
            var migration = catalog.Migrations[index];
            await SqlServerMigrationExecutor.ExecuteAsync(connection, transaction, migration, CancellationToken.None);
            await historyStore.InsertAsync(connection, transaction, migration, CancellationToken.None);
        }

        await transaction.CommitAsync();
    }

    private static async Task ApplySchemaPrefixWithoutLedgerAsync(SqlConnection connection, SqlMigrationCatalog catalog, int prefixLength)
    {
        Assert.InRange(prefixLength, 0, catalog.Migrations.Length);
        await using var transaction = connection.BeginTransaction();
        for (var index = 0; index < prefixLength; index++)
        {
            await SqlServerMigrationExecutor.ExecuteAsync(connection, transaction, catalog.Migrations[index], CancellationToken.None);
        }

        await transaction.CommitAsync();
    }

    private static async Task SeedPreCorrectionDurableHistoryAsync(
        SqlConnection connection,
        string historyTable)
    {
        var historyInsert = historyTable switch
        {
            "MachineStateChangeHistory" => """
                INSERT INTO dbo.MachineStateChangeHistory
                    (MachineId, StreamKeyBinary, StateProcessorIdOrderKey, ProjectionRevision, OutputOrdinal, Position, PreviousState, CurrentState, OccurredAt)
                VALUES
                    (@MachineId, 0x01, 0x01, 0, 0, 1, 0, 1, '2026-09-04T00:00:00+00:00');
                """,
            "MachineActivityPeriodHistory" => """
                INSERT INTO dbo.MachineActivityPeriodHistory
                    (MachineId, StreamKeyBinary, StateProcessorIdOrderKey, ProjectionRevision, OutputOrdinal, Position, MachineState, StartedAt, EndedAt)
                VALUES
                    (@MachineId, 0x01, 0x01, 0, 0, 1, 1, '2026-09-04T00:00:00+00:00', '2026-09-04T00:01:00+00:00');
                """,
            _ => throw new InvalidOperationException($"Unsupported durable history table '{historyTable}'.")
        };

        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @MachineId uniqueidentifier = NEWID();

            INSERT INTO dbo.ObservationStreamCheckpoint
                (MachineId, StreamKeyBinary, StreamKey, InstanceId, NextSequence)
            VALUES
                (@MachineId, 0x01, N'migration-009-proof', 1, 2);

            INSERT INTO dbo.MachineStateActivityAuthority
                (MachineId, StreamKeyBinary, StateProcessorId, StateProcessorIdOrderKey, Position, MachineState, ActiveState, ActiveStartedAt, LastConsumedInstanceId, ContinuityPolicyIdentity, ContinuityPolicyVersion, ProjectionRevision)
            VALUES
                (@MachineId, 0x01, N'migration-009-proof', 0x01, 1, 1, NULL, NULL, 1, N'preserve', N'1', 0);

            """ + historyInsert;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> ColumnExistsAsync(
        SqlConnection connection,
        string objectName,
        string columnName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COL_LENGTH(@ObjectName, @ColumnName);";
        command.Parameters.AddWithValue("@ObjectName", objectName);
        command.Parameters.AddWithValue("@ColumnName", columnName);
        var result = await command.ExecuteScalarAsync();
        return result is not null && result != DBNull.Value;
    }

    private static async Task CorruptFirstHistoryRowAsync(SqlConnection connection, string corruption)
    {
        var sql = corruption switch
        {
            "name" => "UPDATE dbo.FactoryConnectMigrationHistory SET Name = N'UnexpectedName' WHERE MigrationId = 1;",
            "checksum" => "UPDATE dbo.FactoryConnectMigrationHistory SET CanonicalChecksum = LOWER(CanonicalChecksum) WHERE MigrationId = 1;",
            "offset" => "UPDATE dbo.FactoryConnectMigrationHistory SET AppliedAtUtc = CAST('2026-09-04T05:30:00+05:30' AS datetimeoffset(7)) WHERE MigrationId = 1;",
            _ => throw new InvalidOperationException($"Unsupported history corruption '{corruption}'.")
        };

        await ExecuteAsync(connection, sql);
    }

    private static async Task AssertCurrentStateAsync(SqlConnection connection)
    {
        var catalog = SqlMigrationCatalog.Load();
        await using var transaction = connection.BeginTransaction();
        var ledgerReader = new SqlServerMigrationLedgerMetadataReader();
        var ledgerState = await ledgerReader.ResolveObjectAsync(connection, transaction, CancellationToken.None);
        Assert.Equal(SqlMigrationLedgerObjectKind.UserTable, ledgerState.Kind);
        var ledgerSnapshot = await ledgerReader.ReadSchemaAsync(connection, transaction, Assert.IsType<int>(ledgerState.ObjectId), CancellationToken.None);
        SqlMigrationLedgerSchemaValidator.Validate(ledgerSnapshot);
        var historyStore = new SqlServerMigrationHistoryStore(new FixedUtcClock());
        var history = await historyStore.ReadAsync(connection, transaction, CancellationToken.None);
        Assert.Equal(catalog.Migrations.Length, SqlMigrationHistoryPrefixValidator.ValidateExactPrefix(history, catalog));
        var schemaReader = new SqlServerSchemaMetadataReader();
        var schema = await schemaReader.ReadFactoryConnectOwnedSchemaInTransactionAsync(connection, transaction, CancellationToken.None);
        var comparison = SqlSchemaComparator.Compare(SqlRepositorySchemaDescriptors.Current, schema);
        Assert.True(comparison.IsExactMatch, string.Join(Environment.NewLine, comparison.Differences));
        await transaction.RollbackAsync();
    }

    private static async Task<string[]> ReadHistoryIdentityAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CONCAT(MigrationId, N'|', Name, N'|', CanonicalChecksum, N'|', CONVERT(nvarchar(48), AppliedAtUtc, 127)) FROM dbo.FactoryConnectMigrationHistory ORDER BY MigrationId;";
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values.ToArray();
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> ObjectExistsAsync(SqlConnection connection, string objectName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT OBJECT_ID(@ObjectName, N'U');";
        command.Parameters.AddWithValue("@ObjectName", objectName);
        var result = await command.ExecuteScalarAsync();
        return result is not null && result != DBNull.Value;
    }

    private sealed class FixedUtcClock : ISqlMigrationUtcClock
    {
        public DateTimeOffset UtcNow => new(2026, 9, 4, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class IsolatedMigrationDatabase : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _exists;

        private IsolatedMigrationDatabase(string adminConnectionString, string databaseName, string connectionString)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            ConnectionString = connectionString;
            _exists = true;
        }

        public string ConnectionString { get; }

        public static async Task<IsolatedMigrationDatabase> CreateAsync()
        {
            var sourceConnectionString = Environment.GetEnvironmentVariable(SqlServerTestDatabaseFixture.ConnectionStringEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(sourceConnectionString))
            {
                throw new InvalidOperationException($"{SqlServerTestDatabaseFixture.ConnectionStringEnvironmentVariable} is required for SQL Server integration tests.");
            }

            var sourceBuilder = new SqlConnectionStringBuilder(sourceConnectionString);
            var databaseName = $"FactoryConnect_FC030_C3_{Guid.NewGuid():N}";
            var adminBuilder = new SqlConnectionStringBuilder(sourceBuilder.ConnectionString) { InitialCatalog = "master" };
            await using (var adminConnection = new SqlConnection(adminBuilder.ConnectionString))
            {
                await adminConnection.OpenAsync();
                await using var command = adminConnection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{EscapeIdentifier(databaseName)}];";
                await command.ExecuteNonQueryAsync();
            }

            var databaseBuilder = new SqlConnectionStringBuilder(sourceBuilder.ConnectionString) { InitialCatalog = databaseName };
            return new IsolatedMigrationDatabase(adminBuilder.ConnectionString, databaseName, databaseBuilder.ConnectionString);
        }

        public SqlConnection CreateConnection() => new(ConnectionString);

        public async ValueTask DisposeAsync()
        {
            if (!_exists)
            {
                return;
            }

            await using var connection = new SqlConnection(_adminConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            var escapedIdentifier = EscapeIdentifier(_databaseName);
            var escapedLiteral = EscapeLiteral(_databaseName);
            command.CommandText = $"IF DB_ID(N'{escapedLiteral}') IS NOT NULL BEGIN ALTER DATABASE [{escapedIdentifier}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{escapedIdentifier}]; END;";
            await command.ExecuteNonQueryAsync();
            _exists = false;
        }

        private static string EscapeIdentifier(string value) => value.Replace("]", "]]", StringComparison.Ordinal);

        private static string EscapeLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);
    }
}
