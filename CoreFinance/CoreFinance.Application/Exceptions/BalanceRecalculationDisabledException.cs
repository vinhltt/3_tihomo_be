using CoreFinance.Domain.Constants;

namespace CoreFinance.Application.Exceptions;

/// <summary>
///     (EN) A recalculation was requested while recalculation is switched off. No mark was changed.<br />
///     (VI) Yêu cầu tính lại khi việc tính lại đang tắt. Không dấu nào bị đổi.
/// </summary>
public sealed class BalanceRecalculationDisabledException()
    : InvalidOperationException(CoreFinanceMessages.BalanceRecalculationDisabled);
