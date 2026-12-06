using System.Net;

namespace FactoryConnect.Dashboard;

public static class CommissioningDashboardAccess
{
    public static bool Allows(HttpContext context, IConfiguration configuration) =>
        configuration.GetValue<bool>("Commissioning:Enabled") &&
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        !context.Request.Headers.ContainsKey("Forwarded") &&
        !context.Request.Headers.Keys.Any(static key => key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase));
}

public static class SupervisorOperationalDashboardAccess
{
    public static bool Allows(HttpContext context, IConfiguration configuration) =>
        context.Connection.RemoteIpAddress is { } remote &&
        System.Net.IPAddress.IsLoopback(remote) &&
        (configuration.GetValue<bool>("SupervisorOperationalAccess:EnableLanAccess") ||
         (!context.Request.Headers.ContainsKey("Forwarded") &&
          !context.Request.Headers.Keys.Any(static key =>
              key.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))));
}
