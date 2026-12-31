namespace CoreFinance.Application.DTOs.Account;

/// <summary>
///     (EN) Form of an unlock request.<br />
///     (VI) Form của yêu cầu mở khóa.
/// </summary>
public class BalanceUnlockRequest
{
    /// <summary>
    ///     (EN) The locked transaction that becomes the last locked one; null unlocks every transaction. The API reads null
    ///     only from a request that sends no data: data without a valid transactionId in a form is 400.<br />
    ///     (VI) Giao dịch đang khóa sẽ thành giao dịch khóa cuối; null là mở mọi giao dịch. API chỉ hiểu là null khi yêu cầu
    ///     không gửi dữ liệu nào: có gửi dữ liệu mà form không có transactionId hợp lệ trả 400.
    /// </summary>
    public Guid? TransactionId { get; set; }
}
