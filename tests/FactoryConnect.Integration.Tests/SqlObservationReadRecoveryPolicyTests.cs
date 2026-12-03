using FactoryConnect.Edge;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FactoryConnect.Integration.Tests;

public sealed class SqlObservationReadRecoveryPolicyTests
{
    [Theory]
    [InlineData(-2)]
    [InlineData(53)]
    [InlineData(64)]
    [InlineData(121)]
    [InlineData(233)]
    [InlineData(258)]
    [InlineData(1205)]
    [InlineData(10053)]
    [InlineData(10054)]
    [InlineData(10060)]
    [InlineData(10061)]
    [InlineData(11001)]
    [InlineData(18461)]
    public void TransientReadFailuresAreRetryable(int number) =>
        Assert.True(SqlObservationReadRetryPolicy.IsRetryableNumber(number));

    [Theory]
    [InlineData(18456)]
    [InlineData(4060)]
    [InlineData(208)]
    [InlineData(2627)]
    [InlineData(547)]
    public void PermanentFailuresAreNotRetryable(int number) =>
        Assert.False(SqlObservationReadRetryPolicy.IsRetryableNumber(number));

    [Fact]
    public async Task CancellationInterruptsRetryDelay()
    {
        var policy = new SqlObservationReadRetryPolicy(
            NullLogger<DurableObservationProcessingWorker>.Instance);
        Assert.False(policy.ShouldRetry(new InvalidOperationException()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            policy.DelayAsync(new TimeoutException(), cancellation.Token));
    }
}
