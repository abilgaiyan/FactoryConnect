using FactoryConnect.Core.Metrics;

namespace FactoryConnect.Core.Tests;

public sealed class QualityRejectionCalculatorTests
{
    [Fact]
    public void UsesQuantitiesRatherThanAverageRatios()
    {
        var result = QualityRejectionCalculator.Calculate([new(90,100),new(891,900)]);
        Assert.Equal(1000m,result.TotalQuantity);
        Assert.Equal(981m,result.GoodQuantity);
        Assert.Equal(19m,result.RejectedQuantity);
        Assert.Equal(0.981m,result.Quality);
        Assert.Equal(0.019m,result.RejectionRate);
    }

    [Fact]
    public void ZeroProductionDoesNotInventQuality()
    {
        var result = QualityRejectionCalculator.Calculate([new(0,0)]);
        Assert.Equal(0m,result.RejectedQuantity);
        Assert.Null(result.Quality);
        Assert.Null(result.RejectionRate);
    }

    [Fact]
    public void ConfirmedZeroDoesNotDiluteQualifiedProduction()
    {
        var result = QualityRejectionCalculator.Calculate([new(0,0),new(95,100)]);
        Assert.Equal(100m,result.TotalQuantity);
        Assert.Equal(95m,result.GoodQuantity);
        Assert.Equal(5m,result.RejectedQuantity);
        Assert.Equal(0.95m,result.Quality);
    }

    [Fact]
    public void MissingOrInvalidEvidenceWithholdsTotals()
    {
        Assert.Null(QualityRejectionCalculator.Calculate([new(90,100),null]).TotalQuantity);
        Assert.Null(QualityRejectionCalculator.Calculate([new(101,100)]).TotalQuantity);
        Assert.Null(QualityRejectionCalculator.Calculate([new(-1,100)]).TotalQuantity);
        Assert.Null(QualityRejectionCalculator.Calculate([]).TotalQuantity);
    }
}
