namespace FactoryConnect.Dashboard;

/// <summary>Resolves a standard gateway flag while preserving explicit legacy feature overrides.</summary>
public static class SupervisorLocalGatewayConfiguration
{
    public static bool IsEnabled(IConfiguration configuration, string featureSection) =>
        configuration[featureSection] is not null ||
        configuration.GetSection(featureSection).GetChildren().Any(static setting =>
            string.Equals(setting.Key, "EnableGateway", StringComparison.OrdinalIgnoreCase))
            ? configuration.GetValue<bool>($"{featureSection}:EnableGateway")
            : configuration.GetValue<bool>("SupervisorLocal:EnableGateway");
}
