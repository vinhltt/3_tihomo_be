namespace PlanningInvestment.Domain.Enums;

/// <summary>
///     Represents where the disbursement transaction came from. (EN)<br />
///     Biểu thị nguồn gốc của giao dịch giải ngân. (VI)
/// </summary>
public enum DebtDisbursementOrigin
{
    /// <summary>
    ///     The system created it for this debt. (EN)<br />
    ///     Hệ thống tạo cho khoản này. (VI)
    /// </summary>
    Created = 0,

    /// <summary>
    ///     The owner linked an existing transaction. (EN)<br />
    ///     Chủ khoản liên kết giao dịch có sẵn. (VI)
    /// </summary>
    Linked = 1
}
