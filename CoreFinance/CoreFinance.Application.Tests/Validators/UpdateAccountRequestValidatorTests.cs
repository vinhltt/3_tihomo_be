using CoreFinance.Application.DTOs.Account;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Enums;
using FluentAssertions;
using FluentValidation.TestHelper;

namespace CoreFinance.Application.Tests.Validators;

/// <summary>
/// Unit tests for UpdateAccountRequestValidator (EN)<br />
/// Kiểm thử đơn vị cho UpdateAccountRequestValidator (VI)
/// </summary>
public class UpdateAccountRequestValidatorTests
{
    private readonly UpdateAccountRequestValidator _validator = new();

    private static AccountUpdateRequest CreateValidRequest() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test Account",
        Type = "Bank",
        Currency = "VND",
        InitialBalance = 100m,
        InitDate = new DateOnly(2026, 1, 1)
    };

    /// <summary>
    /// Frontend-shaped payload (Type is the enum name) passes (EN)<br />
    /// Payload dạng frontend (Type là tên enum) hợp lệ (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Accept_Frontend_Shaped_Payload()
    {
        // Arrange
        var request = CreateValidRequest();

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    /// Name is required and limited to 100 characters (EN)<br />
    /// Name bắt buộc và tối đa 100 ký tự (VI)
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_Should_Reject_Missing_Name(string? name)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Name = name;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    /// <summary>
    /// A non-blank Name is accepted (EN)<br />
    /// Name không rỗng được chấp nhận (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Accept_Non_Blank_Name()
    {
        // Arrange
        var request = CreateValidRequest();
        request.Name = "x";

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Name);
    }

    /// <summary>
    /// Name accepts exactly 100 characters and rejects 101 (EN)<br />
    /// Name chấp nhận đúng 100 ký tự và từ chối 101 (VI)
    /// </summary>
    [Theory]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Validator_Should_Enforce_Name_Max_Length(int length, bool valid)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Name = new string('n', length);

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        if (valid) result.ShouldNotHaveValidationErrorFor(x => x.Name);
        else result.ShouldHaveValidationErrorFor(x => x.Name);
    }

    /// <summary>
    /// Currency is required and limited to 10 characters (EN)<br />
    /// Currency bắt buộc và tối đa 10 ký tự (VI)
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("VND", true)]
    [InlineData("0123456789", true)]
    [InlineData("01234567890", false)]
    public void Validator_Should_Require_Currency_Within_Max_Length(string? currency, bool valid)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Currency = currency;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        if (valid) result.ShouldNotHaveValidationErrorFor(x => x.Currency);
        else result.ShouldHaveValidationErrorFor(x => x.Currency);
    }

    /// <summary>
    /// Type accepts defined enum names in any casing (EN)<br />
    /// Type chấp nhận tên enum đã định nghĩa với mọi kiểu chữ (VI)
    /// </summary>
    [Theory]
    [InlineData("Bank")]
    [InlineData("bank")]
    [InlineData("WALLET")]
    [InlineData("Wallet")]
    [InlineData("CreditCard")]
    [InlineData("DebitCard")]
    [InlineData("Cash")]
    [InlineData(" Bank ")]
    public void Validator_Should_Accept_Defined_Type_Names(string type)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Type = type;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Type);
    }

    /// <summary>
    /// Type rejects null, blank, numeric strings, comma-joined names and unknown names with exactly one error
    /// carrying the dedicated message (EN)<br />
    /// Type từ chối null, rỗng, chuỗi số, tên ghép dấu phẩy và tên lạ với đúng một lỗi mang message riêng (VI)
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("Foo")]
    [InlineData("Bank,Wallet")]
    public void Validator_Should_Reject_Missing_Or_Undefined_Type_With_Single_Error(string? type)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Type = type;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        var typeErrors = result.Errors.Where(error => error.PropertyName == nameof(AccountUpdateRequest.Type)).ToList();
        typeErrors.Should().ContainSingle()
            .Which.ErrorMessage.Should().Be(CoreFinanceMessages.AccountTypeInvalid);
    }

    /// <summary>
    /// Code is optional: null passes (EN)<br />
    /// Code là tùy chọn: null hợp lệ (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Accept_Null_Code()
    {
        // Arrange
        var request = CreateValidRequest();
        request.Code = null;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Code);
    }

    /// <summary>
    /// A valid snake_case code passes (EN)<br />
    /// Code snake_case hợp lệ được chấp nhận (VI)
    /// </summary>
    [Theory]
    [InlineData("techcombank_debit")]
    [InlineData("momo_wallet")]
    [InlineData("account123")]
    public void Validator_Should_Accept_Snake_Case_Code(string code)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Code = code;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Code);
    }

    /// <summary>
    /// An empty or whitespace code is rejected with the exact message (EN)<br />
    /// Code rỗng hoặc toàn khoảng trắng bị từ chối với đúng message (VI)
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_Should_Reject_Empty_Code_With_Exact_Message(string code)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Code = code;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Code)
            .WithErrorMessage(CoreFinanceMessages.AccountCodeNotEmpty);
    }

    /// <summary>
    /// A code longer than 50 characters is rejected with the exact message (EN)<br />
    /// Code dài hơn 50 ký tự bị từ chối với đúng message (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Reject_Code_Over_50_Characters_With_Exact_Message()
    {
        // Arrange
        var request = CreateValidRequest();
        request.Code = new string('a', 51);

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Code)
            .WithErrorMessage(CoreFinanceMessages.AccountCodeMaxLength);
    }

    /// <summary>
    /// A code with exactly 50 characters is accepted (EN)<br />
    /// Code đúng 50 ký tự được chấp nhận (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Accept_Code_With_50_Characters()
    {
        // Arrange
        var request = CreateValidRequest();
        request.Code = new string('a', 50);

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveValidationErrorFor(x => x.Code);
    }

    /// <summary>
    /// A non snake_case code is rejected with the exact message (EN)<br />
    /// Code không phải snake_case bị từ chối với đúng message (VI)
    /// </summary>
    [Theory]
    [InlineData("Invalid-Code")]
    [InlineData("UPPER_CASE")]
    [InlineData("has space")]
    public void Validator_Should_Reject_Non_Snake_Case_Code_With_Exact_Message(string code)
    {
        // Arrange
        var request = CreateValidRequest();
        request.Code = code;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(x => x.Code)
            .WithErrorMessage(CoreFinanceMessages.AccountCodeSnakeCase);
    }

    /// <summary>
    /// A missing InitialBalance is the only error, so it cannot be stored as 0 (EN)<br />
    /// Thiếu InitialBalance là lỗi duy nhất, để không bị lưu thành 0 (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Reject_Missing_InitialBalance()
    {
        // Arrange
        var request = CreateValidRequest();
        request.InitialBalance = null;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().ContainSingle()
            .Which.PropertyName.Should().Be(nameof(AccountUpdateRequest.InitialBalance));
    }

    /// <summary>
    /// Zero and negative InitialBalance are accepted (EN)<br />
    /// InitialBalance bằng 0 và âm được chấp nhận (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(ZeroAndNegativeBalances))]
    public void Validator_Should_Accept_Zero_And_Negative_InitialBalance(decimal initialBalance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.InitialBalance = initialBalance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    /// Balances that must stay valid (EN)<br />
    /// Các số dư phải được chấp nhận (VI)
    /// </summary>
    public static TheoryData<decimal> ZeroAndNegativeBalances => new() { 0m, -100.5m };

    /// <summary>
    /// A missing InitDate and the default date 0001-01-01 are each the only error (EN)<br />
    /// Thiếu InitDate và ngày mặc định 0001-01-01 đều là lỗi duy nhất (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingAndDefaultDates))]
    public void Validator_Should_Reject_Missing_Or_Default_InitDate(DateOnly? initDate)
    {
        // Arrange
        var request = CreateValidRequest();
        request.InitDate = initDate;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty()
            .And.OnlyContain(error => error.PropertyName == nameof(AccountUpdateRequest.InitDate));
    }

    /// <summary>
    /// The two ways a form leaves InitDate unset (EN)<br />
    /// Hai cách form không đặt InitDate (VI)
    /// </summary>
    public static TheoryData<DateOnly?> MissingAndDefaultDates => new() { null, default(DateOnly) };

    // ------------------------------------------------------------------ CreditLimit

    // The largest value of decimal(18,2), written out so that the tests do not read it from the code under test.
    private const decimal StorageLimit = 9999999999999999.99m;

    public static TheoryData<decimal?, decimal> StorableCreditLimits => new()
    {
        { null, 100m }, { 0m, 100m }, { 50_000_000m, -2_000_000m }, { StorageLimit, 0m }
    };

    public static TheoryData<decimal> UnstorableCreditLimits => new()
    {
        -0.01m, -50_000_000m, 10000000000000000m, 9999999999999999.995m
    };

    // CreditLimit and InitialBalance whose sum, the available limit of a new card, is at most the storage limit.
    public static TheoryData<decimal?, decimal> SumsWithinTheStorageLimit => new()
    {
        { StorageLimit - 100m, 100m }, { StorageLimit - 0.01m, 0.01m }, { 0m, StorageLimit },
        { StorageLimit, -100m }, { null, StorageLimit }
    };

    public static TheoryData<decimal, decimal> SumsOverTheStorageLimit => new()
    {
        { StorageLimit, 0.01m }, { StorageLimit - 100m, 100.01m }, { 0.01m, StorageLimit }, { StorageLimit, StorageLimit }
    };

    public static TheoryData<AccountType> EveryAccountType => new(Enum.GetValues<AccountType>());

    /// <summary>
    /// CreditLimit is optional and accepts zero and the largest value of decimal(18,2) (EN)<br />
    /// CreditLimit tùy chọn, nhận 0 và giá trị lớn nhất của decimal(18,2) (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(StorableCreditLimits))]
    public void Validator_Should_Accept_CreditLimit_Within_The_Column_Range(decimal? creditLimit, decimal initialBalance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.CreditLimit = creditLimit;
        request.InitialBalance = initialBalance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    /// A negative CreditLimit or one above decimal(18,2) is the only error (EN)<br />
    /// CreditLimit âm hoặc vượt decimal(18,2) là lỗi duy nhất (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(UnstorableCreditLimits))]
    public void Validator_Should_Reject_CreditLimit_Outside_The_Range(decimal creditLimit)
    {
        // Arrange
        var request = CreateValidRequest();
        request.CreditLimit = creditLimit;
        // Keeps the sum storable, so only the range rule of CreditLimit can fail.
        request.InitialBalance = -1m;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And
            .OnlyContain(error => error.PropertyName == nameof(request.CreditLimit));
    }

    /// <summary>
    /// CreditLimit plus InitialBalance up to the largest value of decimal(18,2) is accepted (EN)<br />
    /// CreditLimit cộng InitialBalance tới giá trị lớn nhất của decimal(18,2) được chấp nhận (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(SumsWithinTheStorageLimit))]
    public void Validator_Should_Accept_A_Sum_Within_The_Storage_Limit(decimal? creditLimit, decimal initialBalance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.CreditLimit = creditLimit;
        request.InitialBalance = initialBalance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    /// CreditLimit plus InitialBalance above decimal(18,2) is rejected on one of the two fields (EN)<br />
    /// CreditLimit cộng InitialBalance vượt decimal(18,2) bị từ chối trên một trong hai trường (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(SumsOverTheStorageLimit))]
    public void Validator_Should_Reject_A_Sum_Over_The_Storage_Limit(decimal creditLimit, decimal initialBalance)
    {
        // Arrange
        var request = CreateValidRequest();
        request.CreditLimit = creditLimit;
        request.InitialBalance = initialBalance;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And.OnlyContain(error =>
            error.PropertyName == nameof(request.CreditLimit) || error.PropertyName == nameof(request.InitialBalance));
    }

    /// <summary>
    /// The range and the sum of CreditLimit are checked on every defined account type (EN)<br />
    /// Miền giá trị và tổng của CreditLimit được kiểm trên mọi loại tài khoản đã định nghĩa (VI)
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryAccountType))]
    public void Validator_Should_Check_CreditLimit_On_Every_Account_Type(AccountType type)
    {
        // Arrange
        var negative = CreateValidRequest();
        negative.Type = type.ToString();
        negative.CreditLimit = -0.01m;
        var overflowing = CreateValidRequest();
        overflowing.Type = type.ToString();
        overflowing.CreditLimit = StorageLimit;
        overflowing.InitialBalance = 1m;

        // Act
        var negativeResult = _validator.TestValidate(negative);
        var overflowingResult = _validator.TestValidate(overflowing);

        // Assert
        negativeResult.IsValid.Should().BeFalse();
        overflowingResult.IsValid.Should().BeFalse();
    }

    /// <summary>
    /// A missing InitialBalance stays the only error when CreditLimit is at the storage limit (EN)<br />
    /// Thiếu InitialBalance vẫn là lỗi duy nhất khi CreditLimit bằng giới hạn lưu (VI)
    /// </summary>
    [Fact]
    public void Validator_Should_Report_Only_InitialBalance_When_It_Is_Missing_With_A_CreditLimit()
    {
        // Arrange
        var request = CreateValidRequest();
        request.CreditLimit = StorageLimit;
        request.InitialBalance = null;

        // Act
        var result = _validator.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty().And
            .OnlyContain(error => error.PropertyName == nameof(request.InitialBalance));
    }
}
