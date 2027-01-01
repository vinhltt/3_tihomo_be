namespace CoreFinance.Contracts.Messages;

/// <summary>
/// Message received when transaction data is uploaded from Excel (EN)<br/>
/// Message nhận được khi transaction data được upload từ Excel (VI)
/// </summary>
public class UploadTransactionDataMessage
{
    /// <summary>
    /// Correlation ID để tracking request (EN)<br/>
    /// Correlation ID để tracking request (VI)
    /// </summary>
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Tên file Excel được upload (EN)<br/>
    /// Tên file Excel được upload (VI)
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// Thời gian upload (EN)<br/>
    /// Thời gian upload (VI)
    /// </summary>
    public DateTime UploadedAt { get; set; }

    /// <summary>
    /// Danh sách transaction data được extract từ Excel (EN)<br/>
    /// Danh sách transaction data được extract từ Excel (VI)
    /// </summary>
    public List<TransactionDataRow> TransactionData { get; set; } = new();

    /// <summary>
    /// Owner of the transactions. The sender must take it only from an authenticated identity. Required when AccountId and BatchId are set; there is no default owner (EN)<br/>
    /// Chủ sở hữu giao dịch. Bên gửi chỉ được lấy từ danh tính đã xác thực. Bắt buộc khi có AccountId và BatchId; không có owner mặc định (VI)
    /// </summary>
    public Guid? OwnerId { get; set; }

    /// <summary>
    /// Run of the sender that produced this message, returned in the result message (EN)<br/>
    /// Mã lần chạy của bên gửi tạo ra message này, được trả lại trong message kết quả (VI)
    /// </summary>
    public Guid? RunId { get; set; }

    /// <summary>
    /// Account that receives every row; one message belongs to one account. A message with neither AccountId nor BatchId is extract only, with or without OwnerId, and nothing is written; a message with only one of the two is rejected (EN)<br/>
    /// Account nhận mọi dòng; một message chỉ thuộc một account. Message không có AccountId lẫn BatchId là chỉ trích xuất, dù có OwnerId hay không, và không ghi gì; message chỉ có một trong hai thì bị từ chối (VI)
    /// </summary>
    public Guid? AccountId { get; set; }

    /// <summary>
    /// Identifies one part of one file; the sender must keep it when the same part of the same file runs again. The same BatchId with different content is rejected. A part always has 1-500 rows and is cut at a UTC+7 day boundary; only a day that alone has more than 500 rows may be split (EN)<br/>
    /// Nhận diện một phần của một file; bên gửi phải giữ nguyên khi chạy lại cùng phần của cùng file. Cùng BatchId mà khác nội dung thì bị từ chối. Mỗi phần luôn có 1-500 dòng và cắt ở ranh giới ngày UTC+7; chỉ ngày mà riêng nó có hơn 500 dòng mới được chia (VI)
    /// </summary>
    public Guid? BatchId { get; set; }
}

/// <summary>
/// Represents a single row of transaction data from Excel file (EN)<br/>
/// Đại diện cho một dòng dữ liệu giao dịch từ file Excel (VI)
/// </summary>
public class TransactionDataRow
{
    /// <summary>
    /// The transaction date. A value without a time zone is read as UTC+7; a UTC value must end with Z (EN)<br/>
    /// Ngày giao dịch. Giá trị không kèm múi giờ được hiểu là UTC+7; giá trị UTC phải có hậu tố Z (VI)
    /// </summary>
    public DateTime? TransactionDate { get; set; }

    /// <summary>
    /// Description or memo of the transaction (EN)<br/>
    /// Mô tả hoặc ghi chú của giao dịch (VI)
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Transaction amount (EN)<br/>
    /// Số tiền giao dịch (VI)
    /// </summary>
    public decimal Amount { get; set; }

    /// <summary>
    /// Reference or ID of the transaction (EN)<br/>
    /// Mã tham chiếu hoặc ID của giao dịch (VI)
    /// </summary>
    public string Reference { get; set; } = string.Empty;    /// <summary>
    /// Raw data from Excel row for debugging purposes (EN)<br/>
    /// Dữ liệu thô từ dòng Excel cho mục đích debug (VI)
    /// </summary>
    public Dictionary<string, string> RawData { get; set; } = new();

    /// <summary>
    /// Money received on this row, never negative. A written transaction takes its amounts from RevenueAmount and SpentAmount, never from Amount; at least one of them must be above 0 (EN)<br/>
    /// Số tiền thu của dòng, không âm. Giao dịch được ghi lấy tiền từ RevenueAmount và SpentAmount, không lấy từ Amount; ít nhất một trong hai phải lớn hơn 0 (VI)
    /// </summary>
    public decimal? RevenueAmount { get; set; }

    /// <summary>
    /// Money spent on this row, never negative; see RevenueAmount (EN)<br/>
    /// Số tiền chi của dòng, không âm; xem RevenueAmount (VI)
    /// </summary>
    public decimal? SpentAmount { get; set; }
}

/// <summary>
/// Response message after processing transaction data (EN)<br/>
/// Response message sau khi xử lý transaction data (VI)
/// </summary>
public class TransactionProcessedMessage
{
    /// <summary>
    /// Correlation ID để tracking request (EN)<br/>
    /// Correlation ID để tracking request (VI)
    /// </summary>
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Indicates if processing was successful (EN)<br/>
    /// Cho biết việc xử lý có thành công hay không (VI)
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Number of transactions processed successfully (EN)<br/>
    /// Số lượng giao dịch được xử lý thành công (VI)
    /// </summary>
    public int ProcessedCount { get; set; }

    /// <summary>
    /// Number of transactions failed to process (EN)<br/>
    /// Số lượng giao dịch xử lý thất bại (VI)
    /// </summary>
    public int FailedCount { get; set; }

    /// <summary>
    /// List of errors occurred during processing (EN)<br/>
    /// Danh sách lỗi xảy ra trong quá trình xử lý (VI)
    /// </summary>
    public List<string> Errors { get; set; } = new();

    /// <summary>
    /// Processing completion time (EN)<br/>
    /// Thời gian hoàn thành xử lý (VI)
    /// </summary>
    public DateTime ProcessedAt { get; set; }

    /// <summary>
    /// BatchId of the processed upload message (EN)<br/>
    /// BatchId của message upload đã xử lý (VI)
    /// </summary>
    public Guid? BatchId { get; set; }

    /// <summary>
    /// RunId of the processed upload message (EN)<br/>
    /// RunId của message upload đã xử lý (VI)
    /// </summary>
    public Guid? RunId { get; set; }

    /// <summary>
    /// Error code when the batch is rejected (EN)<br/>
    /// Mã lỗi khi lô bị từ chối (VI)
    /// </summary>
    public string? ErrorCode { get; set; }

    /// <summary>
    /// Positions of the failed rows in TransactionData, counted from 0 (EN)<br/>
    /// Vị trí các dòng lỗi trong TransactionData, tính từ 0 (VI)
    /// </summary>
    public List<int>? FailedRowIndexes { get; set; }
}
