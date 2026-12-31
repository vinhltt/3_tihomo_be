using System.Text.Json;
using CoreFinance.Contracts.Messages;
using MassTransit;
using MassTransit.Context;
using MassTransit.Serialization;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     (EN) Wire contract of the import messages, written and read by MassTransit's default serializer, which the
///     services do not replace. Needs no host, database or broker.<br />
///     (VI) Contract trên đường truyền của message import, ghi và đọc bằng serializer mặc định của MassTransit mà các
///     service không thay. Không cần host, database hay broker.
/// </summary>
[Trait("Category", "Characterization")]
public class ImportMessageContractTests
{
    private static readonly DateTime RowDate = new(2026, 3, 5, 23, 30, 0, DateTimeKind.Unspecified);
    private static readonly DateTime ProcessedAt = new(2026, 3, 6, 0, 15, 30, DateTimeKind.Unspecified);

    /// <summary>
    ///     (EN) An upload body in the shape sent before the new fields reads them as null, keeps its old values and
    ///     leaves a date without a zone as it was.<br />
    ///     (VI) Body upload theo dạng trước khi có trường mới đọc ra trường mới là null, giữ giá trị cũ và giữ nguyên
    ///     ngày không múi giờ.
    /// </summary>
    [Fact]
    public void UploadMessage_ShouldReadNewFieldsAsNull_WhenBodyHasTodaysShape()
    {
        // Arrange
        var body = Envelope(nameof(UploadTransactionDataMessage), """
            {
              "correlationId": "01890000-0000-7000-8000-000000000001",
              "fileName": "statement.xlsx",
              "uploadedAt": "2026-03-06T08:15:00Z",
              "transactionData": [
                {
                  "transactionDate": "2026-03-05T23:30:00",
                  "description": "Coffee",
                  "amount": "-45000",
                  "reference": "REF001",
                  "rawData": { "Date": "2026-03-05" }
                }
              ]
            }
            """);

        // Act
        var message = Read<UploadTransactionDataMessage>(body);

        // Assert
        message.OwnerId.Should().BeNull();
        message.RunId.Should().BeNull();
        message.AccountId.Should().BeNull();
        message.BatchId.Should().BeNull();
        message.CorrelationId.Should().Be(Guid.Parse("01890000-0000-7000-8000-000000000001"));
        var row = message.TransactionData.Should().ContainSingle().Subject;
        row.RevenueAmount.Should().BeNull();
        row.SpentAmount.Should().BeNull();
        row.Amount.Should().Be(-45000m);
        row.TransactionDate.Should().Be(RowDate);
        row.TransactionDate!.Value.Kind.Should().Be(DateTimeKind.Unspecified);
    }

    /// <summary>
    ///     (EN) A result body in the shape sent before the new fields reads them as null, keeps its old values and leaves
    ///     a date without a zone as it was.<br />
    ///     (VI) Body kết quả theo dạng trước khi có trường mới đọc ra trường mới là null, giữ giá trị cũ và giữ nguyên
    ///     ngày không múi giờ.
    /// </summary>
    [Fact]
    public void ResultMessage_ShouldReadNewFieldsAsNull_WhenBodyHasTodaysShape()
    {
        // Arrange
        var body = Envelope(nameof(TransactionProcessedMessage), """
            {
              "correlationId": "01890000-0000-7000-8000-000000000001",
              "success": false,
              "processedCount": 2,
              "failedCount": 1,
              "errors": [ "row failed" ],
              "processedAt": "2026-03-06T00:15:30"
            }
            """);

        // Act
        var message = Read<TransactionProcessedMessage>(body);

        // Assert
        message.BatchId.Should().BeNull();
        message.RunId.Should().BeNull();
        message.ErrorCode.Should().BeNull();
        message.FailedRowIndexes.Should().BeNull();
        message.ProcessedCount.Should().Be(2);
        message.FailedCount.Should().Be(1);
        message.ProcessedAt.Should().Be(ProcessedAt);
        message.ProcessedAt.Kind.Should().Be(DateTimeKind.Unspecified);
    }

    /// <summary>
    ///     (EN) An upload with owner, run, account, batch and per-row revenue and spent amounts is written under those
    ///     names and read back with every value.<br />
    ///     (VI) Upload có owner, run, account, mã lô và tiền thu, tiền chi từng dòng được ghi đúng các tên đó và đọc lại
    ///     đủ giá trị.
    /// </summary>
    [Fact]
    public void UploadMessage_ShouldKeepEveryValue_WhenNewFieldsAreRoundTripped()
    {
        // Arrange
        var sent = new UploadTransactionDataMessage
        {
            CorrelationId = Guid.CreateVersion7(), FileName = "statement.xlsx", UploadedAt = DateTime.UtcNow,
            OwnerId = Guid.CreateVersion7(), RunId = Guid.CreateVersion7(), AccountId = Guid.CreateVersion7(),
            BatchId = Guid.CreateVersion7(),
            TransactionData =
            [
                new TransactionDataRow
                {
                    TransactionDate = RowDate, Description = "Salary", Amount = 15000000.50m,
                    RevenueAmount = 15000000.50m
                },
                new TransactionDataRow
                {
                    TransactionDate = RowDate, Description = "Coffee", Amount = -45000.25m, SpentAmount = 45000.25m
                }
            ]
        };

        // Act
        var body = Write(sent);
        var received = Read<UploadTransactionDataMessage>(body);

        // Assert
        received.Should().BeEquivalentTo(sent, options => options.WithStrictOrdering());
        var wire = WireMessage(body);
        Names(wire).Should().Contain(["ownerId", "runId", "accountId", "batchId"]);
        Names(wire.GetProperty("transactionData")[0]).Should().Contain(["revenueAmount", "spentAmount"]);
    }

    /// <summary>
    ///     (EN) A result with batch, run, error code and failed row indexes is written under those names and read back
    ///     with every value.<br />
    ///     (VI) Kết quả có mã lô, mã run, mã lỗi và chỉ số dòng lỗi được ghi đúng các tên đó và đọc lại đủ giá trị.
    /// </summary>
    [Fact]
    public void ResultMessage_ShouldKeepEveryValue_WhenNewFieldsAreRoundTripped()
    {
        // Arrange
        var sent = new TransactionProcessedMessage
        {
            CorrelationId = Guid.CreateVersion7(), Success = false, FailedCount = 2, Errors = ["rejected"],
            ProcessedAt = ProcessedAt, BatchId = Guid.CreateVersion7(), RunId = Guid.CreateVersion7(),
            ErrorCode = "SAMPLE_CODE", FailedRowIndexes = [0, 499]
        };

        // Act
        var body = Write(sent);
        var received = Read<TransactionProcessedMessage>(body);

        // Assert
        received.Should().BeEquivalentTo(sent, options => options.WithStrictOrdering());
        Names(WireMessage(body)).Should().Contain(["batchId", "runId", "errorCode", "failedRowIndexes"]);
    }

    private static string Envelope(string messageType, string message) => $$"""
        {
          "messageType": [ "urn:message:CoreFinance.Contracts.Messages:{{messageType}}" ],
          "message": {{message}}
        }
        """;

    private static string Write<T>(T message) where T : class =>
        SystemTextJsonMessageSerializer.Instance.GetMessageBody(new MessageSendContext<T>(message)).GetString();

    private static T Read<T>(string body) where T : class
    {
        var context = SystemTextJsonMessageSerializer.Instance.Deserialize(new StringMessageBody(body),
            EmptyHeaders.Instance);
        context.TryGetMessage<T>(out var message).Should().BeTrue("the body names this message type");
        return message!;
    }

    private static JsonElement WireMessage(string body) =>
        JsonDocument.Parse(body).RootElement.GetProperty("message");

    private static IEnumerable<string> Names(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name);
}
