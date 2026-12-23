using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerRuntimeSchemaCompatibilityVerifierIntegrationTests
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task UninitializedDatabaseIsReportedWithoutCreatingLedgerOrSchema()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.DatabaseUninitialized, result.Classification);
        Assert.False(result.IsCompatible);
        Assert.False(await ObjectExistsAsync(connection, "dbo.FactoryConnectMigrationHistory"));
        Assert.False(await ObjectExistsAsync(connection, "dbo.MachineObservation"));
    }

    [Fact]
    public async Task ExactCurrentHistoryAndSchemaAreCompatible()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.Compatible, result.Classification);
        Assert.True(result.IsCompatible);
    }

    [Fact]
    public async Task ExactHistoryWithLiveSchemaDriftIsNotCompatible()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);
        await ExecuteAsync(
            connection,
            "ALTER TABLE dbo.MachineObservation ADD D3UnexpectedColumn int NULL;");

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.MigrationSchemaDrift, result.Classification);
        Assert.False(result.IsCompatible);
    }

    [Fact]
    public async Task ExactHistoryPrefixIsPendingAndVerifierDoesNotApplyMissingHistory()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);
        await ExecuteAsync(
            connection,
            "DELETE FROM dbo.FactoryConnectMigrationHistory WHERE MigrationId = (SELECT MAX(MigrationId) FROM dbo.FactoryConnectMigrationHistory);");

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.MigrationPending, result.Classification);
        Assert.False(result.IsCompatible);
        Assert.Equal(SqlMigrationCatalog.Load().Migrations.Length - 1, await CountHistoryRowsAsync(connection));
    }

    [Fact]
    public async Task InteriorHistoryGapIsMismatchAndVerifierDoesNotRepairIt()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);
        await ExecuteAsync(connection,
            "DELETE FROM dbo.FactoryConnectMigrationHistory WHERE MigrationId = 1;");

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.MigrationIdentityMismatch, result.Classification);
        Assert.False(result.IsCompatible);
        Assert.Equal(SqlMigrationCatalog.Load().Migrations.Length - 1, await CountHistoryRowsAsync(connection));
    }

    [Fact]
    public async Task MalformedPersistedHistoryIsClassifiedByRuntimeReaderRatherThanThrown()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);
        await ExecuteAsync(
            connection,
            "UPDATE dbo.FactoryConnectMigrationHistory SET CanonicalChecksum = LOWER(CanonicalChecksum) WHERE MigrationId = 1;");

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.MigrationHistoryInvalid, result.Classification);
        Assert.False(result.IsCompatible);
    }

    [Fact]
    public async Task ExactLegacyPost004SchemaWithoutLedgerRequiresAdoptionAndRemainsUnchanged()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplySchemaPrefixWithoutLedgerAsync(
            connection,
            SqlMigrationCatalog.Load(),
            LegacyPost004MigrationHistory.Entries.Length);

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.LegacyAdoptionRequired, result.Classification);
        Assert.False(result.IsCompatible);
        Assert.False(await ObjectExistsAsync(connection, "dbo.FactoryConnectMigrationHistory"));
        Assert.True(await ObjectExistsAsync(connection, "dbo.MachineObservation"));
        Assert.False(await ObjectExistsAsync(connection, "dbo.OperationalMetricProjection"));
    }

    [Fact]
    public async Task IncompatibleUnledgeredOwnedSchemaIsRejectedWithoutRepair()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);
        await ExecuteAsync(connection, "DROP TABLE dbo.FactoryConnectMigrationHistory;");
        await ExecuteAsync(
            connection,
            "ALTER TABLE dbo.MachineObservation ADD D3UnexpectedColumn int NULL;");

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.UnledgeredSchemaIncompatible, result.Classification);
        Assert.False(result.IsCompatible);
        Assert.False(await ObjectExistsAsync(connection, "dbo.FactoryConnectMigrationHistory"));
        Assert.True(await ColumnExistsAsync(connection, "dbo.MachineObservation", "D3UnexpectedColumn"));
    }

    [Fact]
    public async Task IncompatibleObjectAtLedgerIdentityIsLedgerSchemaInvalid()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ExecuteAsync(
            connection,
            "CREATE VIEW dbo.FactoryConnectMigrationHistory AS SELECT CAST(1 AS int) AS MigrationId;");

        var result = await VerifyAsync(connection);

        Assert.Equal(SqlRuntimeCompatibilityClassification.MigrationLedgerSchemaInvalid, result.Classification);
        Assert.False(result.IsCompatible);
    }

    [Fact]
    public async Task SharedRuntimeLockUsesSameResourceAndBlocksExclusiveMigrationLock()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var sharedConnection = database.CreateConnection();
        await using var exclusiveConnection = database.CreateConnection();
        await sharedConnection.OpenAsync();
        await exclusiveConnection.OpenAsync();

        await using var sharedScope = await SqlServerMigrationTransactionScope.BeginSharedAsync(
            sharedConnection,
            LockTimeout,
            CancellationToken.None);

        var failure = await Assert.ThrowsAsync<SqlMigrationLockAcquisitionException>(() =>
            SqlServerMigrationTransactionScope.BeginAsync(
                exclusiveConnection,
                TimeSpan.Zero,
                CancellationToken.None));

        Assert.True(failure.ReturnCode < 0);
        await sharedScope.RollbackAsync(CancellationToken.None);
    }

    [Fact]
    public async Task VerificationAttemptSchemaDriftIsRejected()
    {
        await using var database = await IsolatedRuntimeCompatibilityDatabase.CreateAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        await ApplyCurrentAsync(connection);

        var migration = SqlMigrationCatalog.Load().Migrations.Single(
            static item => item.MigrationId == 68);

        var historyCount = await CountHistoryRowsAsync(connection);
        Assert.Equal(SqlMigrationTestExpectations.CurrentMigrationVersion, historyCount);

        var mutations = new (string Name, string Sql)[]
        {
            ("Missing table",
                "DROP TABLE dbo.OperationalMetricVerificationAttempt;"),

            ("Missing trigger",
                "DROP TRIGGER dbo.TR_OMVA_Immutable;"),

            ("Disabled trigger",
                "DISABLE TRIGGER dbo.TR_OMVA_Immutable ON dbo.OperationalMetricVerificationAttempt;"),

            ("Modified trigger",
                """
                ALTER TRIGGER dbo.TR_OMVA_Immutable
                ON dbo.OperationalMetricVerificationAttempt
                AFTER UPDATE, DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                END;
                """),

            ("Incorrect contract key length",
                """
                DROP INDEX IX_OMVA_ResultContract
                    ON dbo.OperationalMetricVerificationAttempt;
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    DROP CONSTRAINT CK_OMVA_Contract;
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    ALTER COLUMN VerificationContractKey varbinary(510) NOT NULL;
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    ADD CONSTRAINT CK_OMVA_Contract CHECK
                    (DATALENGTH(VerificationContractKey) BETWEEN 2 AND 512
                     AND DATALENGTH(VerificationContractKey) % 2 = 0);
                CREATE NONCLUSTERED INDEX IX_OMVA_ResultContract
                    ON dbo.OperationalMetricVerificationAttempt
                    (ResultId, VerificationContractKey, Outcome);
                """),

            ("Disabled check constraint",
                """
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    NOCHECK CONSTRAINT CK_OMVA_Outcome;
                """),

            ("Untrusted check constraint",
                """
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    NOCHECK CONSTRAINT CK_OMVA_Outcome;
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    WITH NOCHECK CHECK CONSTRAINT CK_OMVA_Outcome;
                """),

            ("Missing foreign key",
                """
                ALTER TABLE dbo.OperationalMetricVerificationAttempt
                    DROP CONSTRAINT FK_OMVA_Result;
                """),

            ("Incorrect index ordering",
                """
                DROP INDEX IX_OMVA_ResultContract
                    ON dbo.OperationalMetricVerificationAttempt;
                CREATE NONCLUSTERED INDEX IX_OMVA_ResultContract
                    ON dbo.OperationalMetricVerificationAttempt
                    (VerificationContractKey, ResultId, Outcome);
                """)
        };

        foreach (var mutation in mutations)
        {
            var baseline = await VerifyAsync(connection);
            Assert.Equal(
                SqlRuntimeCompatibilityClassification.Compatible,
                baseline.Classification);

            await ExecuteAsync(connection, mutation.Sql);

            var result = await VerifyAsync(connection);

            Assert.True(
                result.Classification ==
                    SqlRuntimeCompatibilityClassification.MigrationSchemaDrift,
                $"{mutation.Name}: unexpected classification {result.Classification}.");

            Assert.False(result.IsCompatible);
            Assert.Equal(historyCount, await CountHistoryRowsAsync(connection));

            await using var transaction = connection.BeginTransaction();

            await using (var reset = connection.CreateCommand())
            {
                reset.Transaction = transaction;
                reset.CommandText =
                    "DROP TABLE IF EXISTS dbo.OperationalMetricVerificationAttempt;";
                await reset.ExecuteNonQueryAsync();
            }

            await SqlServerMigrationExecutor.ExecuteAsync(
                connection,
                transaction,
                migration,
                CancellationToken.None);

            await transaction.CommitAsync();

            var restored = await VerifyAsync(connection);
            Assert.Equal(
                SqlRuntimeCompatibilityClassification.Compatible,
                restored.Classification);
            Assert.True(restored.IsCompatible);
            Assert.Equal(historyCount, await CountHistoryRowsAsync(connection));
        }
    }


    private static async Task<SqlRuntimeCompatibilityResult> VerifyAsync(SqlConnection connection) =>
        await SqlServerRuntimeSchemaCompatibilityVerifier.CreateDefault().VerifyAsync(
            connection,
            LockTimeout,
            CancellationToken.None);

    private static async Task ApplyCurrentAsync(SqlConnection connection) =>
        await SqlServerMigrationEngine.CreateDefault().ApplyAsync(
            connection,
            LockTimeout,
            CancellationToken.None);

    private static async Task ApplySchemaPrefixWithoutLedgerAsync(
        SqlConnection connection,
        SqlMigrationCatalog catalog,
        int prefixLength)
    {
        Assert.InRange(prefixLength, 0, catalog.Migrations.Length);
        await using var transaction = connection.BeginTransaction();
        for (var index = 0; index < prefixLength; index++)
        {
            await SqlServerMigrationExecutor.ExecuteAsync(
                connection,
                transaction,
                catalog.Migrations[index],
                CancellationToken.None);
        }

        await transaction.CommitAsync();
    }

    private static async Task<int> CountHistoryRowsAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dbo.FactoryConnectMigrationHistory;";
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<bool> ObjectExistsAsync(SqlConnection connection, string objectName)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT OBJECT_ID(@ObjectName, N'U');";
        command.Parameters.AddWithValue("@ObjectName", objectName);
        var result = await command.ExecuteScalarAsync();
        return result is not null && result != DBNull.Value;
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

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private sealed class IsolatedRuntimeCompatibilityDatabase : IAsyncDisposable
    {
        private readonly string _adminConnectionString;
        private readonly string _databaseName;
        private bool _exists;

        private IsolatedRuntimeCompatibilityDatabase(
            string adminConnectionString,
            string databaseName,
            string connectionString)
        {
            _adminConnectionString = adminConnectionString;
            _databaseName = databaseName;
            ConnectionString = connectionString;
            _exists = true;
        }

        public string ConnectionString { get; }

        public static async Task<IsolatedRuntimeCompatibilityDatabase> CreateAsync()
        {
            var sourceConnectionString = Environment.GetEnvironmentVariable(
                SqlServerTestDatabaseFixture.ConnectionStringEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(sourceConnectionString))
            {
                throw new InvalidOperationException(
                    $"{SqlServerTestDatabaseFixture.ConnectionStringEnvironmentVariable} is required for SQL Server integration tests.");
            }

            var sourceBuilder = new SqlConnectionStringBuilder(sourceConnectionString);
            var databaseName = $"FactoryConnect_FC030_D3_{Guid.NewGuid():N}";
            var adminBuilder = new SqlConnectionStringBuilder(sourceBuilder.ConnectionString)
            {
                InitialCatalog = "master",
            };

            await using (var adminConnection = new SqlConnection(adminBuilder.ConnectionString))
            {
                await adminConnection.OpenAsync();
                await using var command = adminConnection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{EscapeIdentifier(databaseName)}];";
                await command.ExecuteNonQueryAsync();
            }

            var databaseBuilder = new SqlConnectionStringBuilder(sourceBuilder.ConnectionString)
            {
                InitialCatalog = databaseName,
            };

            return new IsolatedRuntimeCompatibilityDatabase(
                adminBuilder.ConnectionString,
                databaseName,
                databaseBuilder.ConnectionString);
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
            command.CommandText =
                $"IF DB_ID(N'{escapedLiteral}') IS NOT NULL " +
                "BEGIN " +
                $"ALTER DATABASE [{escapedIdentifier}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                $"DROP DATABASE [{escapedIdentifier}]; " +
                "END;";
            await command.ExecuteNonQueryAsync();
            _exists = false;
        }

        private static string EscapeIdentifier(string value) =>
            value.Replace("]", "]]", StringComparison.Ordinal);

        private static string EscapeLiteral(string value) =>
            value.Replace("'", "''", StringComparison.Ordinal);
    }
}
