using PlanningInvestment.Application.DTOs.DebtSchedule;

namespace PlanningInvestment.Application.Interfaces;

/// <summary>
///     The installment schedule of a debt: calculated here, where the rate and the balance are, and stored in CoreFinance.
///     (EN)<br />
///     Lịch trả góp của khoản nợ: tính ở đây, nơi có lãi suất và dư nợ, và lưu ở CoreFinance. (VI)
/// </summary>
public interface IDebtScheduleService
{
    /// <summary>
    ///     Creates the schedule of a debt that has none. (EN)<br />
    ///     Tạo lịch cho khoản chưa có lịch. (VI)
    /// </summary>
    Task<DebtScheduleResponse> CreateAsync(Guid debtId, DebtScheduleCreateRequest request);

    /// <summary>
    ///     Tells what a recalculation replaces and which values it would start with. (EN)<br />
    ///     Cho biết việc tính lại sẽ thay gì và bắt đầu với giá trị nào. (VI)
    /// </summary>
    Task<DebtRecalculationPreviewResponse> PreviewRecalculationAsync(Guid debtId);

    /// <summary>
    ///     Replaces every installment that is not processed yet. (EN)<br />
    ///     Thay mọi kỳ chưa xử lý. (VI)
    /// </summary>
    Task<DebtScheduleResponse> RecalculateAsync(Guid debtId, DebtScheduleRecalculateRequest request);

    /// <summary>
    ///     Gets the installments with their payments. (EN)<br />
    ///     Lấy các kỳ kèm thanh toán của chúng. (VI)
    /// </summary>
    Task<IReadOnlyList<DebtInstallmentResponse>> GetInstallmentsAsync(Guid debtId);

    /// <summary>
    ///     Changes one pending installment; the others stay as they are. (EN)<br />
    ///     Chỉnh một kỳ chờ; các kỳ khác giữ nguyên. (VI)
    /// </summary>
    Task<DebtInstallmentResponse> AdjustAsync(Guid debtId, Guid installmentId, DebtInstallmentAdjustRequest request);

    /// <summary>
    ///     Sends the stored schedule again and finishes it; does nothing when there is none. (EN)<br />
    ///     Gửi lại lịch đã lưu và chốt; không làm gì khi không có. (VI)
    /// </summary>
    Task FinishAsync(Guid debtId);
}
