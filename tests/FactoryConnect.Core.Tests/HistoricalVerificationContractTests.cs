using FactoryConnect.Abstractions;

namespace FactoryConnect.Core.Tests;

public sealed class HistoricalVerificationContractTests
{
    [Fact]
    public void ExactIdentityIsRequired()
    {
        var identity = Identity();
        var verified = Attempt(identity, HistoricalVerificationOutcome.Verified);
        Assert.Equal(HistoricalVerificationStatus.Verified, HistoricalVerificationAttempt.ResolveStatus(identity, [verified]));
        var cut = identity.SourceCut;
        HistoricalVerificationIdentity[] others =
        [
            new(identity.ProcessorId, new(cut.ProcessorId, cut.StreamId, new MetricInputPosition(2)), identity.Publication, identity.VerificationContract),
            new(identity.ProcessorId, cut, new(2, AvailabilityContainmentV1.PolicyId, new string('B', 64), null), identity.VerificationContract),
            new(identity.ProcessorId, cut, identity.Publication, "historical/2"),
            Identity()
        ];
        foreach (var other in others)
            Assert.Equal(HistoricalVerificationStatus.Pending, HistoricalVerificationAttempt.ResolveStatus(other, [verified]));
    }

    [Theory]
    [InlineData(HistoricalVerificationOutcome.MissingHistoricalAuthority)]
    [InlineData(HistoricalVerificationOutcome.UnsupportedCodec)]
    [InlineData(HistoricalVerificationOutcome.OperationalFailure)]
    [InlineData(HistoricalVerificationOutcome.Cancelled)]
    public void IncompleteAttemptCannotEstablishOrEraseIntegrity(HistoricalVerificationOutcome outcome)
    {
        var identity = Identity();
        var incomplete = Attempt(identity, outcome);
        var verified = Attempt(identity, HistoricalVerificationOutcome.Verified);
        var invalid = Attempt(identity, HistoricalVerificationOutcome.IntegrityDiscrepancy);
        Assert.Equal(HistoricalVerificationStatus.Pending, HistoricalVerificationAttempt.ResolveStatus(identity, [incomplete]));
        Assert.Equal(HistoricalVerificationStatus.Verified, HistoricalVerificationAttempt.ResolveStatus(identity, [verified, incomplete]));
        Assert.Equal(HistoricalVerificationStatus.Invalid, HistoricalVerificationAttempt.ResolveStatus(identity, [invalid, incomplete]));
        Assert.Equal(HistoricalVerificationStatus.Invalid, HistoricalVerificationAttempt.ResolveStatus(identity, [verified, invalid]));
        Assert.Equal(HistoricalVerificationStatus.Invalid, HistoricalVerificationAttempt.ResolveStatus(identity, [invalid, verified]));
    }

    [Fact]
    public void RejectsLegacyAndForeignProcessor()
    {
        var identity = Identity();
        Assert.Throws<ArgumentException>(() => new HistoricalVerificationIdentity(identity.ProcessorId, identity.SourceCut,
            OperationalMetricPublicationMetadata.Legacy, identity.VerificationContract));
        Assert.Throws<ArgumentException>(() => new HistoricalVerificationIdentity(Identity().ProcessorId, identity.SourceCut,
            identity.Publication, identity.VerificationContract));
    }

    [Fact]
    public void RejectsInvalidAttemptShape()
    {
        var identity = Identity();
        var now = DateTimeOffset.UnixEpoch;
        Assert.Throws<ArgumentException>(() => new HistoricalVerificationAttempt(Guid.Empty, identity, now, now, HistoricalVerificationOutcome.Verified));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoricalVerificationAttempt(Guid.NewGuid(), identity, now, now.AddSeconds(-1), HistoricalVerificationOutcome.Verified));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoricalVerificationAttempt(Guid.NewGuid(), identity, now, now, default));
    }

    private static HistoricalVerificationIdentity Identity()
    {
        var machine = MachineId.New();
        return new(AvailabilityContainmentV1.ProjectionProcessorId(machine),
            new(new MetricAggregationProcessorId("aggregation"), new MetricInputStreamId(machine, "input"), new MetricInputPosition(1)),
            new(2, AvailabilityContainmentV1.PolicyId, new string('A', 64), null), "historical/1");
    }

    private static HistoricalVerificationAttempt Attempt(HistoricalVerificationIdentity identity, HistoricalVerificationOutcome outcome) =>
        new(Guid.NewGuid(), identity, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1), outcome);
}
