using Xunit;
using FactoryConnect.Edge;

namespace FactoryConnect.Edge.Tests;

public sealed class BackgroundRetryPolicyTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    [InlineData(5, 60)]
    [InlineData(6, 60)]
    [InlineData(int.MaxValue, 60)]
    public void RetryDelayEscalatesAndCaps(int failures, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds),
            BackgroundRetryPolicy.GetDelay(TimeSpan.FromSeconds(1), failures));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    public void ConfiguredPollingIntervalIsMinimum(int failures)
    {
        var interval = TimeSpan.FromSeconds(90);
        Assert.Equal(interval, BackgroundRetryPolicy.GetDelay(interval, failures));
    }

    [Fact]
    public void SuccessfulCycleCanResumeNormalSubsecondPolling()
    {
        var interval = TimeSpan.FromMilliseconds(250);
        Assert.Equal(TimeSpan.FromSeconds(60), BackgroundRetryPolicy.GetDelay(interval, 6));
        Assert.Equal(interval, BackgroundRetryPolicy.GetDelay(interval, 0));
        Assert.Equal(TimeSpan.FromSeconds(5), BackgroundRetryPolicy.GetDelay(interval, 1));
    }
}
