using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerPersistenceOptions
{
    public const string SectionName = "PersistenceProviders:SqlServer";

    public string? ConnectionString { get; set; }

    // Optional engineering override; normal SQL reporting needs no reporting setting.
    public string? ReportingMode { get; set; }

    // Legacy configuration inputs retained for existing installations and qualification.
    public bool ReportingShadowVerification { get; set; }

    public bool ReportingPublishedCandidate { get; set; }

    public bool ReportingStatusAwareDowntime { get; set; }

    public SqlServerStartupOptions Startup { get; set; } = new();

    internal SqlServerReportingConfiguration GetReportingConfiguration(IConfiguration configuration)
    {
        var publishedSetting = configuration.GetSection(nameof(ReportingPublishedCandidate));
        var downtimeSetting = configuration.GetSection(nameof(ReportingStatusAwareDowntime));
        var shadowSetting = configuration.GetSection(nameof(ReportingShadowVerification));
        var hasPublished = publishedSetting.Exists();
        var hasDowntime = downtimeSetting.Exists();
        var hasShadow = shadowSetting.Exists();

        if (configuration.GetSection(nameof(ReportingMode)).Exists())
        {
            if (hasPublished || hasDowntime || hasShadow)
                throw new InvalidOperationException(
                    $"{SectionName}:ReportingMode cannot be combined with legacy reporting switches.");

            return ReportingMode?.Trim().ToUpperInvariant() switch
            {
                "OPTIMIZED" => new(false, true, true),
                "STRICT" => new(false, false, false),
                "SHADOW" => new(true, false, false),
                _ => throw new InvalidOperationException(
                    $"{SectionName}:ReportingMode must be Optimized, Strict or Shadow.")
            };
        }

        if ((hasPublished && publishedSetting.Value is null) ||
            (hasDowntime && downtimeSetting.Value is null) ||
            (hasShadow && shadowSetting.Value is null))
            throw new InvalidOperationException(
                $"{SectionName}:Legacy reporting switches must be Boolean values.");

        // Preserve the previously qualified behavior of every valid legacy combination,
        // including partial overrides and shadow-only diagnostics.
        var shadow = ReportingShadowVerification;
        var published = hasPublished ? ReportingPublishedCandidate : !shadow;
        var downtime = hasDowntime ? ReportingStatusAwareDowntime : !shadow;
        if (shadow && (published || downtime))
            throw new InvalidOperationException(
                "Reporting shadow verification cannot be combined with published candidate or status-aware downtime modes.");

        return new(shadow, published, downtime);
    }

    internal string GetRequiredConnectionString()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new InvalidOperationException(
                $"{SectionName}:ConnectionString is required.");
        }

        return ConnectionString;
    }

    internal SqlPersistenceStartupOptions GetStartupOptions()
    {
        Startup ??= new SqlServerStartupOptions();
        return new SqlPersistenceStartupOptions(Startup.LockTimeout);
    }
}

internal readonly record struct SqlServerReportingConfiguration(
    bool ShadowVerification, bool PublishedCandidate, bool StatusAwareDowntime);

public sealed class SqlServerStartupOptions
{
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
