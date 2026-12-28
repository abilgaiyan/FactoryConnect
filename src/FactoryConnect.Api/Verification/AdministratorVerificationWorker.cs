using FactoryConnect.Persistence;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Api.Verification;

internal static class AdministratorVerificationRegistration
{
    internal static IServiceCollection AddAdministratorVerificationWorker(this IServiceCollection services,
        IConfiguration configuration) =>
        services.AddHostedService<AdministratorVerificationWorker>(provider =>
        {
            Func<CancellationToken, Task>? poll = null;
            if (provider.GetRequiredService<PersistenceOptions>().Provider ==
                PersistenceProviderKey.Normalize(SqlServerPersistenceServiceCollectionExtensions.ProviderKey))
            {
                var source = configuration[SqlServerPersistenceOptions.SectionName + ":ConnectionString"];
                if (string.IsNullOrWhiteSpace(source))
                    throw new InvalidOperationException("Administrator verification requires SQL Server configuration.");
                poll = new SqlServerAdministratorVerificationDispatcher(source).PollAsync;
            }
            return new AdministratorVerificationWorker(provider.GetRequiredService<IHostApplicationLifetime>(),
                provider.GetRequiredService<TimeProvider>(), poll,
                provider.GetRequiredService<ILogger<AdministratorVerificationWorker>>());
        });
}

internal sealed class AdministratorVerificationWorker(IHostApplicationLifetime lifetime, TimeProvider clock,
    Func<CancellationToken, Task>? poll, ILogger<AdministratorVerificationWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> PollFailed =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(1, nameof(PollFailed)),
            "Administrator verification poll failed ({FailureType}). Discovery will continue.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (poll is null) return;
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        var token = shutdown.Token;
        try
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (lifetime.ApplicationStarted.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), ready))
                await ready.Task.WaitAsync(token);
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await poll(token);
                }
                catch (Exception error)
                {
                    if (token.IsCancellationRequested) return;
                    PollFailed(logger, error.GetType().Name, null);
                }
                await Task.Delay(TimeSpan.FromSeconds(5), clock, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Session disposal releases ownership. Shutdown is not an administrator cancellation.
        }
    }
}
