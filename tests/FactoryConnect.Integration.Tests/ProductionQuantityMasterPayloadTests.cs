using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class ProductionQuantityMasterPayloadTests
{
    [Theory]
    [InlineData(ProductionQuantitySource.CncCounter, "production-quantity")]
    [InlineData(ProductionQuantitySource.CncCounter, "part_count")]
    [InlineData(ProductionQuantitySource.Supervisor, ProductionQuantityMasterPayload.SupervisorStreamKey)]
    public void RoundTripPreservesExplicitSourceAndStream(ProductionQuantitySource source, string stream)
    {
        var master = new ProductionQuantityMasterPayload(1, Guid.NewGuid(), source, stream);
        Assert.Equal(master, ProductionQuantityMasterPayload.Deserialize(master.Serialize(), master.MachineId));
        Assert.Throws<ArgumentException>(() => ProductionQuantityMasterPayload.Deserialize(master.Serialize(), Guid.NewGuid()));
    }

    [Theory]
    [InlineData(ProductionQuantitySource.Unspecified, "production-quantity")]
    [InlineData((ProductionQuantitySource)99, "production-quantity")]
    [InlineData(ProductionQuantitySource.CncCounter, ProductionQuantityMasterPayload.SupervisorStreamKey)]
    [InlineData(ProductionQuantitySource.Supervisor, "production-quantity")]
    [InlineData(ProductionQuantitySource.CncCounter, "")]
    [InlineData(ProductionQuantitySource.CncCounter, " part_count")]
    public void InvalidSourceOrStreamFailsClosed(ProductionQuantitySource source, string stream)
    {
        Assert.Throws<ArgumentException>(() =>
            new ProductionQuantityMasterPayload(1, Guid.NewGuid(), source, stream).Serialize());
    }

    [Fact]
    public void VersionAndMachineIdentityAreRequired()
    {
        Assert.Throws<ArgumentException>(() =>
            new ProductionQuantityMasterPayload(2, Guid.NewGuid(), ProductionQuantitySource.CncCounter, "part_count").Serialize());
        Assert.Throws<ArgumentException>(() =>
            new ProductionQuantityMasterPayload(1, Guid.Empty, ProductionQuantitySource.CncCounter, "part_count").Serialize());
    }
}
