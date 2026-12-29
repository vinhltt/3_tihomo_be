using System.Globalization;
using CoreFinance.Domain.Constants;

namespace CoreFinance.Application.Exceptions;

/// <summary>
///     (EN) A write would place a transaction before the InitDate of its account. Nothing was written; the message names
///     that date, so this is only thrown after the account is known to belong to the caller.<br />
///     (VI) Thao tác ghi sẽ đặt giao dịch trước InitDate của account. Không có gì được ghi; message nêu ngày đó, nên chỉ
///     được ném sau khi đã biết account thuộc về bên gọi.
/// </summary>
/// <param name="initDate">
///     (EN) The stored InitDate of the account.<br />
///     (VI) InitDate đang lưu của account.
/// </param>
/// <param name="rowIndexes">
///     (EN) The rows of a batch that are before InitDate, from 0; null for a single write.<br />
///     (VI) Các dòng của lô nằm trước InitDate, đánh số từ 0; null khi ghi một giao dịch.
/// </param>
public sealed class TransactionBeforeInitDateException(DateOnly initDate, IReadOnlyList<int>? rowIndexes = null)
    : InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
        CoreFinanceMessages.TransactionBeforeInitDateFormat,
        initDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
{
    /// <summary>
    ///     (EN) The indexes of the offending rows of a batch, or null for a single write.<br />
    ///     (VI) Chỉ số các dòng vi phạm của lô, hoặc null khi ghi một giao dịch.
    /// </summary>
    public IReadOnlyList<int>? RowIndexes { get; } = rowIndexes;
}
