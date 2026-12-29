using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Validators;
using FluentAssertions;

namespace CoreFinance.Application.Tests.Validators;

/// <summary>
///     (EN) Tests the size rule of a transaction batch. Rows are checked by the service, not here.<br />
///     (VI) Kiểm thử quy tắc kích thước của một lô giao dịch. Từng dòng do service kiểm, không kiểm ở đây.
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

    private static TransactionBulkCreateRequest Batch(int count) => new()
    {
        AccountId = Guid.CreateVersion7(),
        Items = Enumerable.Repeat<TransactionCreateRequest?>(null, count).ToList()
    };
}
