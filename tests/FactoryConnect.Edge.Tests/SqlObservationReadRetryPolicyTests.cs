using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FactoryConnect.Edge.Tests;

public sealed class SqlObservationReadRetryPolicyTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(-2)]
    [InlineData(1205)]
    [InlineData(10054)]
    public void ConnectionAndTransientFailuresAreRetryable(int number)
    {
        Assert.True(SqlObservationReadRetryPolicy.IsRetryableNumber(number));
    }

    [Theory]
    [InlineData(18456)]
    [InlineData(4060)]
    [InlineData(208)]
    [InlineData(547)]
    [InlineData(2627)]
    [InlineData(50001)]
    public void AuthenticationSchemaAndIntegrityFailuresRemainFatal(int number)
    {
        Assert.False(SqlObservationReadRetryPolicy.IsRetryableNumber(number));
    }

    [Fact]
    public void NonSqlFailureRemainsFatal()
    {
        var policy = new SqlObservationReadRetryPolicy(
            NullLogger<DurableObservationProcessingWorker>.Instance);
        Assert.False(policy.ShouldRetry(new InvalidOperationException()));
    }

    [Fact]
    public async Task RetryDelayHonorsCancellation()
    {
        var policy = new SqlObservationReadRetryPolicy(
            NullLogger<DurableObservationProcessingWorker>.Instance);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => policy.DelayAsync(new InvalidOperationException(), cancellation.Token));
    }
}
