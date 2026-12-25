using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Identity.Api.Tests.Helpers;
using Identity.Application.Common.Interfaces;
using Identity.Contracts;
using Identity.Domain.Entities;
using Identity.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Identity.Api.Tests.Integration;

/// <summary>
///     Integration tests for the locked password login and the API key exchange (THM-36) (EN)<br/>
///     Tests tích hợp cho login password bị khóa và trao đổi API key (THM-36) (VI)
/// </summary>
public class AuthLoginLockedAndApiKeyExchangeTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly ITestOutputHelper _output;
    private readonly ApiKeyTestHelper _helper;

    public AuthLoginLockedAndApiKeyExchangeTests(WebApplicationFactory<Program> factory, ITestOutputHelper output)
    {
        _output = output;
        var testDatabaseName = $"TestDb_{Guid.CreateVersion7():N}";

        // Identity.Api Program.cs reads these eagerly while building the host (before ConfigureAppConfiguration overrides apply),
        // so they must be process-level environment variables.
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Testing");
        Environment.SetEnvironmentVariable("JwtSettings__SecretKey", "test_secret_key_for_testing_minimum_32_characters_long");

        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<IdentityDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<IdentityDbContext>>();

                services.AddDbContext<IdentityDbContext>(options =>
                {
                    options.UseInMemoryDatabase(testDatabaseName);
                });
            });
        });

        _client = _factory.CreateClient();
        _helper = new ApiKeyTestHelper(_client, _factory.Services, NullLogger<ApiKeyTestHelper>.Instance);
    }

    [Fact]
    public async Task Login_WithAnyCredentials_Returns403WithoutTokens()
    {
        var response = await _client.PostAsync("/api/auth/login",
            ApiKeyTestHelper.CreateJsonContent(new { username = "anyone@example.com", password = "anything" }));

        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        body.Should().NotContain("accessToken", because: "a locked login must not issue tokens");
        body.Should().NotContain("refreshToken", because: "a locked login must not issue tokens");
    }

    [Theory]
    [InlineData("", "application/json")]
    [InlineData("{ not json", "application/json")]
    [InlineData("username=anyone", "text/plain")]
    [InlineData(null, null)]
    public async Task Login_WithUnusableBody_Returns403WithoutTokens(string? requestBody, string? mediaType)
    {
        using var content = requestBody is null ? null : new StringContent(requestBody, Encoding.UTF8, mediaType!);

        var response = await _client.PostAsync("/api/auth/login", content);

        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        body.Should().NotContain("accessToken", because: "a locked login must not issue tokens");
        body.Should().NotContain("refreshToken", because: "a locked login must not issue tokens");
    }

    [Fact]
    public async Task Exchange_WithValidKey_ReturnsJwtForKeyOwner()
    {
        var (user, created) = await CreateUserWithKeyAsync();

        var response = await ExchangeAsync(created.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await ApiKeyTestHelper.DeserializeResponseAsync<ApiKeyExchangeResponse>(response);
        result.Should().NotBeNull();
        result!.UserId.Should().Be(user.Id);
        result.AccessToken.Should().NotBeNullOrWhiteSpace();

        // Validate through the same IJwtService the other services trust, so the claim is read as downstream sees it.
        using var scope = _factory.Services.CreateScope();
        var principal = scope.ServiceProvider.GetRequiredService<IJwtService>().ValidateToken(result.AccessToken);
        principal.Should().NotBeNull();
        principal!.FindFirst(ClaimTypes.NameIdentifier)?.Value.Should().Be(user.Id.ToString());
    }

    [Fact]
    public async Task Exchange_WithUnknownKey_Returns401()
    {
        var (_, created) = await CreateUserWithKeyAsync();
        // Same prefix as a real key, but a value that was never issued.
        var unknownKey = created.ApiKey[..8] + new string('x', 40);
        _output.WriteLine($"Using unknown key with prefix {unknownKey[..8]}");

        var response = await ExchangeAsync(unknownKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Exchange_WithRevokedKey_Returns401()
    {
        var (user, created) = await CreateUserWithKeyAsync();
        var jwt = await _helper.GenerateJwtTokenAsync(user);
        var revoke = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/api-keys/{created.Id}/revoke");
        revoke.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        (await _client.SendAsync(revoke)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await ExchangeAsync(created.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Exchange_WithExpiredKey_Returns401()
    {
        var (_, created) = await CreateUserWithKeyAsync();
        using (var scope = _factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var entity = await context.ApiKeys.SingleAsync(k => k.Id == created.Id);
            entity.ExpiresAt = DateTime.UtcNow.AddDays(-1);
            await context.SaveChangesAsync();
        }

        var response = await ExchangeAsync(created.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Exchange_WithInactiveOwner_Returns401()
    {
        var (user, created) = await CreateUserWithKeyAsync();
        using (var scope = _factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var entity = await context.Users.SingleAsync(u => u.Id == user.Id);
            entity.IsActive = false;
            await context.SaveChangesAsync();
        }

        var response = await ExchangeAsync(created.ApiKey);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Exchange_WithBareNonJsonBody_Returns400WithoutEchoingKey()
    {
        var (_, created) = await CreateUserWithKeyAsync();
        // A raw key without JSON quotes is not a valid JSON string, so model binding rejects it.
        using var content = new StringContent(created.ApiKey, Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/api/v1/api-keys/exchange", content);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.Should().NotBeNullOrWhiteSpace("the 400 keeps a structured error body");
        body.Should().NotContain(created.ApiKey, "the raw API key must never be echoed back");
    }

    [Fact]
    public async Task Verify_WithBareNonJsonBody_Returns400WithoutEchoingKey()
    {
        var (_, created) = await CreateUserWithKeyAsync();
        using var content = new StringContent(created.ApiKey, Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/api/v1/api-keys/verify", content);

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.Should().NotContain(created.ApiKey, "the raw API key must never be echoed back");
    }

    private async Task<(User User, CreateApiKeyResponse Created)> CreateUserWithKeyAsync()
    {
        var user = await _helper.CreateTestUserAsync();
        var jwt = await _helper.GenerateJwtTokenAsync(user);
        var created = await _helper.CreateTestApiKeyAsync(jwt);
        created.Should().NotBeNull("the key must be created before it can be exchanged");
        _output.WriteLine($"Created key {created!.Id} with prefix {created.ApiKey[..8]}");
        _client.DefaultRequestHeaders.Authorization = null;
        return (user, created);
    }

    private Task<HttpResponseMessage> ExchangeAsync(string apiKey) =>
        _client.PostAsync("/api/v1/api-keys/exchange", ApiKeyTestHelper.CreateJsonContent(apiKey));
}
