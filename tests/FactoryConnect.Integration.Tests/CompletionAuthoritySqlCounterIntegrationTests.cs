using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class CompletionAuthoritySqlCounterIntegrationTests(
    SqlServerTestDatabaseFixture fixture)
    : IClassFixture<SqlServerTestDatabaseFixture>
{
    [Fact]
    public async Task CountsActualExecutionsAndIsolatesConnections()
    {
        using var counter = new CompletionAuthoritySqlCounter(
            fixture.ConnectionString);

        using var unrelatedCounter = new CompletionAuthoritySqlCounter(
            fixture.ConnectionString);

        await using var connection = new SqlConnection(
            counter.ConnectionString);

        await using var unrelated = new SqlConnection(
            unrelatedCounter.ConnectionString);

        await connection.OpenAsync();
        await unrelated.OpenAsync();

        Assert.Empty(counter.Executions);
        Assert.Empty(unrelatedCounter.Executions);

        // Execute the same command object twice.
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(1 AS int);";

        Assert.Equal(1, await command.ExecuteScalarAsync());
        Assert.Equal(1, await command.ExecuteScalarAsync());

        Assert.Equal(2, counter.Executions.Length);
        Assert.Empty(unrelatedCounter.Executions);

        // A separate connection must not contaminate the counter.
        await using var otherCommand = unrelated.CreateCommand();
        otherCommand.CommandText = "SELECT CAST(2 AS int);";

        Assert.Equal(2, await otherCommand.ExecuteScalarAsync());

        Assert.Equal(2, counter.Executions.Length);
        Assert.Single(unrelatedCounter.Executions);

        // A deterministic SQL failure without persistent changes.
        command.CommandText =
            "THROW 51000, 'SQL counter qualification', 1;";

        var error = await Assert.ThrowsAsync<SqlException>(
            async () =>
            {
                _ = await command.ExecuteScalarAsync();
            });

        Assert.Equal(51000, error.Number);

        // Confirm subsequent executions remain observable.
        command.CommandText = "SELECT CAST(3 AS int);";
        Assert.Equal(3, await command.ExecuteScalarAsync());

        var executions = counter.Executions;

        Assert.Equal(4, executions.Length);
        Assert.Equal(3, executions.Count(x => !x.Failed));
        Assert.Single(executions, x => x.Failed);

        Assert.All(executions, execution =>
        {
            Assert.True(double.IsFinite(
                execution.ElapsedMilliseconds));
            Assert.True(execution.ElapsedMilliseconds >= 0);
        });

        Assert.Equal(0, counter.PendingCount);
        Assert.Equal(0, unrelatedCounter.PendingCount);

        Assert.Null(counter.ListenerError);
        Assert.Null(unrelatedCounter.ListenerError);

        Assert.Single(unrelatedCounter.Executions);
        Assert.False(unrelatedCounter.Executions[0].Failed);
    }
}
