using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class AcquisitionMasterPayloadTests
{
    [Theory]
    [InlineData("http://localhost:5001")]
    [InlineData("https://localhost:5001/agent")]
    public void RoundTripPreservesCommissionedIdentityAndFullSequenceRange(string endpoint)
    {
        var master = new AcquisitionMasterPayload(1, Guid.NewGuid(), endpoint, "GG-003", ulong.MaxValue);
        Assert.Equal(master, AcquisitionMasterPayload.Deserialize(master.Serialize(), master.MachineId));
    }

    [Theory]
    [InlineData("ftp://localhost")]
    [InlineData("http://user:password@localhost")]
    [InlineData("http://localhost?token=secret")]
    [InlineData("http://localhost#fragment")]
    [InlineData("/relative")]
    public void InvalidEndpointsAreRejected(string endpoint)
    {
        var master = new AcquisitionMasterPayload(1, Guid.NewGuid(), endpoint, "GG-003", 1);
        Assert.Throws<ArgumentException>(() => master.Serialize());
    }

    [Fact]
    public void InvalidIdentityVersionAndDeviceAreRejected()
    {
        var master = new AcquisitionMasterPayload(1, Guid.NewGuid(), "http://localhost:5001", "GG-003", 0);
        Assert.Throws<ArgumentException>(() => (master with { Version = 2 }).Validate());
        Assert.Throws<ArgumentException>(() => (master with { MachineId = Guid.Empty }).Validate());
        Assert.Throws<ArgumentException>(() => (master with { DeviceKey = " " }).Validate());
        Assert.Throws<ArgumentException>(() => (master with { DeviceKey = " GG-003" }).Validate());
        Assert.Throws<ArgumentException>(() => AcquisitionMasterPayload.Deserialize(master.Serialize(), Guid.NewGuid()));
    }
}
