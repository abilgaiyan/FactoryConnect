using System.Net;
using System.Text;

namespace FactoryConnect.Dashboard.Tests;

// Explicit upstream fixture for configuration projection tests only.
internal sealed class UnrestrictedScopeTestClientFactory : IHttpClientFactory, IDisposable
{
    private readonly HttpClient client = new(new ScopeHandler());

    public HttpClient CreateClient(string name)
    {
        Assert.Equal(ReportingGateway.ClientName, name);
        return client;
    }

    public void Dispose() => client.Dispose();

    private sealed class ScopeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.EndsWith("/api/auth/v1/visible-machines", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"enforced\":false,\"machineIds\":[]}", Encoding.UTF8, "application/json")
            });
        }
    }
}
