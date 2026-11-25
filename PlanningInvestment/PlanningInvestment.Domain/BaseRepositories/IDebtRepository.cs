using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Domain.BaseRepositories;

/// <summary>
///     Owner-scoped repository for debts and the balance side of their payments. (EN)<br />
///     Repository theo chủ sở hữu cho khoản nợ và phần dư nợ của các thanh toán. (VI)
/// </summary>
public interface IDebtRepository : IBaseRepository<Debt, Guid>
{
    /// <summary>
    ///     Locks the debt row until the open transaction ends and returns its current values. (EN)<br />
    ///     Khóa dòng khoản nợ tới khi transaction đang mở kết thúc và trả giá trị hiện tại. (VI)
    /// </summary>
    Task<Debt?> GetForUpdateAsync(Guid debtId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Runs the action on the locked debt row, null when the owner has no such debt, then saves and commits. An
    ///     exception rolls everything back. (EN)<br />
    ///     Chạy action trên dòng khoản nợ đã khóa, null khi chủ sở hữu không có khoản đó, rồi lưu và commit. Exception thì
    ///     rollback tất cả. (VI)
    /// </summary>
    Task<TResult> ExecuteLockedAsync<TResult>(Guid debtId, Func<Debt?, Task<TResult>> action);

    /// <inheritdoc cref="ExecuteLockedAsync{TResult}" />
    Task ExecuteLockedAsync(Guid debtId, Func<Debt?, Task> action);

    /// <summary>
    ///     Moves a pending payment to <paramref name="target" /> once, and takes its principal off the balance when the
    ///     target is <see cref="DebtPaymentStatus.Applied" />. Returns false when the payment is no longer pending or the
    ///     balance is too small; the caller must then roll back. (EN)<br />
    ///     Chuyển thanh toán đang chờ sang <paramref name="target" /> đúng một lần, và trừ gốc vào dư nợ khi đích là
    ///     <see cref="DebtPaymentStatus.Applied" />. Trả false khi thanh toán không còn chờ hoặc dư nợ không đủ; khi đó
    ///     caller phải rollback. (VI)
    /// </summary>
    Task<bool> TryApplyPaymentAsync(Guid debtId, Guid paymentId, DebtPaymentStatus target, Guid transactionId,
        DateOnly paymentDate, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sums the principal of pending payments that will reduce the balance. (EN)<br />
    ///     Tính tổng gốc của các thanh toán đang chờ sẽ trừ vào dư nợ. (VI)
    /// </summary>
    Task<decimal> GetPendingPrincipalAsync(Guid debtId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Sums the principal of the live payments that are counted in the initial balance. (EN)<br />
    ///     Tính tổng gốc của các thanh toán còn hiệu lực đã tính trong dư nợ ban đầu. (VI)
    /// </summary>
    Task<decimal> GetCountedPrincipalAsync(Guid debtId);

    /// <summary>
    ///     Reads a payment of the debt with a row lock. The debt row is locked before, in every flow. (EN)<br />
    ///     Đọc thanh toán của khoản kèm khóa dòng. Ở mọi luồng, dòng khoản nợ được khóa trước. (VI)
    /// </summary>
    Task<DebtPayment?> GetPaymentForUpdateAsync(Guid debtId, Guid paymentId);
}
