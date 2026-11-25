using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <summary>
///     Operations that change a debt. (EN)<br />
///     Các thao tác thay đổi khoản nợ. (VI)
/// </summary>
public enum DebtOperation
{
    /// <summary>
    ///     Insert a payment, new or linked. (EN)<br />
    ///     Thêm thanh toán, tạo mới hoặc liên kết. (VI)
    /// </summary>
    RecordPayment,

    /// <summary>
    ///     Take a recorded payment off the balance. (EN)<br />
    ///     Trừ thanh toán đã ghi vào dư nợ. (VI)
    /// </summary>
    ApplyPayment,

    /// <summary>
    ///     Confirm a payment that is already part of the initial balance. (EN)<br />
    ///     Xác nhận thanh toán đã tính trong dư nợ ban đầu. (VI)
    /// </summary>
    ApplyCountedPayment,

    /// <summary>
    ///     Start cancelling a payment. (EN)<br />
    ///     Bắt đầu hủy thanh toán. (VI)
    /// </summary>
    CancelPayment,

    /// <summary>
    ///     Finish cancelling a payment. (EN)<br />
    ///     Chốt hủy thanh toán. (VI)
    /// </summary>
    FinishCancellation,

    /// <summary>
    ///     Create or recalculate the schedule. (EN)<br />
    ///     Tạo lịch hoặc tính lại. (VI)
    /// </summary>
    WriteSchedule,

    /// <summary>
    ///     Adjust one installment. (EN)<br />
    ///     Chỉnh một kỳ. (VI)
    /// </summary>
    AdjustInstallment,

    /// <summary>
    ///     Edit descriptive fields. (EN)<br />
    ///     Sửa field mô tả. (VI)
    /// </summary>
    Edit,

    /// <summary>
    ///     Edit the original amount or the initial balance. (EN)<br />
    ///     Sửa số gốc hoặc dư nợ ban đầu. (VI)
    /// </summary>
    EditAmounts,

    /// <summary>
    ///     Close the debt. (EN)<br />
    ///     Đóng khoản. (VI)
    /// </summary>
    Close,

    /// <summary>
    ///     Delete the debt, or cancel it while it is provisioning. (EN)<br />
    ///     Xóa khoản, hoặc hủy khi khoản đang hoàn tất. (VI)
    /// </summary>
    Delete
}

/// <summary>
///     Which status and which pending operation allow an operation. Every write checks this while the debt row is
///     locked. (EN)<br />
///     Trạng thái và thao tác chờ nào cho phép một thao tác. Mọi thao tác ghi kiểm điều này khi đang khóa dòng khoản nợ. (VI)
/// </summary>
public static class DebtOperationRules
{
    /// <summary>
    ///     Age from which a CoreFinance call that was sent before can no longer arrive: its timeout plus a margin. (EN)<br />
    ///     Tuổi mà từ đó lời gọi CoreFinance đã gửi trước không còn đến được: timeout cộng biên. (VI)
    /// </summary>
    public static readonly TimeSpan LateCallWindow = TimeSpan.FromSeconds(60);

    private static readonly Dictionary<DebtOperation, (DebtPendingOperation Slot, DebtStatus[] Statuses)> Rules = new()
    {
        [DebtOperation.RecordPayment] = (DebtPendingOperation.None, [DebtStatus.Active]),
        [DebtOperation.ApplyPayment] = (DebtPendingOperation.None, [DebtStatus.Active]),
        [DebtOperation.ApplyCountedPayment] = (DebtPendingOperation.None, [DebtStatus.Active, DebtStatus.Settled]),
        [DebtOperation.CancelPayment] = (DebtPendingOperation.None, [DebtStatus.Active, DebtStatus.Settled]),
        [DebtOperation.FinishCancellation] = (DebtPendingOperation.Cancelling, [DebtStatus.Active, DebtStatus.Settled]),
        [DebtOperation.WriteSchedule] = (DebtPendingOperation.None, [DebtStatus.Active]),
        [DebtOperation.AdjustInstallment] = (DebtPendingOperation.None, [DebtStatus.Active]),
        [DebtOperation.Edit] = (DebtPendingOperation.None, [DebtStatus.Active, DebtStatus.Settled, DebtStatus.Closed]),
        [DebtOperation.EditAmounts] = (DebtPendingOperation.None, [DebtStatus.Active]),
        [DebtOperation.Close] = (DebtPendingOperation.None, [DebtStatus.Active, DebtStatus.Settled]),
        [DebtOperation.Delete] = (DebtPendingOperation.None, [DebtStatus.Active, DebtStatus.Closed, DebtStatus.Provisioning])
    };

    /// <summary>
    ///     Refuses the operation when the status does not allow it, or else when the pending operation does not. (EN)<br />
    ///     Từ chối thao tác khi trạng thái không cho phép, nếu không thì khi thao tác chờ không cho phép. (VI)
    /// </summary>
    public static void EnsureAllowed(Debt debt, DebtOperation operation)
    {
        var (slot, statuses) = Rules[operation];
        if (!statuses.Contains(debt.Status))
            throw DebtRuleException.InvalidState(
                "The status of the debt does not allow this operation / Trạng thái khoản nợ không cho phép thao tác này");
        if (debt.PendingOperation != slot) throw DebtRuleException.Busy();
    }

    /// <summary>
    ///     Refuses a cancellation while a CoreFinance call sent at <paramref name="createdAt" /> could still arrive. (EN)<br />
    ///     Từ chối hủy khi lời gọi CoreFinance gửi lúc <paramref name="createdAt" /> còn có thể đến. (VI)
    /// </summary>
    public static void EnsureOldEnoughToCancel(DateTime? createdAt, DateTime utcNow)
    {
        var remaining = createdAt + LateCallWindow - utcNow;
        if (remaining > TimeSpan.Zero) throw DebtRuleException.CancelTooEarly((int)Math.Ceiling(remaining.Value.TotalSeconds));
    }
}
