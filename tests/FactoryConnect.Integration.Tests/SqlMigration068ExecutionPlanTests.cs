using FactoryConnect.Persistence.SqlServer;
using Xunit;

namespace FactoryConnect.Integration.Tests;

public sealed class SqlMigration068ExecutionPlanTests
{
    private static SqlMigrationDescriptor LoadMigration() =>
        SqlMigrationCatalog.Load().Migrations.Single(
            migration => migration.MigrationId == 68);

    [Fact]
    public void ReviewedMigrationHasExactlyTwoCompilationBatches()
    {
        var migration = LoadMigration();
        var batches = SqlMigrationExecutionBatches.For(migration);

        Assert.Equal(2, batches.Length);
        Assert.StartsWith("CREATE TRIGGER", batches[1].TrimStart());

        Assert.Equal(
            migration.CanonicalSql.ReplaceLineEndings("\n"),
            string.Join(
                "\n" + SqlMigrationExecutionBatches.Marker + "\n",
                batches));
    }

    [Fact]
    public void IncorrectMigrationIdentityIsRejected()
    {
        var migration = LoadMigration();

        Assert.Throws<InvalidDataException>(() =>
            SqlMigrationExecutionBatches.For(
                migration with { Name = "Other" }));

        Assert.Throws<InvalidDataException>(() =>
            SqlMigrationExecutionBatches.For(
                migration with { MigrationId = 69 }));

        Assert.Throws<InvalidDataException>(() =>
            SqlMigrationExecutionBatches.For(
                migration with { ResourceName = "Other.sql" }));
    }

    [Fact]
    public void MissingCompilationBoundaryIsRejected()
    {
        var migration = LoadMigration();

        Assert.Throws<InvalidDataException>(() =>
            SqlMigrationExecutionBatches.For(migration with
            {
                CanonicalSql = migration.CanonicalSql.Replace(
                    SqlMigrationExecutionBatches.Marker,
                    "-- missing boundary --",
                    StringComparison.Ordinal)
            }));
    }

    [Fact]
    public void AdditionalCompilationBoundaryIsRejected()
    {
        var migration = LoadMigration();

        Assert.Throws<InvalidDataException>(() =>
            SqlMigrationExecutionBatches.For(migration with
            {
                CanonicalSql = migration.CanonicalSql +
                    "\n" + SqlMigrationExecutionBatches.Marker +
                    "\nSELECT 1;"
            }));
    }

    [Fact]
    public void IncorrectTriggerBoundaryIsRejected()
    {
        var migration = LoadMigration();

        Assert.Throws<InvalidDataException>(() =>
            SqlMigrationExecutionBatches.For(migration with
            {
                CanonicalSql = migration.CanonicalSql.Replace(
                    "\nCREATE TRIGGER",
                    "\nSELECT 1;\nCREATE TRIGGER",
                    StringComparison.Ordinal)
            }));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void LineEndingsDoNotChangeExecutionPlan(string newline)
    {
        var migration = LoadMigration();

        Assert.Equal(
            SqlMigrationExecutionBatches.For(migration),
            SqlMigrationExecutionBatches.For(migration with
            {
                CanonicalSql =
                    migration.CanonicalSql.ReplaceLineEndings(newline)
            }));
    }
}
