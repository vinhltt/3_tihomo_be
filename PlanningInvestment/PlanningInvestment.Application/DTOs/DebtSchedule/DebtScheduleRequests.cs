using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.DTOs.DebtSchedule;

/// <summary>
///     Creates the schedule of a debt that has none. (EN)<br />
///     Tạo lịch cho khoản nợ chưa có lịch. (VI)
/// </summary>
public sealed class DebtScheduleCreateRequest
{
    /// <summary>
    ///     How the installments are calculated (EN)<br />
    ///     Cách tính các kỳ (VI)
    /// </summary>
    public DebtScheduleMethod? Method { get; set; }

    /// <summary>
    ///     Calendar day of the first installment in UTC+7; the later ones keep its day of the month (EN)<br />
    ///     Ngày kỳ đầu theo lịch UTC+7; các kỳ sau giữ ngày trong tháng của nó (VI)
    /// </summary>
    public DateOnly? FirstDueDate { get; set; }

    /// <summary>
    ///     Number of monthly installments (EN)<br />
    ///     Số kỳ hằng tháng (VI)
    /// </summary>
    public int? InstallmentCount { get; set; }
}

/// <summary>
///     Replaces every installment that is not processed yet. (EN)<br />
///     Thay mọi kỳ chưa xử lý. (VI)
/// </summary>
public sealed class DebtScheduleRecalculateRequest
{
    /// <summary>
    ///     Number of installments left; not used when nothing is left to pay (EN)<br />
    ///     Số kỳ còn lại; không dùng khi không còn gì để trả (VI)
    /// </summary>
    public int? InstallmentCount { get; set; }

    /// <summary>
    ///     Calendar day of the next installment in UTC+7; not used when nothing is left to pay (EN)<br />
    ///     Ngày kỳ kế tiếp theo lịch UTC+7; không dùng khi không còn gì để trả (VI)
    /// </summary>
    public DateOnly? NextDueDate { get; set; }

    /// <summary>
    ///     Schedule version the caller saw in the preview (EN)<br />
    ///     Phiên bản lịch nơi gọi đã thấy ở bước xem trước (VI)
    /// </summary>
    public int? ExpectedVersion { get; set; }
}

/// <summary>
///     Changes one pending installment. (EN)<br />
///     Chỉnh một kỳ chờ xử lý. (VI)
/// </summary>
public sealed class DebtInstallmentAdjustRequest
{
    /// <summary>
    ///     Principal part (EN)<br />
    ///     Phần gốc (VI)
    /// </summary>
    public decimal? Principal { get; set; }

    /// <summary>
    ///     Interest part (EN)<br />
    ///     Phần lãi (VI)
    /// </summary>
    public decimal? Interest { get; set; }

    /// <summary>
    ///     Reason for the change (EN)<br />
    ///     Lý do chỉnh (VI)
    /// </summary>
    public string? Reason { get; set; }
}
