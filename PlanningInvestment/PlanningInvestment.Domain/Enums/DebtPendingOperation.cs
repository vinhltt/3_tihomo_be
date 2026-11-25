namespace PlanningInvestment.Domain.Enums;

/// <summary>
///     Represents the single operation that still has to finish in CoreFinance. (EN)<br />
///     Biểu thị thao tác duy nhất còn phải hoàn tất ở CoreFinance. (VI)
/// </summary>
public enum DebtPendingOperation
{
    /// <summary>
    ///     Nothing is pending. (EN)<br />
    ///     Không có thao tác chờ. (VI)
    /// </summary>
    None = 0,

    /// <summary>
    ///     The debt is being deleted. (EN)<br />
    ///     Đang xóa khoản. (VI)
    /// </summary>
    Deleting = 1,

    /// <summary>
    ///     The debt is being closed. (EN)<br />
    ///     Đang đóng khoản. (VI)
    /// </summary>
    Closing = 2,

    /// <summary>
    ///     Remaining installments are being cancelled after settlement. (EN)<br />
    ///     Đang hủy các kỳ còn lại sau khi tất toán. (VI)
    /// </summary>
    Settling = 3,

    /// <summary>
    ///     A schedule is being written. (EN)<br />
    ///     Đang ghi lịch. (VI)
    /// </summary>
    Scheduling = 4,

    /// <summary>
    ///     A payment is being cancelled. (EN)<br />
    ///     Đang hủy thanh toán. (VI)
    /// </summary>
    Cancelling = 5,

    /// <summary>
    ///     Installments cancelled by settlement are being restored. (EN)<br />
    ///     Đang khôi phục các kỳ đã hủy do tất toán. (VI)
    /// </summary>
    Restoring = 6
}
