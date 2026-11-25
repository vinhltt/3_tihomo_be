using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.Interfaces;

namespace PlanningInvestment.Application.DTOs.DebtSchedule;

/// <summary>
///     One installment: what is expected comes from CoreFinance, what was paid comes from its payment. (EN)<br />
///     Một kỳ: số dự kiến lấy từ CoreFinance, số thực tế lấy từ thanh toán của kỳ. (VI)
/// </summary>
/// <param name="Id">Installment id (EN)<br />Id kỳ (VI)</param>
/// <param name="ScheduleVersion">Schedule version (EN)<br />Phiên bản lịch (VI)</param>
/// <param name="InstallmentNo">Number in the schedule (EN)<br />Số thứ tự trong lịch (VI)</param>
/// <param name="DueDate">Due day in UTC+7 (EN)<br />Ngày hạn theo UTC+7 (VI)</param>
/// <param name="Principal">Expected principal (EN)<br />Gốc dự kiến (VI)</param>
/// <param name="Interest">Expected interest (EN)<br />Lãi dự kiến (VI)</param>
/// <param name="Amount">Expected total (EN)<br />Tổng dự kiến (VI)</param>
/// <param name="OriginalPrincipal">Principal before the first change (EN)<br />Gốc trước lần chỉnh đầu (VI)</param>
/// <param name="OriginalInterest">Interest before the first change (EN)<br />Lãi trước lần chỉnh đầu (VI)</param>
/// <param name="IsAdjusted">Whether it was changed by hand (EN)<br />Đã chỉnh tay hay chưa (VI)</param>
/// <param name="AdjustmentReason">Reason for the change (EN)<br />Lý do chỉnh (VI)</param>
/// <param name="Status">Pending, Confirmed, Cancelled or Completed (EN)<br />Pending, Confirmed, Cancelled hoặc Completed (VI)</param>
/// <param name="CancelledBySettlement">Whether settling cancelled it (EN)<br />Bị hủy do tất toán hay không (VI)</param>
/// <param name="Payment">Its live payment, or null (EN)<br />Thanh toán còn hiệu lực của kỳ, hoặc null (VI)</param>
public sealed record DebtInstallmentResponse(
    Guid Id,
    int ScheduleVersion,
    int InstallmentNo,
    DateOnly DueDate,
    decimal Principal,
    decimal Interest,
    decimal Amount,
    decimal? OriginalPrincipal,
    decimal? OriginalInterest,
    bool IsAdjusted,
    string? AdjustmentReason,
    string Status,
    bool CancelledBySettlement,
    DebtPaymentResponse? Payment)
{
    /// <summary>
    ///     Builds the answer for an installment of CoreFinance. (EN)<br />
    ///     Dựng câu trả lời cho kỳ của CoreFinance. (VI)
    /// </summary>
    public static DebtInstallmentResponse From(CoreFinanceInstallment installment, DebtPaymentResponse? payment = null) => new(
        installment.Id, installment.ScheduleVersion, installment.InstallmentNo, installment.DueDate, installment.Principal,
        installment.Interest, installment.Amount, installment.OriginalPrincipal, installment.OriginalInterest,
        installment.IsAdjusted, installment.AdjustmentReason, installment.Status, installment.CancelledBySettlement, payment);
}

/// <summary>
///     The installments a new schedule version created. (EN)<br />
///     Các kỳ mà một phiên bản lịch mới đã tạo. (VI)
/// </summary>
/// <param name="Version">Schedule version (EN)<br />Phiên bản lịch (VI)</param>
/// <param name="Installments">Installments (EN)<br />Các kỳ (VI)</param>
public sealed record DebtScheduleResponse(int Version, IReadOnlyList<DebtInstallmentResponse> Installments);

/// <summary>
///     What a recalculation starts from. (EN)<br />
///     Điểm xuất phát của việc tính lại. (VI)
/// </summary>
/// <param name="Version">Version to send back as expected version (EN)<br />Phiên bản để gửi lại làm phiên bản mong đợi (VI)</param>
/// <param name="Balance">Principal to spread over the installments (EN)<br />Phần gốc chia vào các kỳ (VI)</param>
/// <param name="PendingPrincipal">Principal waiting to be synced, already left out of the balance (EN)<br />Phần gốc chờ đồng bộ, đã trừ khỏi dư nợ này (VI)</param>
/// <param name="ReplacedCount">Pending installments that are replaced (EN)<br />Số kỳ chờ bị thay (VI)</param>
/// <param name="AdjustedCount">Replaced installments that were changed by hand (EN)<br />Số kỳ bị thay đã chỉnh tay (VI)</param>
/// <param name="InstallmentCount">Default number of installments, or null when the user has to enter it (EN)<br />Số kỳ mặc định, hoặc null khi người dùng phải nhập (VI)</param>
/// <param name="NextDueDate">Default day of the next installment, or null when there is none to go by (EN)<br />Ngày kỳ kế tiếp mặc định, hoặc null khi không có kỳ nào để dựa vào (VI)</param>
public sealed record DebtRecalculationPreviewResponse(
    int Version,
    decimal Balance,
    decimal PendingPrincipal,
    int ReplacedCount,
    int AdjustedCount,
    int? InstallmentCount,
    DateOnly? NextDueDate);
