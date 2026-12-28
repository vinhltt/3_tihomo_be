using CoreFinance.Domain.Enums;
using Shared.EntityFramework.BaseEfModels;

namespace CoreFinance.Domain.Entities;

/// <summary>
///     Recalculation mark of an account, at most one per account; no row means its balances are up to date (EN)<br />
///     Dấu tính lại của một account, mỗi account tối đa một dòng; không có dòng nghĩa là số dư đã cập nhật (VI)
/// </summary>
public class AccountBalanceState : UserOwnedEntity<Guid>
{
    /// <summary>
    ///     Foreign key linking to account (EN)<br />
    ///     Khóa ngoại liên kết với tài khoản (VI)
    /// </summary>
    public Guid AccountId { get; set; }

    /// <summary>
    ///     State of the recalculation (EN)<br />
    ///     Trạng thái tính lại (VI)
    /// </summary>
    public BalanceRecalculationStatus Status { get; set; }

    /// <summary>
    ///     Earliest position to recalculate; null while pending means from the first transaction (EN)<br />
    ///     Vị trí sớm nhất cần tính; null khi đang chờ nghĩa là từ dòng đầu (VI)
    /// </summary>
    public DateTime? RecalculateFrom { get; set; }

    /// <summary>
    ///     Earliest time (UTC) the recalculation may run (EN)<br />
    ///     Thời điểm (UTC) sớm nhất được chạy tính lại (VI)
    /// </summary>
    public DateTime DueAt { get; set; }

    /// <summary>
    ///     Number of consecutive failures (EN)<br />
    ///     Số lần lỗi liên tiếp (VI)
    /// </summary>
    public int FailureCount { get; set; }
}
