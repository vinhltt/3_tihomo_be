using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Validators;
using FluentAssertions;

namespace CoreFinance.Application.Tests.Validators;

/// <summary>
///     (EN) Tests the size and Idempotency-Key rules of a transaction batch. Rows are checked by the service, not
///     here.<br />
///     (VI) Kiểm thử quy tắc kích thước và Idempotency-Key của một lô giao dịch. Từng dòng do service kiểm, không kiểm
///     ở đây.
/// </summary>
public class TransactionBulkCreateRequestValidatorTests
{
    /// <summary>
    ///     (EN) A batch of 1 or 500 rows passes, even when a row itself is null.<br />
    ///     (VI) Lô 1 hoặc 500 dòng đạt, kể cả khi bản thân dòng là null.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    public void Validate_ShouldPass_WhenBatchSizeIsWithinLimits(int count)
    {
        // Act
        var result = new TransactionBulkCreateRequestValidator().Validate(Batch(count));

        // Assert
        result.IsValid.Should().BeTrue();
    }

    /// <summary>
    ///     (EN) A batch of 0 or 501 rows fails on Items only.<br />
    ///     (VI) Lô 0 hoặc 501 dòng chỉ lỗi ở Items.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public void Validate_ShouldFailOnItems_WhenBatchSizeIsOutOfLimits(int count)
    {
        // Act
        var result = new TransactionBulkCreateRequestValidator().Validate(Batch(count));

        // Assert
        result.Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be(nameof(TransactionBulkCreateRequest.Items));
    }

    /// <summary>
    ///     (EN) No key, or a key of 1 or 200 characters, passes.<br />
    ///     (VI) Không có key, hoặc key dài 1 hay 200 ký tự, thì đạt.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(200)]
    public void Validate_ShouldPass_WhenKeyIsAbsentOrWithinLimits(int? length)
    {
        // Arrange
        var request = Batch(1);
        request.IdempotencyKey = length is { } count ? new string('k', count) : null;

        // Act
        var result = new TransactionBulkCreateRequestValidator().Validate(request);

        // Assert
        result.IsValid.Should().BeTrue();
    }

    /// <summary>
    ///     (EN) A key of 0 or 201 characters fails once, on Idempotency-Key.<br />
    ///     (VI) Key dài 0 hoặc 201 ký tự lỗi đúng một lần, ở Idempotency-Key.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void Validate_ShouldFailOnIdempotencyKey_WhenKeyLengthIsOutOfLimits(int length)
    {
        // Arrange
        var request = Batch(1);
        request.IdempotencyKey = new string('k', length);

        // Act
        var result = new TransactionBulkCreateRequestValidator().Validate(request);

        // Assert
        result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be("Idempotency-Key");
    }

    /// <summary>
    ///     (EN) A wrong batch size and a wrong key are reported together.<br />
    ///     (VI) Kích thước lô sai và key sai được báo cùng lúc.
    /// </summary>
    [Fact]
    public void Validate_ShouldReportSizeAndKeyTogether_WhenBothAreWrong()
    {
        // Arrange
        var request = Batch(0);
        request.IdempotencyKey = string.Empty;

        // Act
        var result = new TransactionBulkCreateRequestValidator().Validate(request);

        // Assert
        result.Errors.Select(error => error.PropertyName).Should()
            .BeEquivalentTo(nameof(TransactionBulkCreateRequest.Items), "Idempotency-Key");
    }

    private static TransactionBulkCreateRequest Batch(int count) => new()
    {
        AccountId = Guid.CreateVersion7(),
        Items = Enumerable.Repeat<TransactionCreateRequest?>(null, count).ToList()
    };
}
