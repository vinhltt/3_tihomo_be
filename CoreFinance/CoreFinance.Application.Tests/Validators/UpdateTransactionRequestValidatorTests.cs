using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.Enums;
using FluentAssertions;
using FluentValidation.TestHelper;

namespace CoreFinance.Application.Tests.Validators;

/// <summary>
/// Unit tests for UpdateTransactionRequestValidator (EN)<br />
/// Kiểm thử đơn vị cho UpdateTransactionRequestValidator (VI)
/// </summary>
public class UpdateTransactionRequestValidatorTests
{
    private readonly UpdateTransactionRequestValidator _validator = new();

    private static TransactionUpdateRequest CreateValidRequest() => new()
    {
        Id = Guid.NewGuid(),
        AccountId = Guid.NewGuid(),
        TransactionDate = new DateTime(2026, 10, 9),
        RevenueAmount = 0,
        SpentAmount = 150m,
        CategoryType = CategoryType.Expense
    };

    /// <summary>
    /// A valid request passes (EN)<br />
    /// Request hợp lệ được chấp nhận (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Accept_Valid_Request()
    {
        // Arrange
        var request = CreateValidRequest();

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    public static TheoryData<decimal?> StorableBalances =>
        new() { null, 0m, -150.50m, 9999999999999999.99m, -9999999999999999.99m };

    public static TheoryData<decimal> UnstorableBalances => new()
    {
        10000000000000000m, -10000000000000000m, 9999999999999999.995m, -9999999999999999.995m
    };

    /// <summary>
    /// BalanceManual and BalanceBank are optional and accept negatives and both ends of decimal(18,2) (EN)<br />
    /// BalanceManual và BalanceBank tùy chọn, nhận số âm và hai đầu miền decimal(18,2) (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(StorableBalances))]
    public void Validator_Should_Accept_Manual_And_Bank_Balances_Within_The_Column_Range(decimal? balance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.BalanceManual = balance;
        request.BalanceBank = balance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    /// A BalanceManual outside decimal(18,2) is the only error (EN)<br />
    /// BalanceManual ngoài miền decimal(18,2) là lỗi duy nhất (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(UnstorableBalances))]
    public void Validator_Should_Reject_BalanceManual_Outside_The_Column_Range(decimal balance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.BalanceManual = balance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And
            .OnlyContain(error => error.PropertyName == nameof(request.BalanceManual));
    }

    /// <summary>
    /// A BalanceBank outside decimal(18,2) is the only error (EN)<br />
    /// BalanceBank ngoài miền decimal(18,2) là lỗi duy nhất (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(UnstorableBalances))]
    public void Validator_Should_Reject_BalanceBank_Outside_The_Column_Range(decimal balance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.BalanceBank = balance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And
            .OnlyContain(error => error.PropertyName == nameof(request.BalanceBank));
    }

    /// <summary>
    /// Id must not be Guid.Empty (EN)<br />
    /// Id không được là Guid.Empty (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Reject_Empty_Id()
    {
        // Arrange
        var request = CreateValidRequest();
        request.Id = Guid.Empty;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Id);
    }

    /// <summary>
    /// AccountId must not be Guid.Empty (EN)<br />
    /// AccountId không được là Guid.Empty (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Reject_Empty_AccountId()
    {
        // Arrange
        var request = CreateValidRequest();
        request.AccountId = Guid.Empty;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.AccountId);
    }

    /// <summary>
    /// TransactionDate must not be the default date (EN)<br />
    /// TransactionDate không được là ngày mặc định (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Reject_Default_TransactionDate()
    {
        // Arrange
        var request = CreateValidRequest();
        request.TransactionDate = default;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.TransactionDate);
    }

    /// <summary>
    /// RevenueAmount accepts zero and positive values, rejects negatives (EN)<br />
    /// RevenueAmount chấp nhận 0 và số dương, từ chối số âm (VI)
    /// </summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(0.01, true)]
    [InlineData(-0.01, false)]
    public void Validator_Should_Enforce_Non_Negative_RevenueAmount(double amount, bool valid)
    {
        // Arrange
        var request = CreateValidRequest();
        request.RevenueAmount = (decimal)amount;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        if (valid) result.ShouldNotHaveValidationErrorFor(x => x.RevenueAmount);
        else result.ShouldHaveValidationErrorFor(x => x.RevenueAmount);
    }

    /// <summary>
    /// SpentAmount accepts zero and positive values, rejects negatives (EN)<br />
    /// SpentAmount chấp nhận 0 và số dương, từ chối số âm (VI)
    /// </summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(0.01, true)]
    [InlineData(-0.01, false)]
    public void Validator_Should_Enforce_Non_Negative_SpentAmount(double amount, bool valid)
    {
        // Arrange
        var request = CreateValidRequest();
        request.SpentAmount = (decimal)amount;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        if (valid) result.ShouldNotHaveValidationErrorFor(x => x.SpentAmount);
        else result.ShouldHaveValidationErrorFor(x => x.SpentAmount);
    }

    public static IEnumerable<object[]> DefinedCategoryTypes =>
        Enum.GetValues<CategoryType>().Select(categoryType => new object[] { categoryType });

    /// <summary>
    /// CategoryType accepts every defined value, including the zero value (EN)<br />
    /// CategoryType chấp nhận mọi giá trị đã định nghĩa, kể cả giá trị 0 (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(DefinedCategoryTypes))]
    public void Validator_Should_Accept_Defined_CategoryType(CategoryType categoryType)
    {
        // Arrange
        var request = CreateValidRequest();
        request.CategoryType = categoryType;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.CategoryType);
    }

    /// <summary>
    /// CategoryType rejects undefined values (EN)<br />
    /// CategoryType từ chối giá trị không định nghĩa (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Reject_Undefined_CategoryType()
    {
        // Arrange
        var request = CreateValidRequest();
        request.CategoryType = (CategoryType)99;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.CategoryType);
    }

    // ------------------------------------------------------------------ available limit inputs

    /// <summary>
    /// AvailableLimitManual and AvailableLimitBank are optional and accept negatives and both ends of decimal(18,2) (EN)<br />
    /// AvailableLimitManual và AvailableLimitBank tùy chọn, nhận số âm và hai đầu miền decimal(18,2) (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(StorableBalances))]
    public void Validator_Should_Accept_Manual_And_Bank_Limits_Within_The_Column_Range(decimal? limit)
    {
        // Arrange
        var request = CreateValidRequest();
        request.AvailableLimitManual = limit;
        request.AvailableLimitBank = limit;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    /// An AvailableLimitManual outside decimal(18,2) is the only error (EN)<br />
    /// AvailableLimitManual ngoài miền decimal(18,2) là lỗi duy nhất (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(UnstorableBalances))]
    public void Validator_Should_Reject_AvailableLimitManual_Outside_The_Column_Range(decimal limit)
    {
        // Arrange
        var request = CreateValidRequest();
        request.AvailableLimitManual = limit;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And
            .OnlyContain(error => error.PropertyName == nameof(request.AvailableLimitManual));
    }

    /// <summary>
    /// An AvailableLimitBank outside decimal(18,2) is the only error (EN)<br />
    /// AvailableLimitBank ngoài miền decimal(18,2) là lỗi duy nhất (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(UnstorableBalances))]
    public void Validator_Should_Reject_AvailableLimitBank_Outside_The_Column_Range(decimal limit)
    {
        // Arrange
        var request = CreateValidRequest();
        request.AvailableLimitBank = limit;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And
            .OnlyContain(error => error.PropertyName == nameof(request.AvailableLimitBank));
    }
}
