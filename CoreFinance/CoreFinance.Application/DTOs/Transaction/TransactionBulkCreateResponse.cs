namespace CoreFinance.Application.DTOs.Transaction;

/// <summary>
///     (EN) The result of a created batch of transactions.<br />
///     (VI) Kết quả của một lô giao dịch đã tạo.
/// </summary>
public class TransactionBulkCreateResponse
{
    /// <summary>
    ///     (EN) The ids of the created transactions, in the order of the rows.<br />
    ///     (VI) Id của các giao dịch đã tạo, theo đúng thứ tự dòng.
    /// </summary>
    public List<Guid> Ids { get; set; } = [];
}
