using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using PlanningInvestment.Infrastructure;

namespace PlanningInvestment.Api.Extensions;

/// <summary>
///     Values of the JwtSettings section; the key only ever comes from the environment. (EN)<br />
///     Giá trị của mục JwtSettings; khóa chỉ đến từ biến môi trường. (VI)
/// </summary>
public sealed class JwtSettings
{
    /// <summary>
    ///     Signing key; null when the configuration holds no value (EN)<br />
    ///     Khóa ký; null khi cấu hình không có giá trị (VI)
    /// </summary>
    public string? SecretKey { get; set; }

    /// <summary>
    ///     Accepted issuer (EN)<br />
    ///     Issuer được chấp nhận (VI)
    /// </summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>
    ///     Accepted audience (EN)<br />
    ///     Audience được chấp nhận (VI)
    /// </summary>
    public string Audience { get; set; } = string.Empty;
}

/// <summary>
///     Authentication and default-deny authorization. (EN)<br />
///     Xác thực và phân quyền mặc định từ chối. (VI)
/// </summary>
public static class AuthenticationExtensions
{
    private const int MinimumKeyBytes = 32;

    /// <summary>
    ///     Adds bearer authentication, and one owner policy used both as default and as fallback. The key is checked when
    ///     the host starts, so design-time tools can still build the host without it. (EN)<br />
    ///     Thêm xác thực bearer, và một policy chủ sở hữu dùng làm cả mặc định lẫn fallback. Khóa được kiểm khi host start,
    ///     nên công cụ design-time vẫn build được host khi thiếu khóa. (VI)
    /// </summary>
    public static IServiceCollection AddOwnerAuthentication(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<JwtSettings>()
            .Bind(configuration.GetSection(nameof(JwtSettings)))
            .Validate(settings => Encoding.UTF8.GetByteCount(settings.SecretKey ?? string.Empty) >= MinimumKeyBytes,
                $"JwtSettings signing key must be at least {MinimumKeyBytes} bytes.")
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtSettings>>((bearer, jwt) =>
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwt.Value.Issuer,
                    ValidAudience = jwt.Value.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Value.SecretKey!))
                });

        var owner = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(context => CurrentUserContext.GetOwner(context.User) != null)
            .Build();
        services.AddAuthorization(options =>
        {
            options.DefaultPolicy = owner;
            options.FallbackPolicy = owner;
        });
        return services;
    }
}
