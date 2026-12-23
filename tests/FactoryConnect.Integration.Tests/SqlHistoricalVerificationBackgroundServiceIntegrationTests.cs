using FactoryConnect.Abstractions;
using FactoryConnect.Api.Verification;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Logging.Abstractions;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlHistoricalVerificationBackgroundServiceIntegrationTests(SqlContainmentAuthorityDatabaseFixture fixture)
    : IClassFixture<SqlContainmentAuthorityDatabaseFixture>
{
    [Fact]
    public async Task WorkerPersistsExactVerificationAndRestartDoesNotRepeatResolvedWork()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var (envelopes, _) = await new SqlContainmentHistoricalResultIntegrationTests(fixture).CreateArchiveTestEvidenceAsync();
        await new SqlContainmentPublicationTransaction(fixture.ConnectionString).PublishAsync(envelopes, null, token);
        var archive = ContainmentArchiveBatch.Preflight(envelopes);
        var contract = SqlServerHistoricalVerificationExecutor.VerificationContract;
        var reader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
        var executor = new SqlServerHistoricalVerificationExecutor(fixture.ConnectionString);
        var store = new SqlServerHistoricalVerificationAttemptStore(fixture.ConnectionString);
        var work = (await reader.ReadEligibleAsync(contract, 128, DateTimeOffset.UtcNow, token))
            .Where(item => item.ProcessorId == archive.Processor && item.SourceCut == archive.Cut).ToArray();
        Assert.Equal(archive.Results.Count, work.Length);
        Assert.NotEmpty(work);
        await using var connection = fixture.CreateConnection();
        await connection.OpenAsync(token);
        var before = await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null);
        foreach (var item in work)
            Assert.Equal(HistoricalVerificationStatus.Pending, await store.ReadStatusAsync(item, token));

        using (var lifetime = new VerificationTestLifetime())
        {
            var completed = new TaskCompletionSource<IReadOnlyList<HistoricalVerificationAttempt>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using var worker = new HistoricalVerificationBackgroundService(new(30, 128, 32),
                lifetime, TimeProvider.System,
                (limit, now, ct) => reader.ReadEligibleAsync(contract, limit, now, ct),
                async (batch, ct) =>
                {
                    var attempts = await executor.ExecutePendingBatchAsync(batch, ct);
                    completed.TrySetResult(attempts);
                    return attempts;
                }, NullLogger<HistoricalVerificationBackgroundService>.Instance);
            await worker.StartAsync(token);
            lifetime.SignalStarted();
            try
            {
                var attempts = await completed.Task.WaitAsync(token);
                Assert.Equal(work, attempts.Select(item => item.Identity).ToArray());
                Assert.All(attempts, item => Assert.Equal(HistoricalVerificationOutcome.Verified, item.Outcome));
            }
            finally
            {
                lifetime.StopApplication();
                await worker.StopAsync(token);
            }
        }

        foreach (var item in work)
            Assert.Equal(HistoricalVerificationStatus.Verified, await store.ReadStatusAsync(item, token));

        using (var lifetime = new VerificationTestLifetime())
        {
            var discovered = new TaskCompletionSource<IReadOnlyList<HistoricalVerificationIdentity>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var executions = 0;
            var restartedReader = new SqlServerHistoricalVerificationWorkReader(fixture.ConnectionString);
            using var worker = new HistoricalVerificationBackgroundService(new(30, 128, 32),
                lifetime, TimeProvider.System,
                async (limit, now, ct) =>
                {
                    var remaining = await restartedReader.ReadEligibleAsync(contract, limit, now, ct);
                    discovered.TrySetResult(remaining);
                    return remaining;
                }, (_, _) =>
                {
                    Interlocked.Increment(ref executions);
                    throw new InvalidOperationException("Resolved work must not be submitted again.");
                }, NullLogger<HistoricalVerificationBackgroundService>.Instance);
            await worker.StartAsync(token);
            lifetime.SignalStarted();
            try { Assert.Empty(await discovered.Task.WaitAsync(token)); }
            finally
            {
                lifetime.StopApplication();
                await worker.StopAsync(token);
            }
            Assert.Equal(0, Volatile.Read(ref executions));
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT_BIG(*) FROM dbo.OperationalMetricVerificationAttempt WHERE ResultId=@id;";
        var id = command.Parameters.Add("@id", System.Data.SqlDbType.Binary, 32);
        foreach (var item in work)
        {
            id.Value = Convert.FromHexString(item.Publication.ResultId!);
            Assert.Equal(1L, (long)(await command.ExecuteScalarAsync(token))!);
        }
        Assert.Equal(before, await SqlContainmentPublicationIntegrationTests.Snapshot(connection, null));
    }
}
