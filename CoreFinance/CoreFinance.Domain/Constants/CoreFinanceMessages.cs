namespace CoreFinance.Domain.Constants;

/// <summary>
///     (EN) Custom response, validation and exception text shared by CoreFinance layers.<br />
///     (VI) Nội dung phản hồi, kiểm tra và exception tùy chỉnh dùng chung giữa các tầng CoreFinance.
/// </summary>
/// <remarks>
///     (EN) Format templates retain callers' current-culture formatting; structured log templates stay at call sites.<br />
///     (VI) Mẫu định dạng giữ cách định dạng theo culture hiện tại của caller; mẫu log có cấu trúc vẫn ở nơi gọi.
/// </remarks>
public static class CoreFinanceMessages
{
    /// <summary>
    ///     (EN) The expected-period create endpoint received no request object.<br />
    ///     (VI) Endpoint tạo kỳ dự kiến không nhận được đối tượng request.
    /// </summary>
    public const string ExpectedTransactionRequestRequired = "An expected transaction request is required.";
    /// <summary>
    ///     (EN) Expected-period create/update returned no saved view; the API reports a persistence failure.<br />
    ///     (VI) Tạo/cập nhật kỳ dự kiến không trả view đã lưu; API báo lỗi lưu trữ.
    /// </summary>
    public const string ExpectedTransactionSaveFailed = "The expected transaction could not be saved.";
    /// <summary>
    ///     (EN) An update's route ID differs from its request ID.<br />
    ///     (VI) ID route của cập nhật khác ID trong request.
    /// </summary>
    public const string RouteAndRequestIdsMustMatch = "Route and request IDs must match.";
    /// <summary>
    ///     (EN) The period is missing or outside owner scope; the response does not distinguish the two.<br />
    ///     (VI) Kỳ không tồn tại hoặc ngoài phạm vi owner; phản hồi không phân biệt hai trường hợp.
    /// </summary>
    public const string ExpectedTransactionNotFound = "Expected transaction not found.";
    /// <summary>
    ///     (EN) Invalid model state is short-circuited before the expected action executes.<br />
    ///     (VI) Model-state không hợp lệ khiến request bị dừng trước khi action giao dịch dự kiến chạy.
    /// </summary>
    public const string MissingOrInvalidFields = "The request contains missing or invalid fields.";
    /// <summary>
    ///     (EN) Local not-found exception mapping hides whether the unavailable resource is a period or reference.<br />
    ///     (VI) Ánh xạ exception không tìm thấy cục bộ không tiết lộ tài nguyên thiếu là kỳ hay tham chiếu.
    /// </summary>
    public const string ExpectedTransactionOrResourceNotFound = "Expected transaction or referenced resource not found.";
    /// <summary>
    ///     (EN) A stale original concurrency token rejected a write; the caller should reload the period.<br />
    ///     (VI) Token đồng thời gốc đã cũ khiến thao tác ghi bị từ chối; caller cần tải lại kỳ.
    /// </summary>
    public const string PeriodChanged = "The period changed while being processed. Reload it before trying again.";
    /// <summary>
    ///     (EN) Another period or tombstone already reserves the requested actual-transaction link.<br />
    ///     (VI) Kỳ khác hoặc bản xóa mềm đã giữ chỗ liên kết giao dịch thực được yêu cầu.
    /// </summary>
    public const string ActualTransactionAlreadyLinked = "The actual transaction is already linked to a period.";
    /// <summary>
    ///     (EN) A unique-constraint conflict found an existing period for the template/calendar day.<br />
    ///     (VI) Xung đột ràng buộc duy nhất phát hiện kỳ đã có cho cặp mẫu/ngày lịch.
    /// </summary>
    public const string DuplicatePeriod = "A period already exists for that template and date.";
    /// <summary>
    ///     (EN) Input-related key, argument, format or overflow exceptions map to a safe request error.<br />
    ///     (VI) Exception về khóa, tham số, định dạng hoặc tràn giá trị đầu vào được ánh xạ sang lỗi request an toàn.
    /// </summary>
    public const string InvalidValues = "The request contains invalid values.";
    /// <summary>
    ///     (EN) An owner-access exception reached the expected API's local 401/403 boundary.<br />
    ///     (VI) Exception truy cập owner đi đến ranh giới 401/403 cục bộ của API giao dịch dự kiến.
    /// </summary>
    public const string AuthenticatedOwnerRequired = "An authenticated owner is required.";
    /// <summary>
    ///     (EN) Generic unexpected-action failure text that does not expose the exception or database details.<br />
    ///     (VI) Thông báo lỗi action ngoài dự kiến, không lộ exception hoặc chi tiết cơ sở dữ liệu.
    /// </summary>
    public const string OperationCouldNotBeCompleted = "The operation could not be completed.";
    /// <summary>
    ///     (EN) The owner-policy authentication challenge requires a bearer identity before action execution.<br />
    ///     (VI) Challenge xác thực của chính sách owner yêu cầu danh tính bearer trước khi chạy action.
    /// </summary>
    public const string AuthenticationRequired = "Authentication is required.";
    /// <summary>
    ///     (EN) Owner authorization rejects an authenticated request without a valid nonempty GUID owner claim.<br />
    ///     (VI) Phân quyền owner từ chối request đã xác thực nhưng thiếu claim owner là GUID hợp lệ khác rỗng.
    /// </summary>
    public const string ValidAuthenticatedOwnerClaimRequired = "A valid authenticated owner claim is required.";

    /// <summary>
    ///     (EN) A scope has neither an HTTP request nor an initialized background owner, so access fails closed.<br />
    ///     (VI) Scope không có HTTP request và cũng chưa khởi tạo owner nền nên truy cập bị từ chối.
    /// </summary>
    public const string NoUserContext = "No user context: no HTTP request and no background owner initialized for this scope.";
    /// <summary>
    ///     (EN) Background identity initialization is forbidden while an HTTP request owns the scope.<br />
    ///     (VI) Cấm khởi tạo danh tính nền khi HTTP request sở hữu scope.
    /// </summary>
    public const string BackgroundOwnerInsideHttpRequest = "A background owner cannot be set inside an HTTP request.";
    /// <summary>
    ///     (EN) A scope's background owner cannot be assigned a second time.<br />
    ///     (VI) Không được gán owner nền của scope lần thứ hai.
    /// </summary>
    public const string BackgroundOwnerAlreadyInitialized = "The background owner is already set for this scope.";
    /// <summary>
    ///     (EN) Background owner initialization rejects Guid.Empty.<br />
    ///     (VI) Khởi tạo owner nền từ chối Guid.Empty.
    /// </summary>
    public const string OwnerIdMustNotBeEmpty = "Owner ID must not be empty.";
    /// <summary>
    ///     (EN) HTTP owner resolution found no authenticated NameIdentifier with a nonempty GUID value.<br />
    ///     (VI) Phân giải owner HTTP không tìm thấy NameIdentifier đã xác thực có giá trị GUID khác rỗng.
    /// </summary>
    public const string AuthenticatedNameIdentifierRequired = "No authenticated NameIdentifier claim with a valid user ID.";
    /// <summary>
    ///     (EN) The owner/template advisory lock cannot be acquired without an open UOW transaction.<br />
    ///     (VI) Không thể lấy advisory lock owner/mẫu nếu chưa có transaction UOW đang mở.
    /// </summary>
    public const string TemplateLockRequiresTransaction = "The template lock requires an open transaction.";
    /// <summary>
    ///     (EN) A zero or negative custom day interval would prevent the recurrence schedule from advancing.<br />
    ///     (VI) Khoảng ngày tùy chỉnh bằng 0 hoặc âm khiến lịch định kỳ không tiến về phía trước.
    /// </summary>
    public const string CustomIntervalMustBePositive = "Custom interval must be greater than 0 days.";

    /// <summary>
    ///     (EN) Single-period creation wrote no entity; the create transaction must not report success.<br />
    ///     (VI) Tạo một kỳ không ghi được entity; transaction tạo không được báo thành công.
    /// </summary>
    public const string ExpectedTransactionCreateFailed = "Failed to create the expected transaction.";
    /// <summary>
    ///     (EN) The new owned period cannot be projected before commit, so its create transaction fails.<br />
    ///     (VI) Không đọc được projection kỳ mới cùng owner trước commit nên transaction tạo thất bại.
    /// </summary>
    public const string CreatedExpectedTransactionReadFailed = "The created expected transaction could not be read.";
    /// <summary>
    ///     (EN) Bulk expected-period creation wrote no entities and cannot commit as successful.<br />
    ///     (VI) Tạo hàng loạt kỳ dự kiến không ghi được entity và không thể commit như thành công.
    /// </summary>
    public const string ExpectedTransactionsCreateFailed = "Failed to create the expected transactions.";
    /// <summary>
    ///     (EN) A required account lookup found no account in the current owner's scope.<br />
    ///     (VI) Tra cứu tài khoản bắt buộc không tìm thấy tài khoản trong phạm vi owner hiện tại.
    /// </summary>
    public const string AccountNotFound = "Account not found.";
    /// <summary>
    ///     (EN) An expected-period request references no accessible owned recurring template.<br />
    ///     (VI) Request kỳ dự kiến tham chiếu mẫu định kỳ không tồn tại trong phạm vi owner có thể truy cập.
    /// </summary>
    public const string RecurringTransactionTemplateNotFound = "Recurring transaction template not found.";
    /// <summary>
    ///     (EN) Generic update rejects terminal/linked periods and direct lifecycle transitions.<br />
    ///     (VI) Cập nhật thông thường từ chối kỳ đã kết thúc/đã liên kết và chuyển trạng thái vòng đời trực tiếp.
    /// </summary>
    public const string PendingTransactionEditRequired = "Only an unlinked Pending transaction can be edited; use a command to change its status.";
    /// <summary>
    ///     (EN) A recurring period's date edit must retain its slot under the available owned template's current frequency.<br />
    ///     (VI) Sửa ngày kỳ định kỳ phải giữ slot theo tần suất hiện hành của mẫu cùng owner còn khả dụng.
    /// </summary>
    public const string ExpectedDateMustStayInSlot = "A recurring period can only be moved within its own schedule slot.";
    /// <summary>
    ///     (EN) Changing an expected amount through update requires a nonblank reason of at most 500 characters.<br />
    ///     (VI) Đổi số tiền dự kiến qua cập nhật cần lý do không chỉ chứa khoảng trắng, tối đa 500 ký tự.
    /// </summary>
    public const string AmountChangeReasonRequired = "An amount change requires a reason of at most 500 characters.";
    /// <summary>
    ///     (EN) Expected-period update wrote no entity; CRUD or command persistence fails.<br />
    ///     (VI) Cập nhật kỳ dự kiến không ghi được entity; việc lưu CRUD hoặc lệnh thất bại.
    /// </summary>
    public const string ExpectedTransactionUpdateFailed = "Failed to update the expected transaction.";
    /// <summary>
    ///     (EN) The updated period cannot be projected before commit, so the update rolls back.<br />
    ///     (VI) Không đọc được projection kỳ đã cập nhật trước commit nên cập nhật rollback.
    /// </summary>
    public const string UpdatedExpectedTransactionReadFailed = "The updated expected transaction could not be read.";
    /// <summary>
    ///     (EN) Payment received a null request or an account identifier rejected by structural validation.<br />
    ///     (VI) Thanh toán nhận request null hoặc ID tài khoản bị kiểm tra cấu trúc từ chối.
    /// </summary>
    public const string ValidPaymentRequestRequired = "A valid payment request is required.";
    /// <summary>
    ///     (EN) Record-payment rejects Transfer and other types that cannot create an actual income/expense.<br />
    ///     (VI) Ghi nhận thanh toán từ chối Transfer và loại khác không thể tạo giao dịch thu/chi thực.
    /// </summary>
    public const string PaymentTransactionTypeUnsupported = "Only income and expense periods can create a payment.";
    /// <summary>
    ///     (EN) Payment or adjustment rejects a zero or negative expected amount.<br />
    ///     (VI) Thanh toán hoặc điều chỉnh từ chối số tiền dự kiến bằng 0 hoặc âm.
    /// </summary>
    public const string ExpectedAmountMustBePositive = "The expected amount must be positive.";
    /// <summary>
    ///     (EN) A supplied payment account cannot replace the account already bound to the period.<br />
    ///     (VI) Tài khoản thanh toán được gửi không thể thay tài khoản đã gắn với kỳ.
    /// </summary>
    public const string BoundAccountCannotBeOverridden = "The bound account cannot be overridden.";
    /// <summary>
    ///     (EN) No nonempty account can be selected from the period and payment request.<br />
    ///     (VI) Không chọn được tài khoản có ID khác rỗng từ kỳ và request thanh toán.
    /// </summary>
    public const string PaymentAccountRequired = "Select an account to record this payment.";
    /// <summary>
    ///     (EN) Manual transaction creation returned no actual or an empty ID, so payment cannot commit.<br />
    ///     (VI) Đường tạo giao dịch tay không trả giao dịch thực hoặc trả ID rỗng nên thanh toán không thể commit.
    /// </summary>
    public const string ActualTransactionCreateFailed = "Failed to create the actual transaction.";
    /// <summary>
    ///     (EN) Success message returned only after the new actual and period confirmation commit together.<br />
    ///     (VI) Thông báo thành công chỉ trả sau khi giao dịch thực mới và xác nhận kỳ cùng commit.
    /// </summary>
    public const string PaymentRecorded = "Payment recorded successfully.";
    /// <summary>
    ///     (EN) Link-existing confirmation requires a nonempty actual-transaction ID.<br />
    ///     (VI) Xác nhận liên kết giao dịch có sẵn yêu cầu ID giao dịch thực khác rỗng.
    /// </summary>
    public const string ActualTransactionIdRequired = "An actual transaction ID is required.";
    /// <summary>
    ///     (EN) The requested actual is missing, soft-deleted or not owned by the period's owner.<br />
    ///     (VI) Giao dịch thực được yêu cầu không tồn tại, đã xóa mềm hoặc không thuộc owner của kỳ.
    /// </summary>
    public const string ActualTransactionNotFound = "Actual transaction not found.";
    /// <summary>
    ///     (EN) Success after committing confirmation with an existing actual link; no actual was created.<br />
    ///     (VI) Thành công sau commit xác nhận bằng liên kết giao dịch thực có sẵn; không tạo giao dịch thực.
    /// </summary>
    public const string ExpectedTransactionConfirmed = "Expected transaction confirmed successfully.";
    /// <summary>
    ///     (EN) Cancel/adjust requires a reason that is nonblank and no longer than 500 characters.<br />
    ///     (VI) Hủy/điều chỉnh yêu cầu lý do không chỉ chứa khoảng trắng và không quá 500 ký tự.
    /// </summary>
    public const string ReasonRequired = "A reason of at most 500 characters is required.";
    /// <summary>
    ///     (EN) Maximum length of a cancel, adjust or amount-change reason.<br />
    ///     (VI) Độ dài tối đa của lý do hủy, điều chỉnh hoặc đổi số tiền.
    /// </summary>
    public const int MaxReasonLength = 500;
    /// <summary>
    ///     (EN) Success after the cancellation state, reason and processing time commit.<br />
    ///     (VI) Thành công sau khi trạng thái hủy, lý do và thời điểm xử lý commit.
    /// </summary>
    public const string ExpectedTransactionCancelled = "Expected transaction cancelled successfully.";
    /// <summary>
    ///     (EN) Success after the adjustment commits while retaining the first original amount.<br />
    ///     (VI) Thành công sau khi điều chỉnh commit, vẫn giữ số gốc trước lần chỉnh đầu tiên.
    /// </summary>
    public const string ExpectedTransactionAdjusted = "Expected transaction adjusted successfully.";
    /// <summary>
    ///     (EN) Successful Pending soft-delete result; the HTTP delete success body remains empty.<br />
    ///     (VI) Kết quả xóa mềm Pending thành công; body HTTP xóa thành công vẫn rỗng.
    /// </summary>
    public const string ExpectedTransactionDeleted = "Expected transaction deleted successfully.";
    /// <summary>
    ///     (EN) A lifecycle command cannot process a terminal or already-linked period.<br />
    ///     (VI) Lệnh vòng đời không thể xử lý kỳ đã kết thúc hoặc đã liên kết.
    /// </summary>
    public const string PendingTransactionRequired = "Only an unlinked Pending transaction can be processed.";
    /// <summary>
    ///     (EN) A lifecycle command failed persistence; the response hides the underlying failure details.<br />
    ///     (VI) Lệnh vòng đời lưu thất bại; phản hồi che chi tiết lỗi bên dưới.
    /// </summary>
    public const string OperationCouldNotBeSaved = "The operation could not be saved.";

    /// <summary>
    ///     (EN) Recurring-controller 404 text for a false toggle result or next-date ArgumentException.<br />
    ///     (VI) Nội dung 404 của controller định kỳ khi bật/tắt trả false hoặc tính ngày kế tiếp ném ArgumentException.
    /// </summary>
    public const string TemplateNotFound = "Template not found";
    /// <summary>
    ///     (EN) The template active-state change committed successfully.<br />
    ///     (VI) Thay đổi trạng thái hoạt động của mẫu đã commit thành công.
    /// </summary>
    public const string TemplateStatusUpdated = "Template status updated successfully";
    /// <summary>
    ///     (EN) Single-template generation returned successfully, even when no eligible period was needed.<br />
    ///     (VI) Sinh kỳ cho một mẫu trả về thành công, kể cả khi không cần kỳ đủ điều kiện nào.
    /// </summary>
    public const string ExpectedTransactionsGenerated = "Expected transactions generated successfully";
    /// <summary>
    ///     (EN) Generation for the current owner's active auto-generate catalogue completed without a reported failure.<br />
    ///     (VI) Sinh kỳ cho danh mục mẫu hoạt động, bật tự sinh của owner hiện tại hoàn tất mà không báo lỗi.
    /// </summary>
    public const string ExpectedTransactionsGeneratedForAllActiveTemplates = "Expected transactions generated for all active templates";
    /// <summary>
    ///     (EN) Partial-generation failure: {0} is the failed-template count, {1} the total attempted-template count;
    ///     successful templates stay committed. Callers format with the current culture.<br />
    ///     (VI) Lỗi sinh một phần: {0} là số mẫu thất bại, {1} là tổng số mẫu đã thử xử lý;
    ///     mẫu thành công vẫn giữ commit. Caller định dạng theo culture hiện tại.
    /// </summary>
    public const string GenerationFailuresFormat = "Expected transaction generation failed for {0} of {1} templates; the others were generated.";
    /// <summary>
    ///     (EN) Recurring-template creation wrote no entity and must fail its transaction.<br />
    ///     (VI) Tạo mẫu định kỳ không ghi được entity nên transaction phải thất bại.
    /// </summary>
    public const string EntityCreateFailed = "Failed to create the entity";
    /// <summary>
    ///     (EN) An entity is missing from owner scope; {0} is its identifier (the template ID for recurring update),
    ///     formatted using the caller's current culture.<br />
    ///     (VI) Entity không có trong phạm vi owner; {0} là ID entity (ID mẫu khi cập nhật định kỳ),
    ///     được định dạng theo culture hiện tại của caller.
    /// </summary>
    public const string EntityNotFoundFormat = "Entity with ID {0} not found.";
    /// <summary>
    ///     (EN) Recurring-template or transaction update wrote no entity and must fail its transaction.<br />
    ///     (VI) Cập nhật mẫu định kỳ hoặc giao dịch không ghi được entity nên transaction phải thất bại.
    /// </summary>
    public const string EntityUpdateFailed = "Failed to update the entity";
    /// <summary>
    ///     (EN) Generation detected a nonadvancing schedule; {0} is the template ID, formatted with the current culture.<br />
    ///     (VI) Việc sinh phát hiện lịch không tiến; {0} là ID mẫu, định dạng theo culture hiện tại.
    /// </summary>
    public const string ScheduleDoesNotAdvanceFormat = "Schedule of template {0} does not advance.";
    /// <summary>
    ///     (EN) No owned account matches a template reference; {0} is the account ID, formatted with the current culture.<br />
    ///     (VI) Không có tài khoản cùng owner khớp tham chiếu mẫu; {0} là ID tài khoản, định dạng theo culture hiện tại.
    /// </summary>
    public const string AccountNotFoundFormat = "Account {0} not found.";

    /// <summary>
    ///     (EN) An optional template reference was supplied as Guid.Empty rather than omitted.<br />
    ///     (VI) Tham chiếu mẫu tùy chọn được gửi dưới dạng Guid.Empty thay vì bỏ qua.
    /// </summary>
    public const string TemplateIdMustNotBeEmpty = "Template ID must not be empty.";
    /// <summary>
    ///     (EN) An optional account reference or payment selection was Guid.Empty; null is structurally allowed.<br />
    ///     (VI) Tham chiếu tài khoản hoặc lựa chọn thanh toán tùy chọn là Guid.Empty; null vẫn hợp lệ về cấu trúc.
    /// </summary>
    public const string AccountIdMustNotBeEmpty = "Account ID must not be empty.";
    /// <summary>
    ///     (EN) Expected-period creation rejects every initial state except Pending.<br />
    ///     (VI) Tạo kỳ dự kiến từ chối mọi trạng thái ban đầu ngoài Pending.
    /// </summary>
    public const string NewExpectedTransactionsMustBePending = "New expected transactions must be Pending.";
    /// <summary>
    ///     (EN) A supplied account code exceeds the 50-character validation limit.<br />
    ///     (VI) Mã tài khoản được gửi vượt giới hạn kiểm tra 50 ký tự.
    /// </summary>
    public const string AccountCodeMaxLength = "Account code must not exceed 50 characters / Mã tài khoản không được vượt quá 50 ký tự";
    /// <summary>
    ///     (EN) A supplied account code contains characters outside lowercase letters, digits and underscores.<br />
    ///     (VI) Mã tài khoản được gửi chứa ký tự ngoài chữ thường, chữ số và dấu gạch dưới.
    /// </summary>
    public const string AccountCodeSnakeCase = "Account code must be snake_case (lowercase letters, numbers, underscores only) / Mã tài khoản phải là snake_case (chỉ chữ thường, số, gạch dưới)";
    /// <summary>
    ///     (EN) An account code was supplied as an empty string rather than omitted.<br />
    ///     (VI) Mã tài khoản được gửi là chuỗi rỗng thay vì bỏ qua.
    /// </summary>
    public const string AccountCodeNotEmpty = "Account code cannot be empty string / Mã tài khoản không được là chuỗi rỗng";
    /// <summary>
    ///     (EN) An account update type is missing, blank, numeric, comma-joined or not a defined account type name.<br />
    ///     (VI) Loại tài khoản khi cập nhật bị thiếu, rỗng, là số, ghép dấu phẩy hoặc không phải tên loại tài khoản đã định nghĩa.
    /// </summary>
    public const string AccountTypeInvalid = "Account type must be a defined account type name / Loại tài khoản phải là tên loại tài khoản đã định nghĩa";
    /// <summary>
    ///     (EN) Maximum number of items accepted by one batch create call.<br />
    ///     (VI) Số phần tử tối đa được nhận trong một lần tạo hàng loạt.
    /// </summary>
    public const int MaxBatchSize = 500;
    /// <summary>
    ///     (EN) A batch create call holds more items than the batch size limit; no item is validated or written.<br />
    ///     (VI) Lần tạo hàng loạt có nhiều phần tử hơn giới hạn kích thước lô; không phần tử nào được kiểm tra hay ghi.
    /// </summary>
    public const string BatchSizeExceeded = "A batch must not exceed 500 items / Một lô không được vượt quá 500 phần tử";
    /// <summary>
    ///     (EN) A batch of transactions is empty or larger than <see cref="MaxBatchSize" />; nothing is read or written.<br />
    ///     (VI) Lô giao dịch rỗng hoặc lớn hơn <see cref="MaxBatchSize" />; không đọc hay ghi gì.
    /// </summary>
    public const string TransactionBulkSizeInvalid = "A batch must hold 1 to 500 items / Một lô phải có từ 1 đến 500 phần tử";
    /// <summary>
    ///     (EN) The optional request header that makes a resend safe; also the key of its validation error.<br />
    ///     (VI) Header tùy chọn của request để gửi lại an toàn; cũng là key của lỗi kiểm dữ liệu của nó.
    /// </summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    /// <summary>
    ///     (EN) Longest accepted Idempotency-Key.<br />
    ///     (VI) Độ dài tối đa được nhận của Idempotency-Key.
    /// </summary>
    public const int MaxIdempotencyKeyLength = 200;
    /// <summary>
    ///     (EN) The Idempotency-Key header was sent empty, blank or longer than <see cref="MaxIdempotencyKeyLength" />.<br />
    ///     (VI) Header Idempotency-Key được gửi rỗng, chỉ có khoảng trắng hoặc dài hơn <see cref="MaxIdempotencyKeyLength" />.
    /// </summary>
    public const string IdempotencyKeyInvalid = "Idempotency-Key must hold 1 to 200 characters / Idempotency-Key phải dài từ 1 đến 200 ký tự";
    /// <summary>
    ///     (EN) The Idempotency-Key already belongs to another account or other content; nothing was written.<br />
    ///     (VI) Idempotency-Key đã thuộc về account khác hoặc nội dung khác; không ghi gì.
    /// </summary>
    public const string IdempotencyKeyReused = "The Idempotency-Key was already used for another request / Idempotency-Key đã được dùng cho một yêu cầu khác";
    /// <summary>
    ///     (EN) A text holds a NUL character, which the database cannot store; usually a file read in the wrong encoding.<br />
    ///     (VI) Chuỗi chứa ký tự NUL mà database không lưu được; thường do đọc file sai bảng mã.
    /// </summary>
    public const string TextContainsNul = "The text must not contain a NUL character / Chuỗi không được chứa ký tự NUL";
    /// <summary>
    ///     (EN) A row of a batch is null or not an object.<br />
    ///     (VI) Một dòng của lô là null hoặc không phải đối tượng.
    /// </summary>
    public const string TransactionBulkRowInvalid = "The row must be a transaction object / Dòng phải là một đối tượng giao dịch";
    /// <summary>
    ///     (EN) A value of a batch row could not be read; the text never repeats it.<br />
    ///     (VI) Không đọc được một giá trị của dòng trong lô; nội dung không lặp lại giá trị đó.
    /// </summary>
    public const string TransactionBulkValueUnreadable = "The value could not be read / Không đọc được giá trị";
    /// <summary>
    ///     (EN) A batch row names an account other than the one of the batch.<br />
    ///     (VI) Dòng của lô nêu account khác account của lô.
    /// </summary>
    public const string TransactionBulkRowAccountMismatch = "The row account must be the batch account / Account của dòng phải là account của lô";
    /// <summary>
    ///     (EN) A locked field or the deletion of a transaction linked to a debt payment was requested; the way out is to
    ///     cancel that payment.<br />
    ///     (VI) Yêu cầu đổi trường bị khóa hoặc xóa giao dịch gắn với một thanh toán khoản nợ; lối ra là hủy thanh toán đó.
    /// </summary>
    public const string DebtPaymentTransactionLocked = "This transaction is locked by a debt payment; cancel the payment on the debt to unlock it / Giao dịch này bị khóa bởi một thanh toán khoản nợ; hãy hủy thanh toán ở khoản nợ để mở khóa";
    /// <summary>
    ///     (EN) A locked field or the deletion of a transaction linked to a debt disbursement was requested; the way out is
    ///     to delete the debt.<br />
    ///     (VI) Yêu cầu đổi trường bị khóa hoặc xóa giao dịch gắn với giải ngân của khoản nợ; lối ra là xóa khoản nợ.
    /// </summary>
    public const string DebtDisbursementTransactionLocked = "This transaction is locked by a debt disbursement; delete the debt to unlock it / Giao dịch này bị khóa bởi giải ngân của khoản nợ; hãy xóa khoản nợ để mở khóa";
    /// <summary>
    ///     (EN) A locked field or the deletion of a transaction that a closed debt keeps forever was requested; no undo is
    ///     offered.<br />
    ///     (VI) Yêu cầu đổi trường bị khóa hoặc xóa giao dịch mà khoản nợ đã đóng giữ vĩnh viễn; không gợi ý hoàn tác.
    /// </summary>
    public const string DebtTransactionPermanentlyLocked = "This transaction is permanently locked because it belongs to a closed debt / Giao dịch này bị khóa vĩnh viễn vì thuộc một khoản nợ đã đóng";
    /// <summary>
    ///     (EN) An edit or command was sent to an expected period that belongs to a debt.<br />
    ///     (VI) Yêu cầu sửa hoặc lệnh được gửi tới kỳ dự kiến thuộc khoản nợ.
    /// </summary>
    public const string DebtInstallmentManagedByDebt = "This period belongs to a debt; handle it on that debt / Kỳ này thuộc một khoản nợ; hãy xử lý kỳ ở khoản nợ đó";
    /// <summary>
    ///     (EN) Link-existing confirmation selected an actual transaction that already holds a debt link.<br />
    ///     (VI) Xác nhận liên kết giao dịch có sẵn chọn giao dịch thực đang giữ liên kết nợ.
    /// </summary>
    public const string DebtLinkedTransactionCannotConfirm = "A transaction linked to a debt cannot confirm an expected transaction / Giao dịch đang gắn với khoản nợ không dùng để xác nhận giao dịch dự kiến được";
    /// <summary>
    ///     (EN) A stale original concurrency token rejected a transaction write; the caller should reload the transaction.<br />
    ///     (VI) Token đồng thời gốc đã cũ khiến thao tác ghi giao dịch bị từ chối; caller cần tải lại giao dịch.
    /// </summary>
    public const string TransactionChanged = "The transaction changed while being processed; reload it and try again / Giao dịch đã thay đổi trong lúc xử lý; hãy tải lại rồi thử lại";
    /// <summary>
    ///     (EN) Largest number of installments of one debt schedule.<br />
    ///     (VI) Số kỳ tối đa của một lịch trả nợ.
    /// </summary>
    public const int MaxDebtInstallments = 2400;
    /// <summary>
    ///     (EN) Maximum length of a debt name or counterparty, matching their columns.<br />
    ///     (VI) Độ dài tối đa của tên khoản nợ hoặc đối tác, khớp cột lưu trữ.
    /// </summary>
    public const int MaxDebtLabelLength = 200;
    /// <summary>
    ///     (EN) The payment reference is held by another debt or another link.<br />
    ///     (VI) Tham chiếu thanh toán đang do khoản nợ khác hoặc liên kết khác giữ.
    /// </summary>
    public const string DebtPaymentNotFound = "The payment was not found on this debt / Không tìm thấy thanh toán ở khoản nợ này";
    /// <summary>
    ///     (EN) The debt has no disbursement, or its reference is held by another debt.<br />
    ///     (VI) Khoản nợ không có giải ngân, hoặc tham chiếu của nó đang do khoản nợ khác giữ.
    /// </summary>
    public const string DebtDisbursementNotFound = "The disbursement was not found on this debt / Không tìm thấy giải ngân ở khoản nợ này";
    /// <summary>
    ///     (EN) The installment is missing, deleted, foreign or belongs to another debt.<br />
    ///     (VI) Kỳ không tồn tại, đã xóa, khác owner hoặc thuộc khoản nợ khác.
    /// </summary>
    public const string DebtInstallmentNotFound = "The installment was not found on this debt / Không tìm thấy kỳ ở khoản nợ này";
    /// <summary>
    ///     (EN) A payment or an adjustment targeted an installment that is no longer pending.<br />
    ///     (VI) Thanh toán hoặc chỉnh kỳ nhắm tới kỳ không còn đang chờ.
    /// </summary>
    public const string DebtInstallmentNotPending = "Only a pending installment can be paid or adjusted / Chỉ ghi nhận hoặc chỉnh được kỳ đang chờ";
    /// <summary>
    ///     (EN) The installment runs the other way than the payment.<br />
    ///     (VI) Kỳ ngược chiều với thanh toán.
    /// </summary>
    public const string DebtInstallmentDirectionMismatch = "The installment does not match the direction of the debt / Kỳ không đúng chiều của khoản nợ";
    /// <summary>
    ///     (EN) A debt transaction needs an owned account whose currency is VND.<br />
    ///     (VI) Giao dịch nợ cần tài khoản cùng owner có tiền tệ VND.
    /// </summary>
    public const string DebtAccountNotVnd = "Debt transactions need a VND account / Giao dịch khoản nợ cần tài khoản VND";
    /// <summary>
    ///     (EN) An existing transaction is not a pure expense or income on the side the debt needs.<br />
    ///     (VI) Giao dịch có sẵn không phải giao dịch chi hoặc thu thuần ở phía khoản nợ cần.
    /// </summary>
    public const string DebtTransactionDirectionMismatch = "The transaction does not match the direction of the debt / Giao dịch không đúng chiều của khoản nợ";
    /// <summary>
    ///     (EN) An existing transaction's amount differs from the requested total.<br />
    ///     (VI) Số tiền của giao dịch có sẵn khác tổng được yêu cầu.
    /// </summary>
    public const string DebtTransactionAmountMismatch = "The transaction amount differs from the requested total / Số tiền giao dịch khác tổng được yêu cầu";
    /// <summary>
    ///     (EN) An existing transaction already holds a debt link or confirms a period, tombstones included.<br />
    ///     (VI) Giao dịch có sẵn đã giữ liên kết nợ hoặc đã xác nhận một kỳ, kể cả kỳ đã xóa mềm.
    /// </summary>
    public const string DebtTransactionAlreadyLinked = "The transaction is already linked to a debt or an expected period / Giao dịch đã gắn với một khoản nợ hoặc một kỳ dự kiến";
    /// <summary>
    ///     (EN) The schedule version exists with another payload, or is not above the highest stored version.<br />
    ///     (VI) Version lịch đã có với nội dung khác, hoặc không lớn hơn version cao nhất đang lưu.
    /// </summary>
    public const string DebtScheduleVersionConflict = "The schedule version conflicts with the stored schedule / Version lịch xung đột với lịch đang lưu";
    /// <summary>
    ///     (EN) A stale concurrency token rejected a debt write; nothing was saved.<br />
    ///     (VI) Token đồng thời đã cũ khiến thao tác ghi của khoản nợ bị từ chối; không có gì được lưu.
    /// </summary>
    public const string DebtDataChanged = "The debt data changed while being processed; reload it and try again / Dữ liệu khoản nợ đã thay đổi trong lúc xử lý; hãy tải lại rồi thử lại";
    /// <summary>
    ///     (EN) The mode is not one the operation supports.<br />
    ///     (VI) Mode không thuộc tập mà thao tác hỗ trợ.
    /// </summary>
    public const string DebtModeInvalid = "The mode is not supported / Mode không được hỗ trợ";
    /// <summary>
    ///     (EN) The debt direction is neither borrow nor lend.<br />
    ///     (VI) Chiều khoản nợ không phải borrow hay lend.
    /// </summary>
    public const string DebtDirectionInvalid = "The direction must be borrow or lend / Chiều phải là borrow hoặc lend";
    /// <summary>
    ///     (EN) A required or supplied calendar date is not an existing day written as yyyy-MM-dd, or the first due date is the
    ///     minimum day.<br />
    ///     (VI) Ngày bắt buộc hoặc được gửi không phải ngày có thật viết dạng yyyy-MM-dd, hoặc ngày hạn kỳ đầu là ngày nhỏ
    ///     nhất.
    /// </summary>
    public const string DebtDateInvalid = "The date must be a valid yyyy-MM-dd day / Ngày phải là ngày hợp lệ dạng yyyy-MM-dd";
    /// <summary>
    ///     (EN) A principal or interest part is negative.<br />
    ///     (VI) Phần gốc hoặc lãi âm.
    /// </summary>
    public const string DebtPartMustNotBeNegative = "Principal and interest must not be negative / Gốc và lãi không được âm";
    /// <summary>
    ///     (EN) Principal and interest leave no positive total.<br />
    ///     (VI) Gốc và lãi không tạo thành tổng dương.
    /// </summary>
    public const string DebtTotalMustBePositive = "Principal plus interest must be positive / Gốc cộng lãi phải lớn hơn 0";
    /// <summary>
    ///     (EN) A disbursement amount is zero or negative.<br />
    ///     (VI) Số tiền giải ngân bằng 0 hoặc âm.
    /// </summary>
    public const string DebtAmountMustBePositive = "The amount must be positive / Số tiền phải lớn hơn 0";
    /// <summary>
    ///     (EN) An amount carries more than two decimals and is rejected instead of rounded.<br />
    ///     (VI) Số tiền có hơn hai chữ số thập phân và bị từ chối thay vì làm tròn.
    /// </summary>
    public const string DebtAmountScaleExceeded = "An amount must have at most two decimals / Số tiền có tối đa hai chữ số thập phân";
    /// <summary>
    ///     (EN) An installment identifier was sent empty.<br />
    ///     (VI) ID kỳ được gửi rỗng.
    /// </summary>
    public const string DebtInstallmentIdMustNotBeEmpty = "Installment ID must not be empty / ID kỳ không được rỗng";
    /// <summary>
    ///     (EN) An amount counted in the initial balance named an installment.<br />
    ///     (VI) Khoản đã tính trong dư nợ ban đầu lại nêu một kỳ.
    /// </summary>
    public const string DebtCountedAmountHasNoInstallment = "An amount counted in the initial balance cannot be tied to an installment / Khoản đã tính trong dư nợ ban đầu không gắn với kỳ được";
    /// <summary>
    ///     (EN) The schedule has no installment list, or one of its items is null.<br />
    ///     (VI) Lịch không có danh sách kỳ, hoặc có phần tử null.
    /// </summary>
    public const string DebtScheduleInstallmentsRequired = "The installment list is required / Phải có danh sách kỳ";
    /// <summary>
    ///     (EN) The schedule has more installments than <see cref="MaxDebtInstallments" />; none is written.<br />
    ///     (VI) Lịch có nhiều kỳ hơn <see cref="MaxDebtInstallments" />; không kỳ nào được ghi.
    /// </summary>
    public const string DebtScheduleTooLong = "A schedule must not exceed 2400 installments / Một lịch không được vượt quá 2400 kỳ";
    /// <summary>
    ///     (EN) A label update has no debt name.<br />
    ///     (VI) Yêu cầu đổi nhãn không có tên khoản nợ.
    /// </summary>
    public const string DebtNameRequired = "The debt name is required / Phải có tên khoản nợ";
    /// <summary>
    ///     (EN) A debt name or counterparty exceeds <see cref="MaxDebtLabelLength" /> characters.<br />
    ///     (VI) Tên khoản nợ hoặc đối tác vượt <see cref="MaxDebtLabelLength" /> ký tự.
    /// </summary>
    public const string DebtLabelTooLong = "The debt name and counterparty must not exceed 200 characters / Tên khoản nợ và đối tác không được vượt quá 200 ký tự";
    /// <summary>
    ///     (EN) A transaction write falls before the account's InitDate; the placeholder is that date as yyyy-MM-dd.<br />
    ///     (VI) Ghi giao dịch trước InitDate của account; chỗ trống là ngày đó dạng yyyy-MM-dd.
    /// </summary>
    public const string TransactionBeforeInitDateFormat = "The transaction date is before the account start date {0} / Ngày giao dịch trước ngày khởi tạo {0} của tài khoản";
    /// <summary>
    ///     (EN) The account lock was not granted in time; nothing was written.<br />
    ///     (VI) Không lấy được khóa account kịp giờ; không ghi gì.
    /// </summary>
    public const string AccountBusy = "The account is busy with another change; try again / Tài khoản đang được thao tác khác ghi; hãy thử lại";
    /// <summary>
    ///     (EN) A record is missing, deleted or owned by someone else; the three are not told apart.<br />
    ///     (VI) Bản ghi không tồn tại, đã xóa hoặc của người khác; ba trường hợp không phân biệt.
    /// </summary>
    public const string RecordNotFound = "The record was not found / Không tìm thấy dữ liệu";
    /// <summary>
    ///     (EN) A balance recalculation was requested while recalculation is switched off.<br />
    ///     (VI) Yêu cầu tính lại số dư khi việc tính lại đang tắt.
    /// </summary>
    public const string BalanceRecalculationDisabled = "Balance recalculation is turned off / Việc tính lại số dư đang tắt";
    /// <summary>
    ///     (EN) A write would change the locked region; the placeholder is the date locked through, as yyyy-MM-dd.<br />
    ///     (VI) Thao tác ghi sẽ đổi đoạn đã khóa; chỗ trống là ngày đã khóa tới, dạng yyyy-MM-dd.
    /// </summary>
    public const string TransactionBalanceLockedFormat = "Transactions are locked through {0}; unlock them before changing this period / Giao dịch đã khóa tới ngày {0}; hãy mở khóa trước khi thay đổi đoạn này";
    /// <summary>
    ///     (EN) The start of a locked account or its deletion was requested; the placeholder is the date locked through, as
    ///     yyyy-MM-dd.<br />
    ///     (VI) Yêu cầu đổi điểm bắt đầu hoặc xóa account còn khóa; chỗ trống là ngày đã khóa tới, dạng yyyy-MM-dd.
    /// </summary>
    public const string AccountHasLockedTransactionsFormat = "The account has transactions locked through {0}; unlock all of them before changing its initial balance or start date, or deleting it / Tài khoản có giao dịch đã khóa tới ngày {0}; hãy mở khóa toàn bộ trước khi đổi số dư ban đầu, ngày khởi tạo hoặc xóa tài khoản";
    /// <summary>
    ///     (EN) A statement balance differs from the calculated balance in the region to lock; the placeholder is the date
    ///     of the first such transaction, as yyyy-MM-dd.<br />
    ///     (VI) Số dư sao kê lệch số dư trong đoạn cần khóa; chỗ trống là ngày của giao dịch lệch đầu tiên, dạng
    ///     yyyy-MM-dd.
    /// </summary>
    public const string BalanceLockMismatchFormat = "The statement balance of a transaction dated {0} differs from the calculated balance; fix it before locking / Giao dịch ngày {0} có số dư sao kê lệch số dư; hãy sửa trước khi khóa";
    /// <summary>
    ///     (EN) On a credit card, an available limit the bank reported differs from the calculated one in the region to
    ///     lock; the placeholder is the date of the first such transaction, as yyyy-MM-dd.<br />
    ///     (VI) Với thẻ tín dụng, số khả dụng ngân hàng báo lệch số tính được trong đoạn cần khóa; chỗ trống là ngày của
    ///     giao dịch lệch đầu tiên, dạng yyyy-MM-dd.
    /// </summary>
    public const string AvailableLimitLockMismatchFormat = "The available limit the bank reported for a transaction dated {0} differs from the calculated limit; fix it before locking / Giao dịch ngày {0} có hạn mức khả dụng ngân hàng báo lệch số tính được; hãy sửa trước khi khóa";
    /// <summary>
    ///     (EN) The recalculation of the region to lock is pending.<br />
    ///     (VI) Đoạn cần khóa đang chờ tính lại.
    /// </summary>
    public const string BalanceLockPending = "Balances in the period to lock are not yet recalculated; try again later / Số dư trong đoạn cần khóa chưa tính lại xong; hãy thử lại sau";
    /// <summary>
    ///     (EN) The recalculation of the region to lock has failed and runs again only on request.<br />
    ///     (VI) Việc tính lại đoạn cần khóa đã lỗi và chỉ chạy lại khi được yêu cầu.
    /// </summary>
    public const string BalanceLockRecalculationFailed = "The recalculation of balances in the period to lock has failed; request a recalculation before locking / Tính lại số dư trong đoạn cần khóa bị lỗi; hãy yêu cầu tính lại trước khi khóa";
    /// <summary>
    ///     (EN) A transaction in the region to lock has no balance; the placeholder is the date of the first one, as
    ///     yyyy-MM-dd.<br />
    ///     (VI) Có giao dịch trong đoạn cần khóa còn số dư trống; chỗ trống là ngày của giao dịch đầu tiên như vậy, dạng
    ///     yyyy-MM-dd.
    /// </summary>
    public const string BalanceLockMissingBalanceFormat = "The balance of a transaction dated {0} is not calculated yet; try again later / Giao dịch ngày {0} chưa có số dư; hãy thử lại sau";
    /// <summary>
    ///     (EN) A lock request has no version, or one that is not the version returned with a transaction.<br />
    ///     (VI) Yêu cầu khóa thiếu version, hoặc version không phải giá trị trả kèm giao dịch.
    /// </summary>
    public const string BalanceLockVersionRequired = "The version returned with the transaction is required / Phải gửi version được trả kèm giao dịch";
    /// <summary>
    ///     (EN) The target of a lock changed after the client read it.<br />
    ///     (VI) Giao dịch đích của thao tác khóa đã đổi sau khi client đọc.
    /// </summary>
    public const string BalanceLockTargetChanged = "The transaction to lock to has changed; reload it and try again / Giao dịch cần khóa tới đã thay đổi; hãy tải lại rồi thử lại";
    /// <summary>
    ///     (EN) The lock target is before the marker, or the new marker of an unlock is not a locked transaction.<br />
    ///     (VI) Đích khóa đứng trước mốc, hoặc mốc mới khi mở khóa không phải giao dịch đang khóa.
    /// </summary>
    public const string BalanceLockInvalidTarget = "Locking only moves forward, and unlocking can only move back to a locked transaction / Khóa chỉ tiến tới, và mở khóa chỉ lùi về một giao dịch đang khóa";
    /// <summary>
    ///     (EN) An unlock request sends data without the new marker in a form.<br />
    ///     (VI) Yêu cầu mở khóa có gửi dữ liệu nhưng form không có mốc mới.
    /// </summary>
    public const string BalanceUnlockTransactionRequired = "Send transactionId as a form field, or send nothing to unlock every transaction / Gửi transactionId dạng field của form, hoặc không gửi gì để mở mọi giao dịch";
}
