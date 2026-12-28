using CoreFinance.Domain.Constants;

namespace CoreFinance.Domain.UnitOfWorks;

/// <summary>
///     (EN) A resource lock was not granted within the caller's time limit. Nothing was written and the same call can be
///     retried.<br />
///     (VI) Không lấy được khóa tài nguyên trong thời gian bên gọi cho phép. Không có gì được ghi và có thể gọi lại.
/// </summary>
/// <param name="innerException">
///     (EN) The database error that reported the timeout.<br />
///     (VI) Lỗi cơ sở dữ liệu báo quá thời gian chờ.
/// </param>
public sealed class ResourceLockTimeoutException(Exception? innerException = null)
    : Exception(CoreFinanceMessages.AccountBusy, innerException);
