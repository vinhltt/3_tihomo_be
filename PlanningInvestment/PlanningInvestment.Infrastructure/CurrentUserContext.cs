using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PlanningInvestment.Domain.BaseRepositories;

namespace PlanningInvestment.Infrastructure;

/// <summary>
///     Reads the owner from the authenticated NameIdentifier claim of the current request; there is no background
///     owner. (EN)<br />
///     Đọc chủ sở hữu từ claim NameIdentifier đã xác thực của request hiện tại; không có owner nền. (VI)
/// </summary>
public sealed class CurrentUserContext(IHttpContextAccessor httpContextAccessor) : ICurrentUserContext
{
    /// <inheritdoc />
    public Guid UserId => GetOwner(httpContextAccessor.HttpContext?.User)
                          ?? throw new UnauthorizedAccessException(
                              "An authenticated NameIdentifier claim holding a GUID is required.");

    /// <summary>
    ///     Gets the owner claim, never from an unauthenticated identity. (EN)<br />
    ///     Lấy claim chủ sở hữu, không bao giờ từ identity chưa xác thực. (VI)
    /// </summary>
    public static Guid? GetOwner(ClaimsPrincipal? principal)
    {
        var claim = principal?.Identities
            .Where(identity => identity.IsAuthenticated)
            .SelectMany(identity => identity.FindAll(ClaimTypes.NameIdentifier))
            .FirstOrDefault();

        return Guid.TryParse(claim?.Value, out var ownerId) && ownerId != Guid.Empty ? ownerId : null;
    }
}
