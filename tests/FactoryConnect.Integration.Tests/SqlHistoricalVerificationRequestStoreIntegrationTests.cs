using System.Data;
using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationRequestStoreIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task SubmissionIsAtomicExactAndImmutable()
    {
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture)
            .CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, default);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var request = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var at = DateTimeOffset.UnixEpoch.AddTicks(1234567);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync();
        await using var probe = connection.CreateCommand();
        probe.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = request;
        probe.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = actor;
        probe.CommandText = """
            INSERT dbo.LocalUser (UserId, Username, PasswordSalt, PasswordHash, Iterations,
                RoleName, IsActive, SessionVersion, FailedAttempts)
            VALUES (@actor, CONVERT(nvarchar(36), @actor), CRYPT_GEN_RANDOM(32), CRYPT_GEN_RANDOM(32),
                100000, N'Administrator', 1, NEWID(), 0);
            """;
        await probe.ExecuteNonQueryAsync();
        var targets = new List<HistoricalVerificationIdentity>();
        foreach (var result in archive.Results)
        {
            await using var lookup = connection.CreateCommand();
            lookup.CommandText = "SELECT ConflictWitnessId FROM dbo.OperationalMetricPublicationResultArchive WHERE ResultId=@result;";
            lookup.Parameters.Add("@result", SqlDbType.Binary, 32).Value = result.Id;
            var value = await lookup.ExecuteScalarAsync();
            Assert.NotNull(value);
            targets.Add(new(archive.Processor, archive.Cut,
                new(2, AvailabilityContainmentV1.PolicyId, Convert.ToHexString(result.Id),
                    value is byte[] bytes ? Convert.ToHexString(bytes) : null),
                HistoricalVerificationBatch.VerificationContract));
        }
        Assert.Equal(2, targets.Count);
        var store = new SqlServerHistoricalVerificationRequestStore(fixture.ConnectionString);
        HistoricalVerificationRequestBatch Batch(HistoricalVerificationIdentity target) =>
            new(request, actor, at, HistoricalVerificationRequestMode.PendingOnly, [target]);
        var first = Batch(targets[0]);
        var last = Batch(targets[1]);
        var missing = Batch(new(archive.Processor, archive.Cut,
            new(2, AvailabilityContainmentV1.PolicyId, new string('0', 64), null),
            HistoricalVerificationBatch.VerificationContract));
        await Assert.ThrowsAsync<ArgumentException>(() => store.SubmitAsync([first, first]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.SubmitAsync([first, last], new CancellationToken(true)));
        await Assert.ThrowsAsync<MissingContainmentHistoricalAuthorityException>(() =>
            store.SubmitAsync([first, missing]));
        probe.CommandText = """
            SELECT (SELECT COUNT(*) FROM dbo.HistoricalVerificationRequest WHERE RequestId=@id)
                 + (SELECT COUNT(*) FROM dbo.HistoricalVerificationTarget WHERE RequestId=@id);
            """;
        Assert.Equal(0, (int)(await probe.ExecuteScalarAsync())!);

        var created = await Task.WhenAll(store.SubmitAsync([first, last]), store.SubmitAsync([first, last]));
        Assert.NotEqual(created[0], created[1]);
        Assert.Equal(3, (int)(await probe.ExecuteScalarAsync())!);
        Assert.False(await store.SubmitAsync([first, last]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([last, first]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, actor, at, HistoricalVerificationRequestMode.Reverify, targets)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, actor, at.AddTicks(1), HistoricalVerificationRequestMode.PendingOnly, targets)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, Guid.NewGuid(), at, HistoricalVerificationRequestMode.PendingOnly, targets)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync([
            new(request, actor, at, HistoricalVerificationRequestMode.PendingOnly, targets)]));
        var cut = archive.Cut;
        var wrong = Batch(new(archive.Processor,
            new(cut.ProcessorId, cut.StreamId, new MetricInputPosition(cut.Position.Value == 1 ? 2UL : 1UL)),
            targets[0].Publication, HistoricalVerificationBatch.VerificationContract));
        await Assert.ThrowsAsync<ContainmentHistoricalIntegrityException>(() => store.SubmitAsync([wrong, last]));

        probe.CommandText = "UPDATE dbo.HistoricalVerificationRequest SET RequestMode=2 WHERE RequestId=@id;";
        Assert.Equal(51022, (await Assert.ThrowsAsync<SqlException>(() => probe.ExecuteNonQueryAsync())).Number);
        probe.CommandText = "DELETE dbo.HistoricalVerificationTarget WHERE RequestId=@id;";
        Assert.Equal(51023, (await Assert.ThrowsAsync<SqlException>(() => probe.ExecuteNonQueryAsync())).Number);
        Assert.False(await store.SubmitAsync([first, last]));
    }
}
