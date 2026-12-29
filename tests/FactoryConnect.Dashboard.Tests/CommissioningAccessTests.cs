using System.Net;
using FactoryConnect.Dashboard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace FactoryConnect.Dashboard.Tests;

public sealed class CommissioningAccessTests
{
    [Theory]
    [InlineData(false, "127.0.0.1", false, false)]
    [InlineData(true, "192.168.1.2", false, false)]
    [InlineData(true, "127.0.0.1", true, false)]
    [InlineData(true, "127.0.0.1", false, true)]
    public void GatewayCannotExposeLocalDiagnosticsToRemoteClients(bool enabled, string ip, bool forwarded, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        if (forwarded) context.Request.Headers["Forwarded"] = "for=192.168.1.2";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Commissioning:Enabled"] = enabled.ToString() }).Build();
        Assert.Equal(expected, CommissioningDashboardAccess.Allows(context, configuration));
    }
    [Theory]
    [InlineData(false, "127.0.0.1", false, true)]
    [InlineData(false, "127.0.0.1", true, false)]
    [InlineData(true, "127.0.0.1", true, true)]
    [InlineData(true, "::1", true, true)]
    [InlineData(true, "192.0.2.10", false, false)]
    [InlineData(true, "192.0.2.10", true, false)]
    public void OperationalGatewayRequiresLoopbackTransport(bool lan, string ip, bool forwarded, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        if (forwarded) context.Request.Headers["X-Forwarded-For"] = "192.0.2.10";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Commissioning:Enabled"] = "true",
                ["SupervisorOperationalAccess:EnableLanAccess"] = lan.ToString()
            }).Build();
        Assert.Equal(expected, SupervisorOperationalDashboardAccess.Allows(context, configuration));
        Assert.Equal(IPAddress.IsLoopback(IPAddress.Parse(ip)) && !forwarded,
            CommissioningDashboardAccess.Allows(context, configuration));
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("true", null, true)]
    [InlineData("true", "false", false)]
    [InlineData("false", "true", true)]
    [InlineData(null, "true", true)]
    public void StandardGatewayPreservesExplicitFeatureOverrides(string? shared, string? feature, bool expected)
    {
        var values = new Dictionary<string, string?>();
        if (shared is not null) values["SupervisorLocal:EnableGateway"] = shared;
        if (feature is not null) values["SupervisorLocalEntry:EnableGateway"] = feature;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        Assert.Equal(expected, SupervisorLocalGatewayConfiguration.IsEnabled(configuration, "SupervisorLocalEntry"));
    }
}
