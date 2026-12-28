namespace CoreFinance.Domain.BaseRepositories.Systems;

/// <summary>
///     (EN) One due recalculation mark in the cross-owner catalogue.<br />
///     (VI) Một dấu tính lại đến hạn trong danh mục chéo owner.
/// </summary>
/// <param name="OwnerId">(EN) The owner of the account.<br />(VI) Owner của account.</param>
/// <param name="AccountId">(EN) The marked account.<br />(VI) Account được đánh dấu.</param>
/// <param name="DueAt">(EN) The due time of the mark.<br />(VI) Thời điểm đến hạn của dấu.</param>
public record DueBalanceRecalculation(Guid OwnerId, Guid AccountId, DateTime DueAt);

/// <summary>
///     (EN) Cross-owner catalogue only for the balance recalculation worker. Returns only owner IDs, account IDs and due
///     times and reads no financial fields; every financial read and write runs in the scope of one owner.<br />
///     (VI) Danh mục chéo owner chỉ dành cho worker tính lại số dư. Chỉ trả về ID owner, ID account và thời điểm đến hạn,
///     không đọc trường tài chính; mọi đọc, ghi số liệu tài chính chạy trong scope của một owner.
/// </summary>
public interface IBalanceRecalculationSystemRepository
{
    /// <summary>
    ///     (EN) Pending marks of every owner that are due, the earliest due first.<br />
    ///     (VI) Các dấu đang chờ đã đến hạn của mọi owner, đến hạn sớm nhất trước.
    /// </summary>
    /// <param name="now">(EN) The current time (UTC).<br />(VI) Thời điểm hiện tại (UTC).</param>
    IQueryable<DueBalanceRecalculation> GetDueRecalculations(DateTime now);
}
