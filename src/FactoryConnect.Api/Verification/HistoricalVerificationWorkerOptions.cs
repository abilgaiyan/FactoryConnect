using FactoryConnect.Persistence;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Api.Verification;

internal sealed record HistoricalVerificationWorkerOptions(int PollIntervalSeconds = 30,
    int DiscoveryLimit = 128, int BatchSize = 32)
{
    internal const string SectionName = "HistoricalVerification";

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(PollIntervalSeconds, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(PollIntervalSeconds, 3600);
        ArgumentOutOfRangeException.ThrowIfLessThan(DiscoveryLimit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(DiscoveryLimit, 128);
        ArgumentOutOfRangeException.ThrowIfLessThan(BatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(BatchSize, 128);
    }
}

internal static class HistoricalVerificationWorkerRegistration
{
    internal static IServiceCollection AddHistoricalVerificationWorker(this IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection(HistoricalVerificationWorkerOptions.SectionName);
        // No SQL configuration is read and no hosted service is registered by default.
        if (!section.GetValue<bool>("Enabled")) return services;
        var options = new HistoricalVerificationWorkerOptions(
            section.GetValue<int>("PollIntervalSeconds", 30),
            section.GetValue<int>("DiscoveryLimit", 128),
            section.GetValue<int>("BatchSize", 32));
        options.Validate();
        return services.AddHostedService<HistoricalVerificationBackgroundService>(provider =>
        {
            if (provider.GetRequiredService<PersistenceOptions>().Provider !=
                PersistenceProviderKey.Normalize(SqlServerPersistenceServiceCollectionExtensions.ProviderKey))
                throw new InvalidOperationException("Historical verification requires the selected SQL Server provider.");
            var connectionString = configuration[SqlServerPersistenceOptions.SectionName + ":ConnectionString"];
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("Historical verification requires SQL Server connection configuration.");
            var reader = new SqlServerHistoricalVerificationWorkReader(connectionString);
            var executor = new SqlServerHistoricalVerificationExecutor(connectionString);
            return new HistoricalVerificationBackgroundService(options,
                provider.GetRequiredService<IHostApplicationLifetime>(),
                provider.GetRequiredService<TimeProvider>(),
                (limit, now, token) => reader.ReadEligibleAsync(
                    SqlServerHistoricalVerificationExecutor.VerificationContract, limit, now, token),
                executor.ExecutePendingBatchAsync,
                provider.GetRequiredService<ILogger<HistoricalVerificationBackgroundService>>());
        });
    }
}
