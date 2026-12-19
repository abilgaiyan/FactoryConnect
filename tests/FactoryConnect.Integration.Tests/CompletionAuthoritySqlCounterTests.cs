using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

public sealed class CompletionAuthoritySqlCounterTests
{
    [Fact]
    public void CounterUsesUniqueApplicationIdentity()
    {
        const string connectionString =
            "Server=localhost;Database=FactoryConnect_Test;Integrated Security=true;";

        using var first = new CompletionAuthoritySqlCounter(connectionString);
        using var second = new CompletionAuthoritySqlCounter(connectionString);

        var firstBuilder = new SqlConnectionStringBuilder(first.ConnectionString);
        var secondBuilder = new SqlConnectionStringBuilder(second.ConnectionString);

        Assert.NotEqual(firstBuilder.ApplicationName, secondBuilder.ApplicationName);
        Assert.Equal("FactoryConnect_Test", firstBuilder.InitialCatalog);
        Assert.Equal("localhost", firstBuilder.DataSource);
        Assert.True(firstBuilder.IntegratedSecurity);
        Assert.Empty(first.Executions);
        Assert.Equal(0, first.PendingCount);
        Assert.Null(first.ListenerError);
    }
}
