using System.Globalization;

namespace CoreFinance.Application.DTOs.DebtIntegration;

/// <summary>
///     (EN) Fixed strings of the internal debt contract and its calendar-day format.<br />
///     (VI) Các chuỗi cố định của hợp đồng nợ nội bộ và định dạng ngày lịch của nó.
/// </summary>
public static class DebtIntegrationValues
{
    /// <summary>
    ///     (EN) Mode that creates a new transaction.<br />
    ///     (VI) Mode tạo giao dịch mới.
    /// </summary>
    public const string ModeCreate = "create";
    /// <summary>
    ///     (EN) Mode that links a transaction the user already has.<br />
    ///     (VI) Mode liên kết giao dịch người dùng đã có.
    /// </summary>
    public const string ModeLink = "link";
    /// <summary>
    ///     (EN) Mode that links a transaction whose amount the initial balance already reflects.<br />
    ///     (VI) Mode liên kết giao dịch có số tiền đã tính trong dư nợ ban đầu.
    /// </summary>
    public const string ModeCountedInInitialBalance = "countedInInitialBalance";
    /// <summary>
    ///     (EN) The owner borrowed: payments spend, the disbursement receives.<br />
    ///     (VI) Owner đi vay: thanh toán là chi, giải ngân là thu.
    /// </summary>
    public const string DirectionBorrow = "borrow";
    /// <summary>
    ///     (EN) The owner lent: payments receive, the disbursement spends.<br />
    ///     (VI) Owner cho vay: thanh toán là thu, giải ngân là chi.
    /// </summary>
    public const string DirectionLend = "lend";
    /// <summary>
    ///     (EN) The system created the disbursement transaction for this debt.<br />
    ///     (VI) Hệ thống tạo giao dịch giải ngân cho chính khoản nợ này.
    /// </summary>
    public const string OriginCreated = "created";
    /// <summary>
    ///     (EN) The disbursement is a transaction the user already had.<br />
    ///     (VI) Giải ngân là giao dịch người dùng đã có sẵn.
    /// </summary>
    public const string OriginLinked = "linked";
    /// <summary>
    ///     (EN) Category of debt installments and category summary of created debt transactions.<br />
    ///     (VI) Danh mục của kỳ nợ và tóm tắt danh mục của giao dịch nợ được tạo.
    /// </summary>
    public const string Category = "Debt";

    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    ///     (EN) Reads a UTC+7 calendar day as the midnight value stored in the database.<br />
    ///     (VI) Đọc một ngày lịch UTC+7 thành giá trị nửa đêm lưu trong cơ sở dữ liệu.
    /// </summary>
    /// <param name="value">(EN) The text sent by the caller.<br />(VI) Chuỗi do caller gửi.</param>
    /// <param name="date">(EN) Midnight of the day when the text is valid.<br />(VI) Nửa đêm của ngày khi chuỗi hợp lệ.</param>
    /// <returns>(EN) Whether the text is an existing yyyy-MM-dd day.<br />(VI) Chuỗi có phải ngày có thật dạng yyyy-MM-dd hay không.</returns>
    public static bool TryParseDate(string? value, out DateTime date) =>
        DateTime.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>
    ///     (EN) Writes the calendar day of a stored UTC+7 wall-clock value.<br />
    ///     (VI) Ghi ngày lịch của một giá trị giờ treo tường UTC+7 đang lưu.
    /// </summary>
    /// <param name="date">(EN) The stored value.<br />(VI) Giá trị đang lưu.</param>
    /// <returns>(EN) The day as yyyy-MM-dd.<br />(VI) Ngày dạng yyyy-MM-dd.</returns>
    public static string FormatDate(DateTime date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}

/// <summary>
///     (EN) Records one debt payment by creating a transaction or linking an existing one.<br />
///     (VI) Ghi nhận một thanh toán nợ bằng cách tạo giao dịch hoặc liên kết giao dịch có sẵn.
/// </summary>
public sealed class DebtPaymentRecordRequest
{
    /// <summary>
    ///     (EN) create, link or countedInInitialBalance.<br />
    ///     (VI) create, link hoặc countedInInitialBalance.
    /// </summary>
    public string? Mode { get; set; }

    /// <summary>
    ///     (EN) borrow or lend.<br />
    ///     (VI) borrow hoặc lend.
    /// </summary>
    public string? Direction { get; set; }

    /// <summary>
    ///     (EN) Principal part of the payment.<br />
    ///     (VI) Phần gốc của thanh toán.
    /// </summary>
    public decimal Principal { get; set; }

    /// <summary>
    ///     (EN) Interest part of the payment.<br />
    ///     (VI) Phần lãi của thanh toán.
    /// </summary>
    public decimal Interest { get; set; }

    /// <summary>
    ///     (EN) Owned VND account of the new transaction; required by create.<br />
    ///     (VI) Tài khoản VND cùng owner của giao dịch mới; bắt buộc với create.
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     (EN) UTC+7 calendar day (yyyy-MM-dd) of the new transaction; required by create.<br />
    ///     (VI) Ngày lịch UTC+7 (yyyy-MM-dd) của giao dịch mới; bắt buộc với create.
    /// </summary>
    public string? PaymentDate { get; set; }

    /// <summary>
    ///     (EN) Existing transaction; required by link and countedInInitialBalance.<br />
    ///     (VI) Giao dịch có sẵn; bắt buộc với link và countedInInitialBalance.
    /// </summary>
    public Guid? TransactionId { get; set; }

    /// <summary>
    ///     (EN) Pending installment this payment confirms; not allowed with countedInInitialBalance.<br />
    ///     (VI) Kỳ đang chờ được thanh toán này xác nhận; không dùng với countedInInitialBalance.
    /// </summary>
    public Guid? InstallmentId { get; set; }

    /// <summary>
    ///     (EN) Debt name, used as the description of the new transaction.<br />
    ///     (VI) Tên khoản nợ, dùng làm mô tả của giao dịch mới.
    /// </summary>
    public string? DebtName { get; set; }
}

/// <summary>
///     (EN) Records the disbursement of a debt by creating a transaction or linking an existing one.<br />
///     (VI) Ghi nhận giải ngân của khoản nợ bằng cách tạo giao dịch hoặc liên kết giao dịch có sẵn.
/// </summary>
public sealed class DebtDisbursementRequest
{
    /// <summary>
    ///     (EN) create or link.<br />
    ///     (VI) create hoặc link.
    /// </summary>
    public string? Mode { get; set; }

    /// <summary>
    ///     (EN) borrow or lend; the disbursement runs the other way than a payment.<br />
    ///     (VI) borrow hoặc lend; giải ngân ngược chiều với thanh toán.
    /// </summary>
    public string? Direction { get; set; }

    /// <summary>
    ///     (EN) Disbursed amount.<br />
    ///     (VI) Số tiền giải ngân.
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>
    ///     (EN) Owned VND account of the new transaction; required by create.<br />
    ///     (VI) Tài khoản VND cùng owner của giao dịch mới; bắt buộc với create.
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    ///     (EN) UTC+7 calendar day (yyyy-MM-dd) of the new transaction; required by create.<br />
    ///     (VI) Ngày lịch UTC+7 (yyyy-MM-dd) của giao dịch mới; bắt buộc với create.
    /// </summary>
    public string? Date { get; set; }

    /// <summary>
    ///     (EN) Existing transaction; required by link.<br />
    ///     (VI) Giao dịch có sẵn; bắt buộc với link.
    /// </summary>
    public Guid? TransactionId { get; set; }

    /// <summary>
    ///     (EN) Debt name, used as the description of the new transaction.<br />
    ///     (VI) Tên khoản nợ, dùng làm mô tả của giao dịch mới.
    /// </summary>
    public string? DebtName { get; set; }
}

/// <summary>
///     (EN) Creates or replaces the pending installments of a debt; an empty list only removes them.<br />
///     (VI) Tạo hoặc thay các kỳ đang chờ của khoản nợ; danh sách rỗng chỉ gỡ chúng.
/// </summary>
public sealed class DebtScheduleRequest
{
    /// <summary>
    ///     (EN) borrow or lend.<br />
    ///     (VI) borrow hoặc lend.
    /// </summary>
    public string? Direction { get; set; }

    /// <summary>
    ///     (EN) UTC+7 calendar day (yyyy-MM-dd) of the first installment and anchor of the monthly due dates; required when
    ///     there are installments.<br />
    ///     (VI) Ngày lịch UTC+7 (yyyy-MM-dd) của kỳ đầu và là mốc neo ngày hạn hằng tháng; bắt buộc khi có kỳ.
    /// </summary>
    public string? FirstDueDate { get; set; }

    /// <summary>
    ///     (EN) Debt name shown with each installment.<br />
    ///     (VI) Tên khoản nợ hiện cùng mỗi kỳ.
    /// </summary>
    public string? DebtName { get; set; }

    /// <summary>
    ///     (EN) Counterparty shown with each installment.<br />
    ///     (VI) Đối tác hiện cùng mỗi kỳ.
    /// </summary>
    public string? DebtCounterparty { get; set; }

    /// <summary>
    ///     (EN) Installments in due order; must be present, may be empty.<br />
    ///     (VI) Các kỳ theo thứ tự hạn; phải có, được phép rỗng.
    /// </summary>
    public List<DebtScheduleInstallmentRequest>? Installments { get; set; }
}

/// <summary>
///     (EN) Planned parts of one installment of a schedule.<br />
///     (VI) Các phần dự kiến của một kỳ trong lịch.
/// </summary>
public sealed class DebtScheduleInstallmentRequest
{
    /// <summary>
    ///     (EN) Principal part.<br />
    ///     (VI) Phần gốc.
    /// </summary>
    public decimal Principal { get; set; }

    /// <summary>
    ///     (EN) Interest part.<br />
    ///     (VI) Phần lãi.
    /// </summary>
    public decimal Interest { get; set; }
}

/// <summary>
///     (EN) Adjusts the parts of one pending installment with a reason.<br />
///     (VI) Chỉnh các phần của một kỳ đang chờ kèm lý do.
/// </summary>
public sealed class DebtInstallmentAdjustRequest
{
    /// <summary>
    ///     (EN) New principal part.<br />
    ///     (VI) Phần gốc mới.
    /// </summary>
    public decimal Principal { get; set; }

    /// <summary>
    ///     (EN) New interest part.<br />
    ///     (VI) Phần lãi mới.
    /// </summary>
    public decimal Interest { get; set; }

    /// <summary>
    ///     (EN) Required reason of at most 500 characters.<br />
    ///     (VI) Lý do bắt buộc, tối đa 500 ký tự.
    /// </summary>
    public string? Reason { get; set; }
}

/// <summary>
///     (EN) New labels of the installments a debt can still use.<br />
///     (VI) Nhãn mới cho các kỳ mà khoản nợ còn dùng được.
/// </summary>
public sealed class DebtLabelsRequest
{
    /// <summary>
    ///     (EN) Required debt name.<br />
    ///     (VI) Tên khoản nợ bắt buộc.
    /// </summary>
    public string? DebtName { get; set; }

    /// <summary>
    ///     (EN) Optional counterparty; null clears it.<br />
    ///     (VI) Đối tác tùy chọn; null sẽ xóa giá trị.
    /// </summary>
    public string? DebtCounterparty { get; set; }
}
