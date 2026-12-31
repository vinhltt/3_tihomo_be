namespace CoreFinance.Domain.Constants;

/// <summary>
///     (EN) Stable machine-readable codes for CoreFinance owner authorization, expected-transaction commands,
///     transaction writes and the internal debt API.<br />
///     (VI) Mã ổn định để máy xử lý cho phân quyền owner, lệnh giao dịch dự kiến, thao tác ghi giao dịch và API nợ
///     nội bộ của CoreFinance.
/// </summary>
public static class CoreFinanceErrorCodes
{
    /// <summary>
    ///     (EN) Invalid model state, request validation or unsupported input values.<br />
    ///     (VI) Model-state, kiểm tra request hoặc giá trị đầu vào không hợp lệ/không được hỗ trợ.
    /// </summary>
    public const string InvalidRequest = "invalid_request";
    /// <summary>
    ///     (EN) A failed save or unexpected request failure, without exposing persistence details.<br />
    ///     (VI) Lưu thất bại hoặc lỗi request ngoài dự kiến, không lộ chi tiết lưu trữ.
    /// </summary>
    public const string PersistenceError = "persistence_error";
    /// <summary>
    ///     (EN) The requested period is absent or outside the current owner's scope.<br />
    ///     (VI) Kỳ được yêu cầu không tồn tại hoặc ngoài phạm vi owner hiện tại.
    /// </summary>
    public const string ExpectedTransactionNotFound = "expected_transaction_not_found";
    /// <summary>
    ///     (EN) A not-found exception for a period or reference, without identifying foreign resources.<br />
    ///     (VI) Exception không tìm thấy kỳ hoặc tham chiếu, không chỉ ra tài nguyên của owner khác.
    /// </summary>
    public const string ResourceNotFound = "resource_not_found";
    /// <summary>
    ///     (EN) The period's lifecycle state or existing link prevents the requested edit or command.<br />
    ///     (VI) Trạng thái vòng đời hoặc liên kết đã có của kỳ ngăn chỉnh sửa hay thực hiện lệnh.
    /// </summary>
    public const string StateConflict = "state_conflict";
    /// <summary>
    ///     (EN) The original concurrency token lost a race with another write of the same period or transaction.<br />
    ///     (VI) Token đồng thời gốc không còn khớp do một thao tác ghi khác vào cùng kỳ hoặc cùng giao dịch.
    /// </summary>
    public const string ConcurrencyConflict = "concurrency_conflict";
    /// <summary>
    ///     (EN) An actual transaction is already reserved by a debt link or by another period, including a tombstone.<br />
    ///     (VI) Giao dịch thực đã được một liên kết nợ hoặc kỳ khác giữ chỗ, kể cả bản xóa mềm.
    /// </summary>
    public const string AlreadyLinked = "already_linked";
    /// <summary>
    ///     (EN) The template/calendar-day uniqueness constraint rejects a duplicate period.<br />
    ///     (VI) Ràng buộc duy nhất theo mẫu/ngày lịch từ chối kỳ trùng.
    /// </summary>
    public const string DuplicatePeriod = "duplicate_period";
    /// <summary>
    ///     (EN) Authentication challenge (401), or owner-access exception (401/403 according to authentication).<br />
    ///     (VI) Yêu cầu xác thực (401), hoặc exception truy cập owner (401/403 tùy trạng thái xác thực).
    /// </summary>
    public const string Unauthorized = "unauthorized";
    /// <summary>
    ///     (EN) An authenticated request fails the owner policy before action execution (403).<br />
    ///     (VI) Request đã xác thực không đạt chính sách owner trước khi chạy action (403).
    /// </summary>
    public const string Forbidden = "forbidden";
    /// <summary>
    ///     (EN) Record-payment was requested for a type other than income or expense.<br />
    ///     (VI) Yêu cầu ghi nhận thanh toán cho loại không phải thu hoặc chi.
    /// </summary>
    public const string UnsupportedTransactionType = "unsupported_transaction_type";
    /// <summary>
    ///     (EN) A payment or adjustment requires a strictly positive expected amount.<br />
    ///     (VI) Thanh toán hoặc điều chỉnh yêu cầu số tiền dự kiến lớn hơn 0.
    /// </summary>
    public const string InvalidAmount = "invalid_amount";
    /// <summary>
    ///     (EN) The supplied payment account differs from the period's bound account.<br />
    ///     (VI) Tài khoản thanh toán được gửi khác tài khoản đã gắn với kỳ.
    /// </summary>
    public const string AccountOverrideNotAllowed = "account_override_not_allowed";
    /// <summary>
    ///     (EN) Payment has neither a usable bound account nor a nonempty fallback selection.<br />
    ///     (VI) Thanh toán không có tài khoản đã gắn dùng được hoặc lựa chọn dự phòng với ID khác rỗng.
    /// </summary>
    public const string AccountRequired = "account_required";
    /// <summary>
    ///     (EN) The payment or disbursement account is missing or outside the current owner's scope.<br />
    ///     (VI) Tài khoản thanh toán hoặc giải ngân không tồn tại hoặc ngoài phạm vi owner hiện tại.
    /// </summary>
    public const string AccountNotFound = "account_not_found";
    /// <summary>
    ///     (EN) Link-existing confirmation received an empty actual-transaction identifier.<br />
    ///     (VI) Xác nhận liên kết giao dịch có sẵn nhận ID giao dịch thực rỗng.
    /// </summary>
    public const string InvalidActualTransaction = "invalid_actual_transaction";
    /// <summary>
    ///     (EN) The actual to link is missing, deleted or outside the current owner's scope.<br />
    ///     (VI) Giao dịch thực cần liên kết không tồn tại, đã xóa hoặc ngoài phạm vi owner hiện tại.
    /// </summary>
    public const string ActualTransactionNotFound = "actual_transaction_not_found";
    /// <summary>
    ///     (EN) Cancellation or adjustment lacks a nonblank reason of at most 500 characters.<br />
    ///     (VI) Hủy hoặc điều chỉnh thiếu lý do không chỉ chứa khoảng trắng, tối đa 500 ký tự.
    /// </summary>
    public const string InvalidReason = "invalid_reason";
    /// <summary>
    ///     (EN) A lifecycle command's transaction committed; this is not an error despite the catalogue name.<br />
    ///     (VI) Transaction của lệnh vòng đời đã commit; đây không phải lỗi dù tên danh mục là mã lỗi.
    /// </summary>
    public const string Success = "success";
    /// <summary>
    ///     (EN) A transaction that holds a debt link rejects a change of its locked fields or its deletion; a permanent link
    ///     also rejects the release of its payment and the deletion of its debt.<br />
    ///     (VI) Giao dịch đang giữ liên kết nợ từ chối đổi trường bị khóa hoặc bị xóa; liên kết vĩnh viễn còn từ chối gỡ thanh
    ///     toán và xóa khoản nợ của nó.
    /// </summary>
    public const string DebtLinkedTransactionLocked = "debt_linked_transaction_locked";
    /// <summary>
    ///     (EN) A lifecycle command targets an expected period that belongs to a debt.<br />
    ///     (VI) Lệnh vòng đời nhắm tới kỳ dự kiến thuộc khoản nợ.
    /// </summary>
    public const string DebtInstallmentLocked = "debt_installment_locked";
    /// <summary>
    ///     (EN) Link-existing confirmation selected an actual transaction that holds a debt link.<br />
    ///     (VI) Xác nhận liên kết giao dịch có sẵn chọn giao dịch thực đang giữ liên kết nợ.
    /// </summary>
    public const string DebtLinkedTransaction = "debt_linked_transaction";
    /// <summary>
    ///     (EN) The payment's transaction is held by another debt or by another link of the same owner.<br />
    ///     (VI) Giao dịch của thanh toán đang do khoản nợ khác hoặc liên kết khác của cùng owner giữ.
    /// </summary>
    public const string DebtPaymentNotFound = "debt_payment_not_found";
    /// <summary>
    ///     (EN) The debt has no disbursement transaction within the current owner's scope.<br />
    ///     (VI) Khoản nợ không có giao dịch giải ngân trong phạm vi owner hiện tại.
    /// </summary>
    public const string DebtDisbursementNotFound = "debt_disbursement_not_found";
    /// <summary>
    ///     (EN) The installment is missing, deleted, foreign or belongs to another debt.<br />
    ///     (VI) Kỳ không tồn tại, đã xóa, khác owner hoặc thuộc khoản nợ khác.
    /// </summary>
    public const string DebtInstallmentNotFound = "debt_installment_not_found";
    /// <summary>
    ///     (EN) A payment or an adjustment needs an installment that is still pending.<br />
    ///     (VI) Ghi nhận thanh toán hoặc chỉnh kỳ cần kỳ còn đang chờ.
    /// </summary>
    public const string DebtInstallmentNotPending = "debt_installment_not_pending";
    /// <summary>
    ///     (EN) The installment runs the other way than the payment.<br />
    ///     (VI) Kỳ ngược chiều với thanh toán.
    /// </summary>
    public const string DebtInstallmentDirectionMismatch = "debt_installment_direction_mismatch";
    /// <summary>
    ///     (EN) The account of the transaction is not a VND account.<br />
    ///     (VI) Tài khoản của giao dịch không phải tài khoản VND.
    /// </summary>
    public const string DebtAccountNotVnd = "debt_account_not_vnd";
    /// <summary>
    ///     (EN) The amounts of an existing transaction do not form the single side the debt direction needs.<br />
    ///     (VI) Số tiền của giao dịch có sẵn không tạo thành đúng một phía mà chiều khoản nợ cần.
    /// </summary>
    public const string DebtTransactionDirectionMismatch = "debt_transaction_direction_mismatch";
    /// <summary>
    ///     (EN) The amount of an existing transaction differs from the requested total.<br />
    ///     (VI) Số tiền của giao dịch có sẵn khác tổng được yêu cầu.
    /// </summary>
    public const string DebtTransactionAmountMismatch = "debt_transaction_amount_mismatch";
    /// <summary>
    ///     (EN) The schedule version exists with another payload, or is not above the highest stored version.<br />
    ///     (VI) Version lịch đã có với nội dung khác, hoặc không lớn hơn version cao nhất đang lưu.
    /// </summary>
    public const string DebtScheduleVersionConflict = "debt_schedule_version_conflict";
    /// <summary>
    ///     (EN) A transaction write would fall before the InitDate of its account.<br />
    ///     (VI) Thao tác ghi giao dịch rơi vào trước InitDate của account.
    /// </summary>
    public const string TransactionBeforeInitDate = "transaction_before_init_date";
    /// <summary>
    ///     (EN) Another write holds the account for longer than the wait limit; nothing was written and the call can be
    ///     retried.<br />
    ///     (VI) Thao tác ghi khác giữ account lâu hơn giới hạn chờ; không ghi gì và có thể gọi lại.
    /// </summary>
    public const string AccountBusy = "account_busy";
    /// <summary>
    ///     (EN) The Idempotency-Key was already used for another account or other content; nothing was written.<br />
    ///     (VI) Idempotency-Key đã được dùng cho account khác hoặc nội dung khác; không ghi gì.
    /// </summary>
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    /// <summary>
    ///     (EN) A balance recalculation was requested while recalculation is switched off; nothing was changed.<br />
    ///     (VI) Yêu cầu tính lại số dư khi việc tính lại đang tắt; không đổi gì.
    /// </summary>
    public const string BalanceRecalculationDisabled = "balance_recalculation_disabled";
    /// <summary>
    ///     (EN) A write would change the locked region of an account.<br />
    ///     (VI) Thao tác ghi sẽ làm thay đổi đoạn đã khóa của account.
    /// </summary>
    public const string TransactionBalanceLocked = "transaction_balance_locked";
    /// <summary>
    ///     (EN) An account with locked transactions rejects a change of its start balance or date and its deletion.<br />
    ///     (VI) Account còn giao dịch đã khóa từ chối đổi số dư hay ngày khởi tạo và từ chối bị xóa.
    /// </summary>
    public const string AccountHasLockedTransactions = "account_has_locked_transactions";
    /// <summary>
    ///     (EN) A statement balance differs from the calculated balance in the region to lock.<br />
    ///     (VI) Số dư sao kê lệch số dư trong đoạn cần khóa.
    /// </summary>
    public const string BalanceLockMismatch = "balance_lock_mismatch";
    /// <summary>
    ///     (EN) On a credit card, an available limit the bank reported differs from the calculated one in the region to
    ///     lock.<br />
    ///     (VI) Với thẻ tín dụng, số khả dụng ngân hàng báo lệch số tính được trong đoạn cần khóa.
    /// </summary>
    public const string AvailableLimitLockMismatch = "available_limit_lock_mismatch";
    /// <summary>
    ///     (EN) The region to lock has a missing balance, or its recalculation is pending or failed.<br />
    ///     (VI) Đoạn cần khóa có số dư trống, hoặc đang chờ tính lại hay tính lỗi.
    /// </summary>
    public const string BalanceLockPending = "balance_lock_pending";
    /// <summary>
    ///     (EN) The target of a lock changed after the client read it.<br />
    ///     (VI) Giao dịch đích của thao tác khóa đã đổi sau khi client đọc.
    /// </summary>
    public const string BalanceLockTargetChanged = "balance_lock_target_changed";
    /// <summary>
    ///     (EN) The lock target is before the marker, or the new marker of an unlock is not a locked transaction.<br />
    ///     (VI) Đích khóa đứng trước mốc, hoặc mốc mới khi mở khóa không phải giao dịch đang khóa.
    /// </summary>
    public const string BalanceLockInvalidTarget = "balance_lock_invalid_target";
}
