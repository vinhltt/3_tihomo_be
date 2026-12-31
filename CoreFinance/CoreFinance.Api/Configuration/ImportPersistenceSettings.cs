namespace CoreFinance.Api.Configuration;

/// <summary>
///     (EN) Settings of writing queue imports to the database (section "ImportPersistence").<br />
///     (VI) Cấu hình ghi import từ hàng đợi vào database (section "ImportPersistence").
/// </summary>
public class ImportPersistenceSettings
{
    /// <summary>
    ///     (EN) Configuration section name.<br />
    ///     (VI) Tên section cấu hình.
    /// </summary>
    public const string SectionName = "ImportPersistence";

    /// <summary>
    ///     (EN) Whether a message with import fields is written as transactions; off unless set.<br />
    ///     (VI) Message có trường import có được ghi thành giao dịch hay không; tắt nếu không đặt.
    /// </summary>
    public bool Enabled { get; set; }
}
