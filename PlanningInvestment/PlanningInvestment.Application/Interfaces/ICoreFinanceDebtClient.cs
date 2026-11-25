namespace PlanningInvestment.Application.Interfaces;

/// <summary>
///     Calls the internal debt endpoints of CoreFinance on behalf of the current user. Every call is idempotent on the
///     CoreFinance side. A call throws <see cref="CoreFinanceRejectedException" /> when CoreFinance refused it, and
///     <see cref="CoreFinanceUnknownException" /> when the outcome is unknown. (EN)<br />
///     Gọi các endpoint khoản nợ nội bộ của CoreFinance thay mặt người dùng hiện tại. Mọi lời gọi đều idempotent ở phía
///     CoreFinance. Lời gọi ném <see cref="CoreFinanceRejectedException" /> khi CoreFinance từ chối, và
///     <see cref="CoreFinanceUnknownException" /> khi không rõ kết quả. (VI)
/// </summary>
public interface ICoreFinanceDebtClient
{
    /// <summary>
    ///     Creates or links the disbursement transaction of the debt. (EN)<br />
    ///     Tạo hoặc liên kết giao dịch giải ngân của khoản. (VI)
    /// </summary>
    Task<CoreFinanceDisbursement> RecordDisbursementAsync(Guid debtId, CoreFinanceDisbursementRequest request);

    /// <summary>
    ///     Gets the linked disbursement transaction, or null when there is none. (EN)<br />
    ///     Lấy giao dịch giải ngân đang liên kết, hoặc null khi không có. (VI)
    /// </summary>
    Task<CoreFinanceDisbursement?> GetDisbursementAsync(Guid debtId);

    /// <summary>
    ///     Cancels the pending installments and removes every link of the debt. (EN)<br />
    ///     Hủy các kỳ chờ và gỡ mọi liên kết của khoản. (VI)
    /// </summary>
    Task DeleteAsync(Guid debtId);

    /// <summary>
    ///     Cancels the pending installments; with a linked payment, locks every linked transaction for good. (EN)<br />
    ///     Hủy các kỳ chờ; khi còn thanh toán đang gắn thì khóa vĩnh viễn mọi giao dịch đang gắn. (VI)
    /// </summary>
    Task CloseAsync(Guid debtId);

    /// <summary>
    ///     Creates or links the transaction of a payment, and confirms its installment. (EN)<br />
    ///     Tạo hoặc liên kết giao dịch của thanh toán, và xác nhận kỳ của nó. (VI)
    /// </summary>
    Task<CoreFinancePayment> RecordPaymentAsync(Guid debtId, Guid paymentId, CoreFinancePaymentRequest request);

    /// <summary>
    ///     Cancels the pending installments of a settled debt, marked so that they can be restored. (EN)<br />
    ///     Hủy các kỳ chờ của khoản đã tất toán, có đánh dấu để khôi phục được. (VI)
    /// </summary>
    Task SettleAsync(Guid debtId);

    /// <summary>
    ///     Restores the installments that settling cancelled. (EN)<br />
    ///     Khôi phục các kỳ mà tất toán đã hủy. (VI)
    /// </summary>
    Task RestoreAsync(Guid debtId);

    /// <summary>
    ///     Removes the link of a payment. (EN)<br />
    ///     Gỡ liên kết của một thanh toán. (VI)
    /// </summary>
    Task ReleasePaymentAsync(Guid debtId, Guid paymentId);

    /// <summary>
    ///     Stores a schedule version in place of the pending installments. (EN)<br />
    ///     Lưu một phiên bản lịch thay cho các kỳ chờ. (VI)
    /// </summary>
    Task<CoreFinanceSchedule> ReplaceScheduleAsync(Guid debtId, int version, CoreFinanceScheduleRequest request);

    /// <summary>
    ///     Gets the installments of the debt. (EN)<br />
    ///     Lấy các kỳ của khoản. (VI)
    /// </summary>
    Task<IReadOnlyList<CoreFinanceInstallment>> GetInstallmentsAsync(Guid debtId);

    /// <summary>
    ///     Changes one pending installment. (EN)<br />
    ///     Chỉnh một kỳ chờ. (VI)
    /// </summary>
    Task<CoreFinanceInstallment> AdjustInstallmentAsync(Guid debtId, Guid installmentId, CoreFinanceAdjustment adjustment);

    /// <summary>
    ///     Writes the labels shown on the installments. (EN)<br />
    ///     Ghi nhãn hiện trên các kỳ. (VI)
    /// </summary>
    Task UpdateLabelsAsync(Guid debtId, CoreFinanceLabels labels);
}

/// <summary>
///     Fixed values of the internal debt contract. (EN)<br />
///     Giá trị cố định của hợp đồng khoản nợ nội bộ. (VI)
/// </summary>
public static class CoreFinanceDebtValues
{
    /// <summary>
    ///     CoreFinance creates the transaction. (EN)<br />
    ///     CoreFinance tạo giao dịch. (VI)
    /// </summary>
    public const string ModeCreate = "create";

    /// <summary>
    ///     CoreFinance links an existing transaction. (EN)<br />
    ///     CoreFinance liên kết giao dịch có sẵn. (VI)
    /// </summary>
    public const string ModeLink = "link";

    /// <summary>
    ///     CoreFinance links an existing transaction whose principal is part of the initial balance. (EN)<br />
    ///     CoreFinance liên kết giao dịch có sẵn mà gốc đã nằm trong dư nợ ban đầu. (VI)
    /// </summary>
    public const string ModeCountedInInitialBalance = "countedInInitialBalance";

    /// <summary>
    ///     The owner owes. (EN)<br />
    ///     Chủ sở hữu đi vay. (VI)
    /// </summary>
    public const string DirectionBorrow = "borrow";

    /// <summary>
    ///     The owner lends. (EN)<br />
    ///     Chủ sở hữu cho vay. (VI)
    /// </summary>
    public const string DirectionLend = "lend";

    /// <summary>
    ///     The transaction was created for the debt. (EN)<br />
    ///     Giao dịch được tạo cho khoản nợ. (VI)
    /// </summary>
    public const string OriginCreated = "created";

    /// <summary>
    ///     Status of an installment that is not processed yet. (EN)<br />
    ///     Trạng thái của kỳ chưa xử lý. (VI)
    /// </summary>
    public const string InstallmentPending = "Pending";

    /// <summary>
    ///     Calendar day of the contract, in UTC+7. (EN)<br />
    ///     Ngày lịch của hợp đồng, theo UTC+7. (VI)
    /// </summary>
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    ///     Error code of a debt without disbursement. (EN)<br />
    ///     Mã lỗi của khoản không có giải ngân. (VI)
    /// </summary>
    public const string DisbursementNotFound = "debt_disbursement_not_found";

    /// <summary>
    ///     Error code of a lost race, which says nothing about the operation itself. (EN)<br />
    ///     Mã lỗi khi thua một cuộc đua, không nói gì về chính thao tác. (VI)
    /// </summary>
    public const string ConcurrencyConflict = "concurrency_conflict";
}

/// <summary>
///     Body of a disbursement call. (EN)<br />
///     Body của lời gọi giải ngân. (VI)
/// </summary>
public sealed record CoreFinanceDisbursementRequest(
    string Mode,
    string Direction,
    decimal Amount,
    Guid? AccountId,
    string? Date,
    Guid? TransactionId,
    string DebtName);

/// <summary>
///     Disbursement transaction held by CoreFinance. (EN)<br />
///     Giao dịch giải ngân ở CoreFinance. (VI)
/// </summary>
public sealed record CoreFinanceDisbursement(
    Guid TransactionId,
    DateOnly Date,
    decimal Amount,
    string Origin,
    string? AccountName = null);

/// <summary>
///     Body of a payment call. (EN)<br />
///     Body của lời gọi thanh toán. (VI)
/// </summary>
public sealed record CoreFinancePaymentRequest(
    string Mode,
    string Direction,
    decimal Principal,
    decimal Interest,
    Guid? AccountId,
    string? PaymentDate,
    Guid? TransactionId,
    Guid? InstallmentId,
    string DebtName);

/// <summary>
///     Transaction of a payment held by CoreFinance. (EN)<br />
///     Giao dịch của thanh toán ở CoreFinance. (VI)
/// </summary>
public sealed record CoreFinancePayment(Guid TransactionId, DateOnly PaymentDate);

/// <summary>
///     Amounts of a new installment. (EN)<br />
///     Số tiền của một kỳ mới. (VI)
/// </summary>
public sealed record CoreFinanceInstallmentAmounts(decimal Principal, decimal Interest);

/// <summary>
///     Body of a schedule call. (EN)<br />
///     Body của lời gọi lịch. (VI)
/// </summary>
public sealed record CoreFinanceScheduleRequest(
    string Direction,
    string? FirstDueDate,
    string DebtName,
    string? DebtCounterparty,
    IReadOnlyList<CoreFinanceInstallmentAmounts> Installments);

/// <summary>
///     Installment held by CoreFinance. (EN)<br />
///     Kỳ ở CoreFinance. (VI)
/// </summary>
public sealed record CoreFinanceInstallment(
    Guid Id,
    int ScheduleVersion,
    int InstallmentNo,
    DateOnly DueDate,
    decimal Principal,
    decimal Interest,
    decimal Amount,
    bool IsAdjusted,
    string Status,
    bool CancelledBySettlement,
    decimal? OriginalPrincipal = null,
    decimal? OriginalInterest = null,
    string? AdjustmentReason = null);

/// <summary>
///     Schedule version held by CoreFinance. (EN)<br />
///     Phiên bản lịch ở CoreFinance. (VI)
/// </summary>
public sealed record CoreFinanceSchedule(int Version, IReadOnlyList<CoreFinanceInstallment> Installments);

/// <summary>
///     Body of an installment change. (EN)<br />
///     Body của việc chỉnh kỳ. (VI)
/// </summary>
public sealed record CoreFinanceAdjustment(decimal Principal, decimal Interest, string Reason);

/// <summary>
///     Labels of a debt. (EN)<br />
///     Nhãn của khoản nợ. (VI)
/// </summary>
public sealed record CoreFinanceLabels(string DebtName, string? DebtCounterparty);

/// <summary>
///     CoreFinance refused the call clearly, so the call changed nothing. (EN)<br />
///     CoreFinance từ chối rõ ràng, nên lời gọi không đổi gì. (VI)
/// </summary>
public sealed class CoreFinanceRejectedException(int statusCode, string code, string message) : Exception(message)
{
    /// <summary>
    ///     Gets the HTTP status: 400, 404 or 409. (EN)<br />
    ///     Lấy HTTP status: 400, 404 hoặc 409. (VI)
    /// </summary>
    public int StatusCode => statusCode;

    /// <summary>
    ///     Gets the error code of CoreFinance. (EN)<br />
    ///     Lấy mã lỗi của CoreFinance. (VI)
    /// </summary>
    public string Code => code;
}

/// <summary>
///     CoreFinance gave no clear answer, so the call may or may not have taken effect. (EN)<br />
///     CoreFinance không trả lời rõ ràng, nên lời gọi có thể đã hoặc chưa có hiệu lực. (VI)
/// </summary>
public sealed class CoreFinanceUnknownException(string message, Exception? inner = null) : Exception(message, inner);
