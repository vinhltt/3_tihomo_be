namespace PlanningInvestment.Application.Exceptions;

/// <summary>
///     Error codes of the debt API. (EN)<br />
///     Mã lỗi của API khoản nợ. (VI)
/// </summary>
public static class DebtErrorCodes
{
    /// <summary>
    ///     The request holds a value that is not allowed. (EN)<br />
    ///     Yêu cầu có giá trị không hợp lệ. (VI)
    /// </summary>
    public const string InvalidRequest = "DEBT_INVALID_REQUEST";

    /// <summary>
    ///     The debt does not exist for this owner. (EN)<br />
    ///     Khoản nợ không tồn tại với chủ sở hữu này. (VI)
    /// </summary>
    public const string NotFound = "DEBT_NOT_FOUND";

    /// <summary>
    ///     The status or the field does not allow the operation. (EN)<br />
    ///     Trạng thái hoặc field không cho phép thao tác. (VI)
    /// </summary>
    public const string InvalidState = "DEBT_INVALID_STATE";

    /// <summary>
    ///     Another operation on the debt is unfinished. (EN)<br />
    ///     Một thao tác khác trên khoản chưa hoàn tất. (VI)
    /// </summary>
    public const string Busy = "DEBT_BUSY";

    /// <summary>
    ///     The cancellation came before a late CoreFinance call can be ruled out. (EN)<br />
    ///     Hủy trước khi loại trừ được lời gọi CoreFinance đến muộn. (VI)
    /// </summary>
    public const string CancelTooEarly = "DEBT_CANCEL_TOO_EARLY";

    /// <summary>
    ///     Payment not found. (EN)<br />
    ///     Không tìm thấy thanh toán. (VI)
    /// </summary>
    public const string PaymentNotFound = "DEBT_PAYMENT_NOT_FOUND";

    /// <summary>
    ///     The principal does not fit. (EN)<br />
    ///     Phần gốc vượt mức cho phép. (VI)
    /// </summary>
    public const string PrincipalTooLarge = "DEBT_PRINCIPAL_TOO_LARGE";

    /// <summary>
    ///     The key of a recorded payment came back with other content. (EN)<br />
    ///     Khóa của thanh toán đã ghi được gửi lại với nội dung khác. (VI)
    /// </summary>
    public const string IdempotencyKeyReused = "IDEMPOTENCY_KEY_REUSED";

    /// <summary>
    ///     The transaction or the installment has a live payment; the code of CoreFinance for the same refusal. (EN)<br />
    ///     Giao dịch hoặc kỳ đã có thanh toán hiệu lực; mã của CoreFinance cho cùng lý do từ chối. (VI)
    /// </summary>
    public const string AlreadyLinked = "already_linked";

    /// <summary>
    ///     The debt already has a schedule. (EN)<br />
    ///     Khoản nợ đã có lịch. (VI)
    /// </summary>
    public const string ScheduleExists = "DEBT_SCHEDULE_EXISTS";

    /// <summary>
    ///     The schedule is not the one the caller saw. (EN)<br />
    ///     Lịch không còn là lịch nơi gọi đã thấy. (VI)
    /// </summary>
    public const string ScheduleChanged = "DEBT_SCHEDULE_CHANGED";

    /// <summary>
    ///     CoreFinance gave no clear answer. (EN)<br />
    ///     CoreFinance không trả lời rõ ràng. (VI)
    /// </summary>
    public const string CoreFinanceUnavailable = "CORE_FINANCE_UNAVAILABLE";
}

/// <summary>
///     Kind of a refused debt operation. (EN)<br />
///     Loại từ chối của một thao tác khoản nợ. (VI)
/// </summary>
public enum DebtRuleFailure
{
    /// <summary>
    ///     The request is wrong. (EN)<br />
    ///     Yêu cầu sai. (VI)
    /// </summary>
    InvalidRequest,

    /// <summary>
    ///     The target does not exist. (EN)<br />
    ///     Đích không tồn tại. (VI)
    /// </summary>
    NotFound,

    /// <summary>
    ///     The current state refuses the operation. (EN)<br />
    ///     Trạng thái hiện tại từ chối thao tác. (VI)
    /// </summary>
    Conflict
}

/// <summary>
///     A debt rule refused the operation. (EN)<br />
///     Một quy tắc khoản nợ từ chối thao tác. (VI)
/// </summary>
public sealed class DebtRuleException(DebtRuleFailure failure, string code, string message) : Exception(message)
{
    /// <summary>
    ///     Gets the kind of refusal. (EN)<br />
    ///     Lấy loại từ chối. (VI)
    /// </summary>
    public DebtRuleFailure Failure => failure;

    /// <summary>
    ///     Gets the error code. (EN)<br />
    ///     Lấy mã lỗi. (VI)
    /// </summary>
    public string Code => code;

    /// <summary>
    ///     Refuses a value of the request. (EN)<br />
    ///     Từ chối một giá trị của yêu cầu. (VI)
    /// </summary>
    public static DebtRuleException Invalid(string message) =>
        new(DebtRuleFailure.InvalidRequest, DebtErrorCodes.InvalidRequest, message);

    /// <summary>
    ///     Refuses a debt the owner does not have. (EN)<br />
    ///     Từ chối khoản mà chủ sở hữu không có. (VI)
    /// </summary>
    public static DebtRuleException NotFound() =>
        new(DebtRuleFailure.NotFound, DebtErrorCodes.NotFound, "The debt was not found / Không tìm thấy khoản nợ");

    /// <summary>
    ///     Refuses by status or field. (EN)<br />
    ///     Từ chối theo trạng thái hoặc field. (VI)
    /// </summary>
    public static DebtRuleException InvalidState(string message) =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.InvalidState, message);

    /// <summary>
    ///     Refuses because another operation is unfinished. (EN)<br />
    ///     Từ chối vì một thao tác khác chưa hoàn tất. (VI)
    /// </summary>
    public static DebtRuleException Busy() =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.Busy,
            "Another operation on this debt is unfinished; sync the debt again, then retry / Một thao tác khác trên khoản nợ này chưa hoàn tất; hãy đồng bộ lại khoản rồi thử lại");

    /// <summary>
    ///     Payment not found. (EN)<br />
    ///     Không tìm thấy thanh toán. (VI)
    /// </summary>
    public static DebtRuleException PaymentNotFound() =>
        new(DebtRuleFailure.NotFound, DebtErrorCodes.PaymentNotFound,
            "The payment was not found / Không tìm thấy thanh toán");

    /// <summary>
    ///     The principal does not fit. (EN)<br />
    ///     Phần gốc vượt mức cho phép. (VI)
    /// </summary>
    public static DebtRuleException PrincipalTooLarge(string message) =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.PrincipalTooLarge, message);

    /// <summary>
    ///     The key was used with other content. (EN)<br />
    ///     Khóa đã được dùng với nội dung khác. (VI)
    /// </summary>
    public static DebtRuleException IdempotencyKeyReused() =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.IdempotencyKeyReused,
            "This key was used for another payment / Khóa này đã dùng cho thanh toán khác");

    /// <summary>
    ///     The transaction or the installment has a live payment. (EN)<br />
    ///     Giao dịch hoặc kỳ đã có thanh toán hiệu lực. (VI)
    /// </summary>
    public static DebtRuleException AlreadyLinked() =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.AlreadyLinked,
            "The transaction or the installment already has a payment / Giao dịch hoặc kỳ này đã có thanh toán");

    /// <summary>
    ///     The debt already has a schedule. (EN)<br />
    ///     Khoản nợ đã có lịch. (VI)
    /// </summary>
    public static DebtRuleException ScheduleExists() =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.ScheduleExists,
            "The debt already has a schedule; recalculate its remaining installments instead / Khoản nợ đã có lịch; hãy dùng tính lại các kỳ còn lại");

    /// <summary>
    ///     The schedule is not the one the caller saw. (EN)<br />
    ///     Lịch không còn là lịch nơi gọi đã thấy. (VI)
    /// </summary>
    public static DebtRuleException ScheduleChanged() =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.ScheduleChanged,
            "The schedule changed meanwhile; load it again / Lịch đã thay đổi; hãy tải lại");

    /// <summary>
    ///     Refuses a cancellation that came too early. (EN)<br />
    ///     Từ chối lần hủy đến quá sớm. (VI)
    /// </summary>
    public static DebtRuleException CancelTooEarly(int seconds) =>
        new(DebtRuleFailure.Conflict, DebtErrorCodes.CancelTooEarly,
            $"Cancelling is possible in {seconds} seconds / Có thể hủy sau {seconds} giây nữa");
}
