using FluentAssertions;
using Identity.Api.Middleware;
using Identity.Application.Common.Interfaces;
using Identity.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Identity.Api.Tests.Middleware;

/// <summary>
///     Tests for where the middleware accepts an API key: headers only, never the URL (THM-36) (EN)<br/>
///     Kiểm tra nơi middleware nhận API key: chỉ qua header, không bao giờ qua URL (THM-36) (VI)
/// </summary>
public class EnhancedApiKeyAuthenticationMiddlewareTests
{
    private const string FakeApiKey = "tihomo_fake-key-for-tests";

    private readonly Mock<IEnhancedApiKeyService> _apiKeyService = new();
    private bool _nextCalled;

    [Fact]
    public async Task InvokeAsync_ShouldReturn401WithoutVerifying_WhenKeyIsOnlyInQueryString()
    {
        SetupValidKey();
        var context = CreateContext();
        context.Request.QueryString = new QueryString($"?api_key={FakeApiKey}");

        await InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        _nextCalled.Should().BeFalse();
        _apiKeyService.Verify(
            s => s.VerifyApiKeyAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("X-API-Key", FakeApiKey)]
    [InlineData("Authorization", "Bearer " + FakeApiKey)]
    public async Task InvokeAsync_ShouldVerifyKey_WhenKeyIsInHeader(string headerName, string headerValue)
    {
        SetupValidKey();
        var context = CreateContext();
        context.Request.Headers[headerName] = headerValue;

        await InvokeAsync(context);

        _apiKeyService.Verify(
            s => s.VerifyApiKeyAsync(FakeApiKey, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private void SetupValidKey() =>
        _apiKeyService
            .Setup(s => s.VerifyApiKeyAsync(FakeApiKey, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VerifyApiKeyResponse
            {
                IsValid = true,
                UserId = Guid.CreateVersion7(),
                ApiKeyId = Guid.CreateVersion7()
            });

    private DefaultHttpContext CreateContext()
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(_apiKeyService.Object).BuildServiceProvider()
        };
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/v1/api-keys";
        return context;
    }

    private Task InvokeAsync(HttpContext context) =>
        new EnhancedApiKeyAuthenticationMiddleware(
            _ =>
            {
                _nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<EnhancedApiKeyAuthenticationMiddleware>.Instance).InvokeAsync(context);
}
