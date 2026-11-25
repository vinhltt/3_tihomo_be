using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace PlanningInvestment.Infrastructure.CoreFinance;

/// <summary>
///     Copies the Authorization header of the current request, and nothing else, to the outgoing call. (EN)<br />
///     Chép header Authorization của request hiện tại, và không gì khác, sang lời gọi đi. (VI)
/// </summary>
public sealed class BearerTokenForwardingHandler(IHttpContextAccessor httpContextAccessor) : DelegatingHandler
{
    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? authorization = httpContextAccessor.HttpContext?.Request.Headers.Authorization;
        request.Headers.Authorization =
            AuthenticationHeaderValue.TryParse(authorization, out var header) ? header : null;
        return base.SendAsync(request, cancellationToken);
    }
}
