using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationWorkReaderIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task PendingDiscoveryIsBoundedDeterministicAndContractSpecific()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var (other, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(other, null, default);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var discovery = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var all = await discovery.ReadPendingAsync(contract, 128);
        Assert.True(all.Count >= 3);
        Assert.True(all.Count <= 128);
        Assert.True(all.Select(x => x.SourceCut.StreamId).Distinct().Count() >= 2);
        Assert.Contains(all.GroupBy(x => x.SourceCut), g => g.Count() > 1);
        Assert.Equal(all.Take(2).ToArray(), (await discovery.ReadPendingAsync(contract, 2)).ToArray());
        Assert.Equal(all.ToArray(), (await new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString)
            .ReadPendingAsync(contract, 128)).ToArray());
        var now = DateTimeOffset.UtcNow;
        await store.RecordAsync(new(Guid.NewGuid(), all[0], now, now, HistoricalVerificationOutcome.Verified));
        await store.RecordAsync(new(Guid.NewGuid(), all[1], now, now, HistoricalVerificationOutcome.IntegrityDiscrepancy));
        await store.RecordAsync(new(Guid.NewGuid(), all[2], now, now, HistoricalVerificationOutcome.OperationalFailure));
        var remaining = await discovery.ReadPendingAsync(contract, 128);
        Assert.DoesNotContain(all[0], remaining);
        Assert.DoesNotContain(all[1], remaining);
        Assert.Contains(all[2], remaining);
        var foreign = await discovery.ReadPendingAsync(contract + "\0", 128);
        Assert.Equal(all.Select(x => x.Publication.ResultId).ToArray(), foreign.Select(x => x.Publication.ResultId).ToArray());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => discovery.ReadPendingAsync(contract, 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => discovery.ReadPendingAsync(contract, 129));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discovery.ReadPendingAsync(contract, 1, cancelled.Token));
    }

    [Fact]
    public async Task OrderedDiscoveryPreservesRetryBoundariesAndExactContract()
    {
        for (var i = 0; i < 5; i++)
        {
            var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
            await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        }

        // Separate synthetic attempt contract; no effect on the background verifier.
        var contract = "discovery-test/" + Guid.NewGuid().ToString("N");
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var all = (await reader.ReadPendingAsync(contract, 128)).ToArray();
        Assert.InRange(all.Length, 10, 127);
        var now = DateTimeOffset.UtcNow;

        async Task RecordAsync(int index, HistoricalVerificationOutcome outcome, int ageSeconds)
        {
            var completed = now.AddSeconds(-ageSeconds);
            await store.RecordAsync(new(Guid.NewGuid(), all[index], completed, completed, outcome));
        }

        await RecordAsync(0, HistoricalVerificationOutcome.Verified, 1000);
        await RecordAsync(0, HistoricalVerificationOutcome.OperationalFailure, 200);
        await RecordAsync(1, HistoricalVerificationOutcome.IntegrityDiscrepancy, 1000);
        await RecordAsync(1, HistoricalVerificationOutcome.Verified, 200);
        await RecordAsync(2, HistoricalVerificationOutcome.MissingHistoricalAuthority, 900);
        await RecordAsync(3, HistoricalVerificationOutcome.UnsupportedCodec, 3600);
        await RecordAsync(4, HistoricalVerificationOutcome.OperationalFailure, 60);
        await RecordAsync(5, HistoricalVerificationOutcome.Cancelled, 30);
        await RecordAsync(6, HistoricalVerificationOutcome.OperationalFailure, 120);
        await RecordAsync(6, HistoricalVerificationOutcome.OperationalFailure, 59);
        await RecordAsync(7, HistoricalVerificationOutcome.OperationalFailure, 60);
        await RecordAsync(8, HistoricalVerificationOutcome.MissingHistoricalAuthority, 899);

        var never = all.Skip(9).ToArray();
        // Just before the retry cutoffs, only never-attempted results qualify.
        Assert.Equal(never, (await reader.ReadEligibleAsync(contract, 128, now.AddTicks(-1))).ToArray());
        var expected = never.Concat(new[] { all[3], all[2], all[4], all[7], all[5] }).ToArray();
        foreach (var limit in new[] { 1, never.Length, never.Length + 1, 32, 128 })
            Assert.Equal(expected.Take(limit).ToArray(), (await reader.ReadEligibleAsync(contract, limit, now)).ToArray());

        var later = never.Concat(new[] { all[3], all[2], all[8], all[4], all[7], all[6], all[5] }).ToArray();
        Assert.Equal(later, (await reader.ReadEligibleAsync(contract, 128, now.AddSeconds(1))).ToArray());
        Assert.Equal(all.Skip(2).ToArray(), (await reader.ReadPendingAsync(contract, 128)).ToArray());

        // Binary SQL comparison alone may pad trailing zero bytes; exact length must participate.
        var foreign = await reader.ReadEligibleAsync(contract + "\0", 128, now);
        Assert.Equal(all.Select(x => x.Publication.ResultId).ToArray(),
            foreign.Select(x => x.Publication.ResultId).ToArray());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            reader.ReadEligibleAsync(contract, 1, now, cancelled.Token));
        Assert.Equal(expected, (await reader.ReadEligibleAsync(contract, 128, now)).ToArray());
    }
}
