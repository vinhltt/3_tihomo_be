using FluentAssertions;
using Identity.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

namespace Identity.Application.Tests.Integration;

/// <summary>
///     Characterization: OpenIddict application/token stores on a real PostgreSQL Identity database (EN)<br/>
///     Characterization: store application/token của OpenIddict trên DB Identity PostgreSQL thật (VI)
/// </summary>
/// <remarks>
///     Requires TIHOMO_TEST_IDENTITY_DB (Identity schema built by dotnet ef database update of Identity.Migrations; no
///     legacy data is rebuilt). Rows are created, read back and revoked through the current managers; nothing here is a
///     forwarding/mock test.
/// </remarks>
[Trait("Category", "Characterization")]
public class OpenIddictStoreParityTests
{
    private static ServiceProvider Services()
    {
        var cs = Environment.GetEnvironmentVariable("TIHOMO_TEST_IDENTITY_DB") is { Length: > 0 } v
            ? v
            : throw new InvalidOperationException("TIHOMO_TEST_IDENTITY_DB is not set; this characterization must not be skipped.");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDbContext<IdentityDbContext>(o => o.UseNpgsql(cs).UseSnakeCaseNamingConvention());
        services.AddOpenIddict().AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDbContext>());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Stores_Should_Roundtrip_Applications_And_Tokens_Including_Long_Uri_Types_And_Revocation()
    {
        await using var sp = Services();
        await using var scope = sp.CreateAsyncScope();
        var apps = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
        var tokens = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();

        var clientId = $"thm2-client-{Guid.CreateVersion7():N}";
        var app = await apps.CreateAsync(new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = "Characterization client",
            RedirectUris = { new Uri("https://localhost/callback") },
            Permissions =
            {
                OpenIddictConstants.Permissions.Endpoints.Authorization, OpenIddictConstants.Permissions.Endpoints.Token,
                OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode, OpenIddictConstants.Permissions.Scopes.Email
            }
        });

        var reloaded = await apps.FindByClientIdAsync(clientId);
        reloaded.Should().NotBeNull();
        (await apps.GetPermissionsAsync(reloaded!)).Should().BeEquivalentTo([
            OpenIddictConstants.Permissions.Endpoints.Authorization, OpenIddictConstants.Permissions.Endpoints.Token,
            OpenIddictConstants.Permissions.GrantTypes.AuthorizationCode, OpenIddictConstants.Permissions.Scopes.Email
        ]);
        (await apps.GetRedirectUrisAsync(reloaded!)).Should().ContainSingle().Which.Should().Be("https://localhost/callback");

        // A URI-style token type longer than the old 50-char column: the schema must keep the widened column.
        const string longType = "urn:ietf:params:oauth:token-type:refresh_token+characterization";
        longType.Length.Should().BeGreaterThan(50);
        var token = await tokens.CreateAsync(new OpenIddictTokenDescriptor
        {
            ApplicationId = await apps.GetIdAsync(app), Subject = "thm2-subject", Type = longType,
            Status = OpenIddictConstants.Statuses.Valid, CreationDate = DateTimeOffset.UtcNow,
            ExpirationDate = DateTimeOffset.UtcNow.AddHours(1)
        });
        var tokenId = await tokens.GetIdAsync(token);
        (await tokens.GetTypeAsync((await tokens.FindByIdAsync(tokenId!))!)).Should().Be(longType);

        (await tokens.TryRevokeAsync(token)).Should().BeTrue();
        var revoked = await tokens.FindByIdAsync(tokenId!);
        (await tokens.HasStatusAsync(revoked!, OpenIddictConstants.Statuses.Revoked)).Should().BeTrue();
    }
}
