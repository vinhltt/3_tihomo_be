namespace PlanningInvestment.Domain.Enums;

/// <summary>
///     Represents the status of a debt payment. (EN)<br />
///     Biểu thị trạng thái của thanh toán. (VI)
/// </summary>
public enum DebtPaymentStatus
{
    /// <summary>
    ///     Waiting for the transaction to be confirmed. (EN)<br />
    ///     Đang chờ xác nhận giao dịch. (VI)
    /// </summary>
    Pending = 0,

    /// <summary>
    ///     The principal was taken off the balance. (EN)<br />
    ///     Đã trừ gốc vào dư nợ. (VI)
    /// </summary>
    Applied = 1,

    /// <summary>
    ///     The principal was already part of the initial balance. (EN)<br />
    ///     Gốc đã được tính trong dư nợ ban đầu. (VI)
    /// </summary>
    CountedInInitialBalance = 2,

    /// <summary>
    ///     The payment no longer counts. (EN)<br />
    ///     Thanh toán không còn hiệu lực. (VI)
    /// </summary>
    Cancelled = 3
}
