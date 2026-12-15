using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace FactoryConnect.Dashboard;

public sealed class ReportingGateway(
    IHttpClientFactory httpClientFactory,
    IOptions<DashboardOptions> options)
{
    public const string ClientName = "FactoryConnect.ReportingGateway";

    private readonly DashboardOptions dashboardOptions = options.Value;

    public Task ForwardAsync(HttpContext context, string relativePath) =>
        ForwardAsync(context, relativePath, HttpMethod.Post);

    public async Task ForwardAsync(
        HttpContext context,
        string relativePath,
        HttpMethod method)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentNullException.ThrowIfNull(method);

        using var timeoutCancellation = new CancellationTokenSource(dashboardOptions.RequestTimeout);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            timeoutCancellation.Token);

        try
        {
            using var request = CreateUpstreamRequest(context, relativePath, method);
            using var response = await httpClientFactory
                .CreateClient(ClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedCancellation.Token)
                .ConfigureAwait(false);

            context.Response.StatusCode = (int)response.StatusCode;
            if (relativePath is "api/auth/v1/login" or "api/auth/v1/logout" or "api/auth/v1/me" or "api/auth/v1/users" || relativePath.StartsWith("api/auth/v1/users/", StringComparison.Ordinal))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (response.Headers.TryGetValues(HeaderNames.SetCookie, out var cookies))
                    context.Response.Headers.Append(HeaderNames.SetCookie, cookies.ToArray());
            }
            if (response.Content is not { } responseContent)
            {
                return;
            }

            if (responseContent.Headers.ContentType is not null)
            {
                context.Response.ContentType = responseContent.Headers.ContentType.ToString();
            }

            await responseContent
                .CopyToAsync(context.Response.Body, linkedCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (timeoutCancellation.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
            }
        }
        catch (HttpRequestException)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
            }
        }
        catch (IOException)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
            }
        }
    }

    internal sealed record OrganizationMachine(Guid MachineId, Guid CompanyId, Guid SiteId,
        Guid DepartmentId, Guid ProductionLineId, string DisplayName, string LineName,
        string? CompanyName = null, string? SiteName = null, string? DepartmentName = null);
    internal sealed record DiscoveredReportingSource(Guid MachineId, string ProcessorId, string SiteId,
        string ProductionLineId, string DisplayName, string GroupName);
    internal sealed record VisibleMachineScope(bool? Enforced, Guid[]? MachineIds,
        OrganizationMachine[]? Organization = null, DiscoveredReportingSource[]? ReportingSources = null);
    internal async Task<VisibleMachineScope?> ReadVisibleMachineScopeAsync(HttpContext context)
    {
        using var timeout = new CancellationTokenSource(dashboardOptions.RequestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, timeout.Token);
        try
        {
            using var request = CreateUpstreamRequest(context, "api/auth/v1/visible-machines", HttpMethod.Get);
            using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, linked.Token);
            if (!response.IsSuccessStatusCode) return null;
            var scope = await response.Content.ReadFromJsonAsync<VisibleMachineScope>(cancellationToken: linked.Token);
            return scope is { Enforced: not null, MachineIds: not null } && !scope.MachineIds.Contains(Guid.Empty) ? scope : null;
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { return null; }
        catch (HttpRequestException) { return null; }
        catch (System.Text.Json.JsonException) { return null; }
        catch (IOException) { return null; }
    }

    private HttpRequestMessage CreateUpstreamRequest(
        HttpContext context,
        string relativePath,
        HttpMethod method)
    {
        var request = new HttpRequestMessage(method, ComposeUpstreamUri(relativePath));

        if (method == HttpMethod.Post || method == HttpMethod.Put)
        {
            request.Content = new StreamContent(context.Request.BodyReader.AsStream(leaveOpen: true));
            if (!string.IsNullOrWhiteSpace(context.Request.ContentType))
            {
                request.Content.Headers.TryAddWithoutValidation(
                    HeaderNames.ContentType,
                    context.Request.ContentType);
            }
        }

        if (context.Request.Headers.TryGetValue(HeaderNames.Accept, out var accept))
        {
            request.Headers.TryAddWithoutValidation(HeaderNames.Accept, accept.ToArray());
        }

        if (context.Request.Cookies.TryGetValue("fc1.session", out var session))
            request.Headers.TryAddWithoutValidation(HeaderNames.Cookie, "fc1.session=" + session);
        if (context.Request.Headers.TryGetValue("X-FC-Request", out var action))
            request.Headers.TryAddWithoutValidation("X-FC-Request", action.ToArray());

        return request;
    }

    private Uri ComposeUpstreamUri(string relativePath)
    {
        var baseAddress = new Uri(dashboardOptions.ReportingApiBaseAddress, UriKind.Absolute);
        var normalizedBase = baseAddress.AbsoluteUri.EndsWith('/')
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + '/', UriKind.Absolute);

        return new Uri(normalizedBase, relativePath.TrimStart('/'));
    }
}
