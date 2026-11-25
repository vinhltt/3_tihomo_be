namespace PlanningInvestment.Domain.BaseRepositories;

/// <summary>
///     Owner of the current request. (EN)<br />
///     Chủ sở hữu của request hiện tại. (VI)
/// </summary>
public interface ICurrentUserContext
{
    /// <summary>
    ///     Gets the owner from the authenticated NameIdentifier claim. (EN)<br />
    ///     Lấy chủ sở hữu từ claim NameIdentifier đã xác thực. (VI)
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">
    ///     There is no authenticated claim holding a non-empty GUID. (EN)<br />
    ///     Không có claim đã xác thực chứa GUID khác rỗng. (VI)
    /// </exception>
    Guid UserId { get; }
}
