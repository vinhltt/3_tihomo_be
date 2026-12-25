using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     Characterization: password login through the gateway is locked; protected gateway routes validate bearer tokens (EN)<br/>
///     Characterization: đăng nhập mật khẩu qua gateway bị khóa; route bảo vệ của gateway kiểm tra bearer token (VI)
/// </summary>
/// <remarks>
///     Password login issues no token, so the test signs its own tokens with the environment's JWT settings.
///     Only the login lock, routing and token validation are proven, not acceptance of an Identity-issued token.
/// </remarks>
[Trait("Category", "Characterization")]
public class GatewayTokenParityTests
{
    private const string ProtectedRoute = "/api/core-finance/Account/selections";

    /// <summary>
    ///     Password login through the gateway returns 403 and no access or refresh token (EN)<br/>
    ///     Đăng nhập mật khẩu qua gateway trả 403, không kèm access token hay refresh token (VI)
    /// </summary>
    [Fact]
    public async Task Login_Through_Gateway_Should_Return_Forbidden_Without_Tokens()
    {
        using var gateway = ExternalBackend.Client("gateway");

        var response = await gateway.PostAsJsonAsync("/api/identity/Auth/login",
            new { username = ExternalBackend.NewUser("gateway"), password = "unused-password" });
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Assert on booleans so a regression never writes an issued token into the test output.
        body.Contains("accessToken", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        body.Contains("refreshToken", StringComparison.OrdinalIgnoreCase).Should().BeFalse();
    }

    [Fact]
    public async Task Protected_Gateway_Route_Should_Accept_Issued_Token()
    {
        var token = await ExternalBackend.LoginThroughGatewayAsync(ExternalBackend.NewUser("gateway"));
        using var gateway = ExternalBackend.Client("gateway");

        var response = await Send(gateway, token);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Protected_Gateway_Route_Should_Reject_Missing_Malformed_And_Expired_Tokens()
    {
        using var gateway = ExternalBackend.Client("gateway");

        (await Send(gateway, null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(gateway, "abc.def.ghi")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Send(gateway, ExpiredToken())).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ProtectedRoute);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    /// <summary>Correctly signed but expired well beyond any clock skew.</summary>
    private static string ExpiredToken() => new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
    {
        Subject = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Guid.CreateVersion7().ToString())]),
        Issuer = ExternalBackend.Require("TIHOMO_TEST_JWT_ISSUER"),
        Audience = ExternalBackend.Require("TIHOMO_TEST_JWT_AUDIENCE"),
        NotBefore = DateTime.UtcNow.AddHours(-2),
        IssuedAt = DateTime.UtcNow.AddHours(-2),
        Expires = DateTime.UtcNow.AddHours(-1),
        SigningCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ExternalBackend.Require("TIHOMO_TEST_JWT_SECRET"))),
            SecurityAlgorithms.HmacSha256)
    });
}
