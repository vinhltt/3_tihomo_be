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
public sealed class TransactionBeforeInitDateException(DateOnly initDate)
    : InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
        CoreFinanceMessages.TransactionBeforeInitDateFormat,
        initDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
