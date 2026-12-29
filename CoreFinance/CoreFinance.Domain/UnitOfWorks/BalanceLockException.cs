namespace CoreFinance.Domain.UnitOfWorks;

/// <summary>
///     (EN) A request conflicts with the balance lock of an account. Nothing was written.<br />
///     (VI) Yêu cầu xung đột với khóa số dư của account. Không có gì được ghi.
/// </summary>
/// <param name="code">
///     (EN) Stable code of the cause, from CoreFinanceErrorCodes.<br />
///     (VI) Mã ổn định của nguyên nhân, lấy từ CoreFinanceErrorCodes.
/// </param>
/// <param name="message">
///     (EN) Bilingual message for the user, from CoreFinanceMessages.<br />
///     (VI) Thông báo song ngữ cho người dùng, lấy từ CoreFinanceMessages.
/// </param>
/// <param name="innerException">
///     (EN) The database error, when the database refused the write.<br />
///     (VI) Lỗi cơ sở dữ liệu, khi cơ sở dữ liệu từ chối thao tác ghi.
/// </param>
public sealed class BalanceLockException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>
    ///     (EN) Stable machine-readable code of the cause.<br />
    ///     (VI) Mã ổn định của nguyên nhân để máy xử lý.
    /// </summary>
    public string Code { get; } = code;
}
