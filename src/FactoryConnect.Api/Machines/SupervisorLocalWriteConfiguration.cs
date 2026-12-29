namespace FactoryConnect.Api.Machines;

/// <summary>Resolves the explicitly enabled standard supervisor writer without borrowing partial legacy credentials.</summary>
public static class SupervisorLocalWriteConfiguration
{
    private const string SharedSection = "SupervisorLocal";

    public static bool IsEnabled(IConfiguration configuration, string featureSection) =>
        configuration.GetValue<bool>($"{ResolveSection(configuration, featureSection)}:EnableWrites");

    public static string? ConnectionString(IConfiguration configuration, string featureSection) =>
        configuration[$"{ResolveSection(configuration, featureSection)}:WriteConnectionString"];

    // A legacy feature owns both settings if either is present. In particular, a missing
    // or blank legacy connection must never inherit the shared writer's authority.
    private static string ResolveSection(IConfiguration configuration, string featureSection) =>
        configuration[featureSection] is not null ||
        configuration.GetSection(featureSection).GetChildren().Any(static setting =>
            string.Equals(setting.Key, "EnableWrites", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(setting.Key, "WriteConnectionString", StringComparison.OrdinalIgnoreCase))
            ? featureSection : SharedSection;
}
