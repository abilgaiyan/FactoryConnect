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

    [Theory]
    [InlineData(HistoricalVerificationRequestMode.PendingOnly)]
    [InlineData(HistoricalVerificationRequestMode.Reverify)]
    public void RequestFreezesExactTargetsAndActor(HistoricalVerificationRequestMode mode)
    {
        var identity = ArchiveIdentity();
        var targets = new[] { identity };
        var actor = Guid.NewGuid();
        var request = Guid.NewGuid();
        var when = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromMinutes(330));
        var batch = new HistoricalVerificationRequestBatch(request, actor, when, mode, targets);
        targets[0] = ArchiveIdentity();
        Assert.Equal(request, batch.RequestId);
        Assert.Equal(actor, batch.RequestedByUserId);
        Assert.Equal(mode, batch.Mode);
        Assert.Equal(TimeSpan.Zero, batch.RequestedAtUtc.Offset);
        Assert.Equal(DateTimeOffset.UnixEpoch, batch.RequestedAtUtc);
        Assert.Same(identity, Assert.Single(batch.Identities));
        var list = Assert.IsAssignableFrom<IList<HistoricalVerificationIdentity>>(batch.Identities);
        Assert.Throws<NotSupportedException>(() => { list[0] = targets[0]; });
    }

    [Fact]
    public void RequestRejectsMissingAttributionAndImplicitMode()
    {
        var id = Guid.NewGuid();
        var time = DateTimeOffset.UnixEpoch;
        var targets = new[] { ArchiveIdentity() };
        const HistoricalVerificationRequestMode mode = HistoricalVerificationRequestMode.PendingOnly;
        Assert.Throws<ArgumentException>(() => new HistoricalVerificationRequestBatch(Guid.Empty, id, time, mode, targets));
        Assert.Throws<ArgumentException>(() => new HistoricalVerificationRequestBatch(id, Guid.Empty, time, mode, targets));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoricalVerificationRequestBatch(id, id, time, default, targets));
    }

    [Fact]
    public void BatchRejectsAmbiguousOrIncompatibleTargets()
    {
        var first = ArchiveIdentity();
        var cut = first.SourceCut;
        var otherCut = new MetricAggregationCheckpoint(cut.ProcessorId, cut.StreamId, new MetricInputPosition(2));
        var otherResult = new OperationalMetricPublicationMetadata(2, AvailabilityContainmentV1.PolicyId, new string('B', 64), null);
        var otherMachine = ArchiveIdentity();
        HistoricalVerificationIdentity[] incompatible =
        [
            first,
            new(first.ProcessorId, otherCut, otherResult, first.VerificationContract),
            new(otherMachine.ProcessorId, otherMachine.SourceCut, otherResult, first.VerificationContract),
            new(first.ProcessorId, cut, otherResult, first.VerificationContract + " ")
        ];
        foreach (var target in incompatible)
            Assert.Throws<ArgumentException>(() => HistoricalVerificationBatch.Snapshot([first, target]));
        Assert.Throws<ArgumentNullException>(() => HistoricalVerificationBatch.Snapshot([first, null!]));
        Assert.Throws<ArgumentOutOfRangeException>(() => HistoricalVerificationBatch.Snapshot([]));
    }

    [Fact]
    public void BatchPreservesOrderAtLimitAndNeverTruncates()
    {
        var first = ArchiveIdentity();
        var targets = Enumerable.Range(1, 129).Select(i => new HistoricalVerificationIdentity(
            first.ProcessorId, first.SourceCut,
            new(2, AvailabilityContainmentV1.PolicyId, i.ToString("X64", System.Globalization.CultureInfo.InvariantCulture), null),
            first.VerificationContract)).ToArray();
        Assert.Equal<HistoricalVerificationIdentity>(targets[..128], HistoricalVerificationBatch.Snapshot(targets[..128]));
        Assert.Throws<ArgumentOutOfRangeException>(() => HistoricalVerificationBatch.Snapshot(targets));
    }

    private static HistoricalVerificationIdentity ArchiveIdentity()
    {
        var source = Identity();
        return new(source.ProcessorId, source.SourceCut, source.Publication, "historical/archive-result/1");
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
