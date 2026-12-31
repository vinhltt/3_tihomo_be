namespace CoreFinance.Api.Consumers;

/// <summary>
///     (EN) Why an import batch was not written. It is the only error of an import that leaves the consumer: the broker
///     copies message and stack into the headers of the error queue, so it holds a code and row positions, never an
///     inner exception or row content.<br />
///     (VI) Vì sao một lô import không được ghi. Đây là lỗi import duy nhất ra khỏi consumer: broker chép message và
///     stack vào header của hàng lỗi, nên nó chỉ giữ mã và vị trí dòng, không có inner exception hay nội dung dòng.
/// </summary>
/// <param name="code">
///     (EN) The error code, from CoreFinanceErrorCodes.<br />
///     (VI) Mã lỗi, lấy từ CoreFinanceErrorCodes.
/// </param>
/// <param name="rowIndexes">
///     (EN) The positions of the failed rows, from 0; empty when the error is not about rows.<br />
///     (VI) Vị trí các dòng lỗi, tính từ 0; rỗng khi lỗi không thuộc về dòng.
/// </param>
/// <param name="isTransient">
///     (EN) Whether the same message can succeed when it is tried again.<br />
///     (VI) Cùng message đó có thể thành công khi thử lại hay không.
/// </param>
public sealed class ImportBatchException(string code, IReadOnlyList<int> rowIndexes, bool isTransient)
    : Exception(rowIndexes.Count == 0 ? code : $"{code} rows [{string.Join(", ", rowIndexes)}]")
{
    /// <summary>
    ///     (EN) The error code.<br />
    ///     (VI) Mã lỗi.
    /// </summary>
    public string Code { get; } = code;

    /// <summary>
    ///     (EN) The positions of the failed rows, from 0.<br />
    ///     (VI) Vị trí các dòng lỗi, tính từ 0.
    /// </summary>
    public IReadOnlyList<int> RowIndexes { get; } = rowIndexes;

    /// <summary>
    ///     (EN) Whether the message is worth trying again.<br />
    ///     (VI) Message có đáng thử lại hay không.
    /// </summary>
    public bool IsTransient { get; } = isTransient;

    /// <summary>
    ///     (EN) The type names of the original error, for the log only and not part of the message; null when the message
    ///     was refused without one.<br />
    ///     (VI) Tên kiểu của lỗi gốc, chỉ để ghi log và không nằm trong message; null khi message bị từ chối mà không có
    ///     lỗi gốc.
    /// </summary>
    public string? ErrorType { get; init; }
}
