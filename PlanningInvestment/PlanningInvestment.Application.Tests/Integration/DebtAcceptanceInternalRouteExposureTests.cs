using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Tests.Shared.Helpers;

namespace PlanningInvestment.Application.Tests.Integration;

/// <summary>
///     What the running gateway routes: PlanningInvestment with a token, and never the internal endpoints of CoreFinance.
///     (EN)<br />
///     Điều gateway đang chạy định tuyến: PlanningInvestment khi có token, và không bao giờ tới endpoint nội bộ của
///     CoreFinance. (VI)
/// </summary>
[Trait("Category", "Characterization")]
public class DebtAcceptanceInternalRouteExposureTests
{
    private static readonly string[] Prefixes = ["/api/planning-investment/", "/api/core-finance/"];

    // Ways to write "one level up, then internal" that a proxy may or may not resolve.
    private static readonly string[] Climbs =
    [
        "internal/", "../internal/", "..%2Finternal/", "..%2finternal%2f", "%2e%2e/internal/", "%2E%2E/internal/", "%2e%2e%2finternal/",
        "%252e%252e/internal/", "%252e%252e%252finternal/", "%252e%252e%252Finternal%252f", "..%252finternal/", "..%5cinternal/", "..%5Cinternal%5c", "%2e%2e%5cinternal/",
        "..%255cinternal/", "..;/internal/", ".%2e/internal/", "%2e./internal/", "./../internal/", "x/../../internal/", "x/..%2f..%2finternal/",
        "x/%2e%2e/%2e%2e/internal/", "/../internal/", "%2f..%2finternal/", "..%c0%afinternal/", "..//internal/", "INTERNAL/", "..%2FINTERNAL/",
        "%252E%252E/internal/", ".%252e/internal/", "%252e./internal/", "%25%32%65%25%32%65/internal/", "%25252e%25252e/internal/", "%252e/%252e%252e/internal/"
    ];

    [Fact]
    public async Task Gateway_Should_Never_Reach_The_Internal_Endpoints_However_The_Path_Is_Written()
    {
        var token = await ExternalBackend.LoginThroughGatewayAsync(ExternalBackend.NewUser("debt-internal"));
        using var core = Client("corefinance", token);
        using var gateway = Client("gateway", token);
        var debtId = Guid.CreateVersion7();
        using var created = await core.PostAsJsonAsync($"/internal/debt/{debtId}/schedules/1", new
        {
            direction = "borrow", firstDueDate = "2026-02-15", debtName = "Secret", debtCounterparty = "Party",
            installments = new[] { new { principal = 250m, interest = 5m } }
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());

        // Without this every variant below would be 404 for the wrong reason.
        var direct = await SendAsync(core, $"/internal/debt/{debtId}/installments");
        direct.Status.Should().Be(HttpStatusCode.OK);
        var secret = JsonDocument.Parse(direct.Body).RootElement[0].GetProperty("id").GetString()!;

        var paths = Prefixes.SelectMany(prefix => Climbs.Select(climb => $"{prefix}{climb}debt/{debtId}/installments"))
            .Append($"/internal/debt/{debtId}/installments")
            .Append($"//internal/debt/{debtId}/installments")
            .Append($"/api/../internal/debt/{debtId}/installments")
            .ToList();
        var reached = new List<string>();
        foreach (var path in paths)
        {
            var reply = await SendAsync(gateway, path);
            reply.Status.Should().NotBe(HttpStatusCode.TooManyRequests, "a limited request proves nothing");
            // A success, the data, or the error contract of CoreFinance would mean that the request arrived.
            if ((int)reply.Status is >= 200 and < 300 || reply.Body.Contains(secret, StringComparison.OrdinalIgnoreCase) || HasErrorCode(reply.Body))
                reached.Add($"{path} => {(int)reply.Status} {reply.Body}");
        }

        reached.Should().BeEmpty();
        foreach (var prefix in Prefixes)
            (await SendAsync(gateway, $"{prefix}%252e%252e/internal/debt/{debtId}/schedules/2", HttpMethod.Post)).Status
                .Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(core, $"/internal/debt/{debtId}/installments")).Body.Should().Be(direct.Body);
    }

    [Fact]
    public async Task Gateway_Should_Route_PlanningInvestment_Only_With_A_Token()
    {
        var token = await ExternalBackend.LoginThroughGatewayAsync(ExternalBackend.NewUser("debt-gateway"));
        using var gateway = Client("gateway", token);
        using var anonymous = ExternalBackend.Client("gateway");

        var totals = await SendAsync(gateway, "/api/planning-investment/debt/totals");

        totals.Status.Should().Be(HttpStatusCode.OK, totals.Body);
        (await SendAsync(gateway, "/api/planning-investment/debt/totals?note=../a%2F..%252e")).Status.Should().Be(HttpStatusCode.OK, "only the path is checked");
        JsonDocument.Parse(totals.Body).RootElement.GetProperty("borrowed").GetDecimal().Should().Be(0);
        (await SendAsync(anonymous, "/api/planning-investment/debt/totals")).Status.Should().Be(HttpStatusCode.Unauthorized);
        using var patch = await gateway.PatchAsync("/api/planning-investment/debt/totals", JsonContent.Create(new { }));
        patch.StatusCode.Should().Be(HttpStatusCode.NotFound, "the route has no PATCH");
    }

    private static HttpClient Client(string service, string token)
    {
        var client = ExternalBackend.Client(service);
        client.DefaultRequestHeaders.Authorization = ExternalBackend.Bearer(token);
        return client;
    }

    // Uri would resolve the dot segments before anything is sent.
    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, string path, HttpMethod? method = null)
    {
        var uri = new Uri(client.BaseAddress!.GetLeftPart(UriPartial.Authority) + path,
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri);
        if (method == HttpMethod.Post) request.Content = JsonContent.Create(new { direction = "borrow", installments = Array.Empty<object>() });
        using var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static bool HasErrorCode(string body)
    {
        try
        {
            return JsonDocument.Parse(body).RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("code", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
