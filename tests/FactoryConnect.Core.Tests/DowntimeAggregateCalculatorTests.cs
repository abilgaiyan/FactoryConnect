using FactoryConnect.Core.Metrics;
using Xunit;

namespace FactoryConnect.Core.Tests;

public sealed class DowntimeAggregateCalculatorTests
{
    [Fact]
    public void SumsReasonsAndUnclassifiedLoss()
    {
        var result = DowntimeAggregateCalculator.Calculate([
            new([new("Setup",30),new("Fault",20)],10),
            new([new("Fault",40)],5)]);
        Assert.NotNull(result);
        Assert.Equal(60m,result.Classified[0].Seconds);
        Assert.Equal("Fault",result.Classified[0].ReasonCode);
        Assert.Equal(15m,result.UnclassifiedSeconds);
    }

    [Fact]
    public void WithholdsMissingEvidence()
    {
        Assert.Null(DowntimeAggregateCalculator.Calculate([new([],0),null]));
        Assert.Null(DowntimeAggregateCalculator.Calculate([]));
        Assert.NotNull(DowntimeAggregateCalculator.Calculate([new([],0)]));
    }
}
