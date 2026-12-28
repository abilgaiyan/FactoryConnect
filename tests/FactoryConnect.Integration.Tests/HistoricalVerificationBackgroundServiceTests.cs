using FactoryConnect.Abstractions;
using FactoryConnect.Api.Verification;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace FactoryConnect.Integration.Tests;

public sealed class HistoricalVerificationBackgroundServiceTests
{
    [Fact]
    public void AdministratorPollingIsIndependentOfDisabledAutomaticDiscovery()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().Build();
        services.AddHistoricalVerificationWorker(config);
        services.AddAdministratorVerificationWorker(config);
        services.AddAdministratorVerificationWorker(config);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public async Task AdministratorWorkerWaitsForStartupSurvivesFailureAndStopsInFlight()
    {
        using var lifetime = new VerificationTestLifetime();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var worker = new AdministratorVerificationWorker(lifetime, TimeProvider.System, async token =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("Transient failure");
            second.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, NullLogger<AdministratorVerificationWorker>.Instance);
        await worker.StartAsync(timeout.Token);
        Assert.Equal(0, Volatile.Read(ref calls));
        lifetime.SignalStarted();
        await second.Task.WaitAsync(timeout.Token);
        lifetime.StopApplication();
        await worker.ExecuteTask!.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public void DisabledDoesNotRegisterHostedServiceOrRequireSqlConfiguration()
    {
        var services = new ServiceCollection();
        services.AddHistoricalVerificationWorker(new ConfigurationBuilder().Build());
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void EnabledRegistersExactlyOneHostedService()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["HistoricalVerification:Enabled"] = "true" }).Build();
        var services = new ServiceCollection();
        services.AddHistoricalVerificationWorker(configuration);
        services.AddHistoricalVerificationWorker(configuration);
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(IHostedService));
    }

    [Theory]
    [InlineData("PollIntervalSeconds", "0")]
    [InlineData("PollIntervalSeconds", "3601")]
    [InlineData("DiscoveryLimit", "129")]
    [InlineData("BatchSize", "0")]
    [InlineData("BatchSize", "129")]
    public void InvalidEnabledOptionsAreRejected(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HistoricalVerification:Enabled"] = "true",
            ["HistoricalVerification:" + key] = value
        }).Build();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ServiceCollection().AddHistoricalVerificationWorker(configuration));
    }

    [Fact]
    public async Task ShutdownBeforeApplicationStartedNeverDiscovers()
    {
        using var lifetime = new VerificationTestLifetime();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var calls = 0;
        using var worker = new HistoricalVerificationBackgroundService(new(), lifetime, TimeProvider.System,
            (_, _, _) =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult<IReadOnlyList<HistoricalVerificationIdentity>>([]);
            }, (_, _) => throw new InvalidOperationException("No batch expected."),
            NullLogger<HistoricalVerificationBackgroundService>.Instance);
        await worker.StartAsync(timeout.Token);
        lifetime.StopApplication();
        await worker.StopAsync(timeout.Token);
        lifetime.SignalStarted();
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task GroupsExactCutsAndBoundsBatchesWithoutOverlap()
    {
        using var lifetime = new VerificationTestLifetime();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var machineA = new MachineId(Guid.NewGuid());
        var machineB = new MachineId(Guid.NewGuid());
        var first = Identity(machineA, 5, 1);
        var second = Identity(machineA, 5, 2);
        var third = Identity(machineA, 5, 3);
        var newer = Identity(machineA, 6, 4);
        var otherStream = Identity(machineA, 5, 5, "other-stream");
        var otherMachine = Identity(machineB, 5, 6);
        HistoricalVerificationIdentity[] work = [first, newer, second, otherStream, third, otherMachine];
        var batches = new List<HistoricalVerificationIdentity[]>();
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var active = 0;
        using var worker = new HistoricalVerificationBackgroundService(new(1, 6, 2), lifetime, TimeProvider.System,
            (limit, now, _) =>
            {
                Assert.True(lifetime.ApplicationStarted.IsCancellationRequested);
                Assert.Equal(6, limit);
                Assert.Equal(TimeSpan.Zero, now.Offset);
                var cycle = Interlocked.Increment(ref calls);
                return Task.FromResult<IReadOnlyList<HistoricalVerificationIdentity>>(cycle == 1 ? work : []);
            },
            async (batch, token) =>
            {
                Assert.Equal(1, Interlocked.Increment(ref active));
                try
                {
                    batches.Add(batch.ToArray());
                    if (batches.Count == 1)
                    {
                        firstEntered.TrySetResult();
                        await releaseFirst.Task.WaitAsync(token);
                    }
                    if (batches.Count == 5) complete.TrySetResult();
                    return [];
                }
                finally { Interlocked.Decrement(ref active); }
            }, NullLogger<HistoricalVerificationBackgroundService>.Instance);
        await worker.StartAsync(timeout.Token);
        lifetime.SignalStarted();
        try
        {
            await firstEntered.Task.WaitAsync(timeout.Token);
            // Cross a polling interval while the first batch is deliberately suspended.
            await Task.Delay(TimeSpan.FromMilliseconds(1200), timeout.Token);
            Assert.Equal(1, Volatile.Read(ref calls));
            releaseFirst.TrySetResult();
            await complete.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            releaseFirst.TrySetResult();
            lifetime.StopApplication();
            await worker.StopAsync(timeout.Token);
        }
        Assert.Collection(batches,
            batch => Assert.Equal(new[] { first, second }, batch),
            batch => Assert.Equal(new[] { third }, batch),
            batch => Assert.Equal(new[] { newer }, batch),
            batch => Assert.Equal(new[] { otherStream }, batch),
            batch => Assert.Equal(new[] { otherMachine }, batch));
    }

    [Fact]
    public async Task DiscoveryAndBatchFailuresDoNotStopSubsequentWork()
    {
        using var lifetime = new VerificationTestLifetime();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = Identity(new MachineId(Guid.NewGuid()), 5, 1);
        var second = Identity(new MachineId(Guid.NewGuid()), 5, 2);
        var later = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var executed = new List<HistoricalVerificationIdentity>();
        using var worker = new HistoricalVerificationBackgroundService(new(1, 2, 1), lifetime, TimeProvider.System,
            (_, _, _) =>
            {
                var cycle = Interlocked.Increment(ref calls);
                if (cycle == 1) throw new TimeoutException("Injected discovery failure.");
                return Task.FromResult<IReadOnlyList<HistoricalVerificationIdentity>>(
                    cycle == 2 ? [first, second] : cycle == 3 ? [first] : []);
            },
            (batch, _) =>
            {
                var item = Assert.Single(batch);
                executed.Add(item);
                if (Volatile.Read(ref calls) == 2 && item == first)
                    throw new TimeoutException("Injected batch failure.");
                if (Volatile.Read(ref calls) == 3) later.TrySetResult();
                return Task.FromResult<IReadOnlyList<HistoricalVerificationAttempt>>([]);
            }, NullLogger<HistoricalVerificationBackgroundService>.Instance);
        await worker.StartAsync(timeout.Token);
        lifetime.SignalStarted();
        try { await later.Task.WaitAsync(timeout.Token); }
        finally
        {
            lifetime.StopApplication();
            await worker.StopAsync(timeout.Token);
        }
        Assert.Equal(new[] { first, second, first }, executed);
    }

    [Fact]
    public async Task ShutdownCancelsActiveBatchAndDoesNotStartAnother()
    {
        using var lifetime = new VerificationTestLifetime();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var machine = new MachineId(Guid.NewGuid());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batches = 0;
        using var worker = new HistoricalVerificationBackgroundService(new(1, 2, 1), lifetime, TimeProvider.System,
            (_, _, _) => Task.FromResult<IReadOnlyList<HistoricalVerificationIdentity>>(
                [Identity(machine, 5, 1), Identity(machine, 5, 2)]),
            async (_, token) =>
            {
                Interlocked.Increment(ref batches);
                entered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    cancelled.TrySetResult();
                    throw;
                }
                return [];
            }, NullLogger<HistoricalVerificationBackgroundService>.Instance);
        await worker.StartAsync(timeout.Token);
        lifetime.SignalStarted();
        try { await entered.Task.WaitAsync(timeout.Token); }
        finally
        {
            lifetime.StopApplication();
            await worker.StopAsync(timeout.Token);
        }
        await cancelled.Task.WaitAsync(timeout.Token);
        Assert.Equal(1, Volatile.Read(ref batches));
    }

    private static HistoricalVerificationIdentity Identity(MachineId machine, ulong revision, int result,
        string stream = "stream") =>
        new(AvailabilityContainmentV1.ProjectionProcessorId(machine),
            new(new MetricAggregationProcessorId("aggregation"), new MetricInputStreamId(machine, stream),
                new MetricInputPosition(revision)),
            new(2, AvailabilityContainmentV1.PolicyId, result.ToString("X64", System.Globalization.CultureInfo.InvariantCulture), null),
            SqlServerHistoricalVerificationExecutor.VerificationContract);
}

internal sealed class VerificationTestLifetime : IHostApplicationLifetime, IDisposable
{
    private readonly CancellationTokenSource _started = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly CancellationTokenSource _stopped = new();
    public CancellationToken ApplicationStarted => _started.Token;
    public CancellationToken ApplicationStopping => _stopping.Token;
    public CancellationToken ApplicationStopped => _stopped.Token;
    internal void SignalStarted() => _started.Cancel();
    public void StopApplication() => _stopping.Cancel();
    public void Dispose()
    {
        _started.Dispose();
        _stopping.Dispose();
        _stopped.Dispose();
    }
}
