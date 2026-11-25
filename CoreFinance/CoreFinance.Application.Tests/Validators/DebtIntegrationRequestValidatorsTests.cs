using CoreFinance.Application.DTOs.DebtIntegration;
using CoreFinance.Application.Validators;
using CoreFinance.Domain.Constants;
using FluentAssertions;
using FluentValidation;
using FluentValidation.TestHelper;

namespace CoreFinance.Application.Tests.Validators;

/// <summary>
///     (EN) Boundary tests of the five debt integration request validators: only rules that need no database or entity
///     state. Keys are asserted exactly only where the contract fixes them (the indexed installment keys); a cross-field
///     rule is asserted as "rejected" plus its index prefix.<br />
///     (VI) Test biên cho năm validator request tích hợp nợ: chỉ các rule không cần database hay trạng thái entity. Key
///     chỉ được kiểm đúng khi hợp đồng đã chốt (key kỳ có index); rule liên trường được kiểm là "bị từ chối" kèm tiền tố
///     index.
/// </summary>
public sealed class DebtIntegrationRequestValidatorsTests
{
    private static readonly Guid SampleId = new(901, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private readonly DebtPaymentRecordRequestValidator _payment = new();
    private readonly DebtDisbursementRequestValidator _disbursement = new();
    private readonly DebtScheduleRequestValidator _schedule = new();
    private readonly DebtInstallmentAdjustRequestValidator _adjust = new();
    private readonly DebtLabelsRequestValidator _labels = new();

    public static TheoryData<decimal, decimal> PositiveTotals => new()
    {
        { 800m, 50m }, { 0m, 0.01m }, { 0.01m, 0m }, { 1000000000m, 0.5m }
    };

    public static TheoryData<decimal, decimal, string> NegativeParts => new()
    {
        { -0.01m, 10m, "Principal" }, { -1m, 10m, "Principal" }, { 10m, -0.01m, "Interest" }, { 10m, -1m, "Interest" }
    };

    public static TheoryData<decimal, decimal, string> TooManyDecimals => new()
    {
        { 10.001m, 5m, "Principal" }, { 0.005m, 5m, "Principal" }, { 10m, 5.001m, "Interest" }, { 10m, 0.999m, "Interest" }
    };

    public static TheoryData<string> Directions => new() { "borrow", "lend" };

    // ------------------------------------------------------------------ payment record

    /// <summary>
    ///     (EN) Each mode is accepted with its own fields: create with account and date, link with a transaction and an
    ///     installment, counted in the initial balance with a transaction only.<br />
    ///     (VI) Mỗi mode được chấp nhận với đúng field của nó: create có tài khoản và ngày, link có giao dịch và kỳ, đã tính
    ///     trong dư nợ ban đầu chỉ có giao dịch.
    /// </summary>
    [Theory]
    [InlineData("create")]
    [InlineData("link")]
    [InlineData("countedInInitialBalance")]
    public void PaymentRecord_Should_Accept_Each_Mode_With_Its_Own_Fields(string mode)
    {
        // Arrange
        var request = mode == "create"
            ? Payment(mode, installmentId: SampleId)
            : Payment(mode, accountId: null, paymentDate: null, transactionId: SampleId,
                installmentId: mode == "link" ? SampleId : null);

        // Act
        var result = _payment.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) Both directions are accepted.<br />
    ///     (VI) Cả hai chiều đều được chấp nhận.
    /// </summary>
    [Theory]
    [MemberData(nameof(Directions))]
    public void PaymentRecord_Should_Accept_Both_Directions(string direction)
    {
        // Act
        var result = _payment.TestValidate(Payment(direction: direction));

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) A part may be zero when the total is positive, and an amount with two decimals is accepted.<br />
    ///     (VI) Một phần có thể bằng 0 khi tổng dương, và số có hai chữ số thập phân được chấp nhận.
    /// </summary>
    [Theory]
    [MemberData(nameof(PositiveTotals))]
    public void PaymentRecord_Should_Accept_A_Positive_Total_Of_Parts_With_Up_To_Two_Decimals(decimal principal,
        decimal interest)
    {
        // Act
        var result = _payment.TestValidate(Payment(principal: principal, interest: interest));

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) A negative principal or interest is rejected on its own field.<br />
    ///     (VI) Gốc hoặc lãi âm bị từ chối ngay trên field của nó.
    /// </summary>
    [Theory]
    [MemberData(nameof(NegativeParts))]
    public void PaymentRecord_Should_Reject_A_Negative_Part(decimal principal, decimal interest, string field)
    {
        // Act
        var result = _payment.TestValidate(Payment(principal: principal, interest: interest));

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) More than two decimals are rejected on the field that carries them, never rounded.<br />
    ///     (VI) Hơn hai chữ số thập phân bị từ chối trên field mang chúng, không bao giờ làm tròn.
    /// </summary>
    [Theory]
    [MemberData(nameof(TooManyDecimals))]
    public void PaymentRecord_Should_Reject_More_Than_Two_Decimals(decimal principal, decimal interest, string field)
    {
        // Act
        var result = _payment.TestValidate(Payment(principal: principal, interest: interest));

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) Principal and interest that are both zero are rejected, since the smallest amount is 0.01.<br />
    ///     (VI) Gốc và lãi cùng bằng 0 bị từ chối vì số tiền nhỏ nhất là 0,01.
    /// </summary>
    [Fact]
    public void PaymentRecord_Should_Reject_A_Zero_Total()
    {
        // Act
        var result = _payment.TestValidate(Payment(principal: 0m, interest: 0m));

        // Assert
        result.IsValid.Should().BeFalse();
    }

    /// <summary>
    ///     (EN) A mode outside create, link and countedInInitialBalance is rejected on Mode.<br />
    ///     (VI) Mode ngoài create, link và countedInInitialBalance bị từ chối trên Mode.
    /// </summary>
    [Theory]
    [InlineData("unknown")]
    [InlineData("")]
    [InlineData("pay")]
    public void PaymentRecord_Should_Reject_A_Mode_Outside_The_Allowed_Set(string mode)
    {
        // Act
        var result = _payment.TestValidate(Payment(mode));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtPaymentRecordRequest.Mode));
    }

    /// <summary>
    ///     (EN) A direction outside borrow and lend is rejected on Direction.<br />
    ///     (VI) Chiều ngoài borrow và lend bị từ chối trên Direction.
    /// </summary>
    [Theory]
    [InlineData("sideways")]
    [InlineData("income")]
    public void PaymentRecord_Should_Reject_A_Direction_Outside_The_Allowed_Set(string direction)
    {
        // Act
        var result = _payment.TestValidate(Payment(direction: direction));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtPaymentRecordRequest.Direction));
    }

    /// <summary>
    ///     (EN) A real calendar date written as yyyy-MM-dd is accepted, leap day included.<br />
    ///     (VI) Ngày lịch thật viết dạng yyyy-MM-dd được chấp nhận, kể cả ngày nhuận.
    /// </summary>
    [Theory]
    [InlineData("2026-11-23")]
    [InlineData("2024-02-29")]
    public void PaymentRecord_Should_Accept_A_Calendar_Date_In_The_Fixed_Format(string paymentDate)
    {
        // Act
        var result = _payment.TestValidate(Payment(paymentDate: paymentDate));

        // Assert
        result.ShouldNotHaveValidationErrorFor(nameof(DebtPaymentRecordRequest.PaymentDate));
    }

    /// <summary>
    ///     (EN) Another format, an impossible date or a date with a time part is rejected on PaymentDate.<br />
    ///     (VI) Dạng khác, ngày không tồn tại hoặc ngày có phần giờ bị từ chối trên PaymentDate.
    /// </summary>
    [Theory]
    [InlineData("23/11/2026")]
    [InlineData("2026-11-23T00:00:00")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-30")]
    [InlineData("2026-1-5")]
    [InlineData("20261123")]
    public void PaymentRecord_Should_Reject_A_Date_Outside_The_Fixed_Format(string paymentDate)
    {
        // Act
        var result = _payment.TestValidate(Payment(paymentDate: paymentDate));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtPaymentRecordRequest.PaymentDate));
    }

    /// <summary>
    ///     (EN) An empty guid for the account, the transaction or the installment is rejected on that field.<br />
    ///     (VI) Guid rỗng cho tài khoản, giao dịch hoặc kỳ bị từ chối trên field đó.
    /// </summary>
    [Theory]
    [InlineData("AccountId")]
    [InlineData("TransactionId")]
    [InlineData("InstallmentId")]
    public void PaymentRecord_Should_Reject_An_Empty_Guid(string field)
    {
        // Arrange
        var request = field switch
        {
            "AccountId" => Payment(accountId: Guid.Empty),
            "TransactionId" => Payment("link", accountId: null, paymentDate: null, transactionId: Guid.Empty),
            _ => Payment(installmentId: Guid.Empty)
        };

        // Act
        var result = _payment.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) An amount counted in the initial balance cannot be tied to an installment: this is the only rule that fires.<br />
    ///     (VI) Khoản đã tính trong dư nợ ban đầu không được gắn với kỳ: đây là rule duy nhất bị vi phạm.
    /// </summary>
    [Fact]
    public void PaymentRecord_Should_Reject_An_Installment_When_The_Amount_Is_Counted_In_The_Initial_Balance()
    {
        // Arrange
        var request = Payment("countedInInitialBalance", accountId: null, paymentDate: null, transactionId: SampleId,
            installmentId: SampleId);

        // Act
        var result = _payment.TestValidate(request);

        // Assert
        result.Errors.Should().ContainSingle();
    }

    /// <summary>
    ///     (EN) A debt name of 200 characters is accepted and 201 is rejected on DebtName.<br />
    ///     (VI) Tên khoản 200 ký tự được chấp nhận và 201 ký tự bị từ chối trên DebtName.
    /// </summary>
    [Fact]
    public void PaymentRecord_Should_Accept_A_Debt_Name_Of_200_Characters_And_Reject_201()
    {
        // Act
        var accepted = _payment.TestValidate(Payment(debtName: new string('n', 200)));
        var rejected = _payment.TestValidate(Payment(debtName: new string('n', 201)));

        // Assert
        accepted.ShouldNotHaveValidationErrorFor(nameof(DebtPaymentRecordRequest.DebtName));
        rejected.ShouldHaveValidationErrorFor(nameof(DebtPaymentRecordRequest.DebtName));
    }

    /// <summary>
    ///     (EN) A valid request of a mode that lacks the one field that mode requires is rejected on that field alone:
    ///     the account or the date for create, the transaction for link and for counted in the initial balance.<br />
    ///     (VI) Request hợp lệ của một mode mà thiếu đúng một field mode đó bắt buộc bị từ chối chỉ trên field ấy: tài khoản
    ///     hoặc ngày cho create, giao dịch cho link và cho đã tính trong dư nợ ban đầu.
    /// </summary>
    [Theory]
    [InlineData("create", nameof(DebtPaymentRecordRequest.AccountId))]
    [InlineData("create", nameof(DebtPaymentRecordRequest.PaymentDate))]
    [InlineData("link", nameof(DebtPaymentRecordRequest.TransactionId))]
    [InlineData("countedInInitialBalance", nameof(DebtPaymentRecordRequest.TransactionId))]
    public void PaymentRecord_Should_Reject_A_Missing_Field_That_Its_Mode_Requires(string mode, string field)
    {
        // Arrange
        var request = mode == "create"
            ? Payment(mode)
            : Payment(mode, accountId: null, paymentDate: null, transactionId: SampleId);
        switch (field)
        {
            case nameof(DebtPaymentRecordRequest.AccountId):
                request.AccountId = null;
                break;
            case nameof(DebtPaymentRecordRequest.PaymentDate):
                request.PaymentDate = null;
                break;
            default:
                request.TransactionId = null;
                break;
        }

        // Act
        var result = _payment.TestValidate(request);

        // Assert
        result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(field);
    }

    /// <summary>
    ///     (EN) A request without a mode, and one without a direction, is rejected on that field alone.<br />
    ///     (VI) Request không có mode, và request không có chiều, bị từ chối chỉ trên field đó.
    /// </summary>
    [Fact]
    public void PaymentRecord_Should_Reject_A_Missing_Mode_Or_Direction()
    {
        // Arrange
        var withoutMode = Payment();
        withoutMode.Mode = null;
        var withoutDirection = Payment(direction: null);

        // Act
        var noMode = _payment.TestValidate(withoutMode);
        var noDirection = _payment.TestValidate(withoutDirection);

        // Assert
        noMode.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(DebtPaymentRecordRequest.Mode));
        noDirection.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(DebtPaymentRecordRequest.Direction));
    }

    // ------------------------------------------------------------------ disbursement

    /// <summary>
    ///     (EN) Create with an account and a date, and link with a transaction, are accepted in both directions.<br />
    ///     (VI) Create có tài khoản và ngày, và link có giao dịch, được chấp nhận ở cả hai chiều.
    /// </summary>
    [Theory]
    [MemberData(nameof(Directions))]
    public void Disbursement_Should_Accept_Create_And_Link_In_Both_Directions(string direction)
    {
        // Act
        var created = _disbursement.TestValidate(Disbursement(direction: direction));
        var linked = _disbursement.TestValidate(Disbursement("link", direction, accountId: null, date: null,
            transactionId: SampleId));

        // Assert
        created.ShouldNotHaveAnyValidationErrors();
        linked.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) A disbursement has no counted mode: that mode and any unknown mode are rejected on Mode.<br />
    ///     (VI) Giải ngân không có mode đã tính trong dư nợ: mode đó và mọi mode lạ bị từ chối trên Mode.
    /// </summary>
    [Theory]
    [InlineData("countedInInitialBalance")]
    [InlineData("unknown")]
    [InlineData("")]
    public void Disbursement_Should_Reject_A_Mode_Outside_Create_And_Link(string mode)
    {
        // Act
        var result = _disbursement.TestValidate(Disbursement(mode));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtDisbursementRequest.Mode));
    }

    /// <summary>
    ///     (EN) A direction outside borrow and lend is rejected on Direction.<br />
    ///     (VI) Chiều ngoài borrow và lend bị từ chối trên Direction.
    /// </summary>
    [Fact]
    public void Disbursement_Should_Reject_A_Direction_Outside_The_Allowed_Set()
    {
        // Act
        var result = _disbursement.TestValidate(Disbursement(direction: "sideways"));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtDisbursementRequest.Direction));
    }

    /// <summary>
    ///     (EN) The smallest amount 0.01 and amounts with two decimals are accepted.<br />
    ///     (VI) Số tiền nhỏ nhất 0,01 và số có hai chữ số thập phân được chấp nhận.
    /// </summary>
    [Theory]
    [InlineData(0.01)]
    [InlineData(5000)]
    [InlineData(1234567.89)]
    public void Disbursement_Should_Accept_A_Positive_Amount_With_Up_To_Two_Decimals(double amount)
    {
        // Act
        var result = _disbursement.TestValidate(Disbursement(amount: (decimal)amount));

        // Assert
        result.ShouldNotHaveValidationErrorFor(nameof(DebtDisbursementRequest.Amount));
    }

    /// <summary>
    ///     (EN) Zero, a negative amount and an amount with three decimals are rejected on Amount.<br />
    ///     (VI) Số không, số âm và số có ba chữ số thập phân bị từ chối trên Amount.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(10.001)]
    [InlineData(0.001)]
    public void Disbursement_Should_Reject_A_Non_Positive_Amount_Or_More_Than_Two_Decimals(double amount)
    {
        // Act
        var result = _disbursement.TestValidate(Disbursement(amount: (decimal)amount));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtDisbursementRequest.Amount));
    }

    /// <summary>
    ///     (EN) A real calendar date written as yyyy-MM-dd is accepted on Date.<br />
    ///     (VI) Ngày lịch thật viết dạng yyyy-MM-dd được chấp nhận trên Date.
    /// </summary>
    [Theory]
    [InlineData("2026-11-23")]
    [InlineData("2024-02-29")]
    public void Disbursement_Should_Accept_A_Calendar_Date_In_The_Fixed_Format(string date)
    {
        // Act
        var result = _disbursement.TestValidate(Disbursement(date: date));

        // Assert
        result.ShouldNotHaveValidationErrorFor(nameof(DebtDisbursementRequest.Date));
    }

    /// <summary>
    ///     (EN) A date with a time part, in another order or impossible is rejected on Date.<br />
    ///     (VI) Ngày có phần giờ, sai thứ tự hoặc không tồn tại bị từ chối trên Date.
    /// </summary>
    [Theory]
    [InlineData("2026-11-23T10:00:00")]
    [InlineData("23-11-2026")]
    [InlineData("2026-02-30")]
    public void Disbursement_Should_Reject_A_Date_Outside_The_Fixed_Format(string date)
    {
        // Act
        var result = _disbursement.TestValidate(Disbursement(date: date));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtDisbursementRequest.Date));
    }

    /// <summary>
    ///     (EN) An empty guid for the account or the transaction is rejected on that field.<br />
    ///     (VI) Guid rỗng cho tài khoản hoặc giao dịch bị từ chối trên field đó.
    /// </summary>
    [Theory]
    [InlineData("AccountId")]
    [InlineData("TransactionId")]
    public void Disbursement_Should_Reject_An_Empty_Guid(string field)
    {
        // Arrange
        var request = field == "AccountId"
            ? Disbursement(accountId: Guid.Empty)
            : Disbursement("link", accountId: null, date: null, transactionId: Guid.Empty);

        // Act
        var result = _disbursement.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) A debt name of 200 characters is accepted and 201 is rejected on DebtName.<br />
    ///     (VI) Tên khoản 200 ký tự được chấp nhận và 201 ký tự bị từ chối trên DebtName.
    /// </summary>
    [Fact]
    public void Disbursement_Should_Accept_A_Debt_Name_Of_200_Characters_And_Reject_201()
    {
        // Act
        var accepted = _disbursement.TestValidate(Disbursement(debtName: new string('n', 200)));
        var rejected = _disbursement.TestValidate(Disbursement(debtName: new string('n', 201)));

        // Assert
        accepted.ShouldNotHaveValidationErrorFor(nameof(DebtDisbursementRequest.DebtName));
        rejected.ShouldHaveValidationErrorFor(nameof(DebtDisbursementRequest.DebtName));
    }

    /// <summary>
    ///     (EN) A valid request of a mode that lacks the one field that mode requires is rejected on that field alone:
    ///     the account or the date for create, the transaction for link.<br />
    ///     (VI) Request hợp lệ của một mode mà thiếu đúng một field mode đó bắt buộc bị từ chối chỉ trên field ấy: tài khoản
    ///     hoặc ngày cho create, giao dịch cho link.
    /// </summary>
    [Theory]
    [InlineData("create", nameof(DebtDisbursementRequest.AccountId))]
    [InlineData("create", nameof(DebtDisbursementRequest.Date))]
    [InlineData("link", nameof(DebtDisbursementRequest.TransactionId))]
    public void Disbursement_Should_Reject_A_Missing_Field_That_Its_Mode_Requires(string mode, string field)
    {
        // Arrange
        var request = mode == "create"
            ? Disbursement(mode)
            : Disbursement(mode, accountId: null, date: null, transactionId: SampleId);
        switch (field)
        {
            case nameof(DebtDisbursementRequest.AccountId):
                request.AccountId = null;
                break;
            case nameof(DebtDisbursementRequest.Date):
                request.Date = null;
                break;
            default:
                request.TransactionId = null;
                break;
        }

        // Act
        var result = _disbursement.TestValidate(request);

        // Assert
        result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(field);
    }

    /// <summary>
    ///     (EN) A request without a mode, and one without a direction, is rejected on that field alone.<br />
    ///     (VI) Request không có mode, và request không có chiều, bị từ chối chỉ trên field đó.
    /// </summary>
    [Fact]
    public void Disbursement_Should_Reject_A_Missing_Mode_Or_Direction()
    {
        // Arrange
        var withoutMode = Disbursement();
        withoutMode.Mode = null;
        var withoutDirection = Disbursement(direction: null);

        // Act
        var noMode = _disbursement.TestValidate(withoutMode);
        var noDirection = _disbursement.TestValidate(withoutDirection);

        // Assert
        noMode.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(DebtDisbursementRequest.Mode));
        noDirection.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(DebtDisbursementRequest.Direction));
    }

    // ------------------------------------------------------------------ schedule

    /// <summary>
    ///     (EN) Lists of 1 and 2400 installments are accepted; the count limit has no lower bound above zero.<br />
    ///     (VI) Danh sách 1 và 2400 kỳ được chấp nhận; giới hạn số kỳ không có cận dưới lớn hơn không.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2400)]
    public void Schedule_Should_Accept_Between_One_And_2400_Installments(int count)
    {
        // Arrange
        var request = Schedule([.. Enumerable.Range(0, count).Select(_ => Installment(100m, 10m))]);

        // Act
        var result = _schedule.TestValidate(request);

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) An empty list is valid and needs no first due date, because it only cancels the pending installments.<br />
    ///     (VI) Danh sách rỗng hợp lệ và không cần ngày hạn kỳ đầu, vì nó chỉ hủy các kỳ đang chờ.
    /// </summary>
    [Fact]
    public void Schedule_Should_Accept_An_Empty_List_Without_A_First_Due_Date()
    {
        // Act
        var result = _schedule.TestValidate(Schedule([], firstDueDate: null));

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) 2401 installments are rejected on the installments list.<br />
    ///     (VI) 2401 kỳ bị từ chối trên danh sách kỳ.
    /// </summary>
    [Fact]
    public void Schedule_Should_Reject_More_Than_2400_Installments()
    {
        // Arrange
        var request = Schedule([.. Enumerable.Range(0, 2401).Select(_ => Installment(100m, 10m))]);

        // Act
        var result = _schedule.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty();
        result.Errors.Should().OnlyContain(error => error.PropertyName.StartsWith(nameof(DebtScheduleRequest.Installments)));
    }

    /// <summary>
    ///     (EN) Installments without a first due date are rejected, and a first due date outside yyyy-MM-dd is rejected on
    ///     FirstDueDate.<br />
    ///     (VI) Có kỳ mà thiếu ngày hạn kỳ đầu thì bị từ chối, và ngày hạn kỳ đầu ngoài dạng yyyy-MM-dd bị từ chối trên
    ///     FirstDueDate.
    /// </summary>
    [Fact]
    public void Schedule_Should_Require_A_First_Due_Date_In_The_Fixed_Format_When_There_Are_Installments()
    {
        // Act
        var missing = _schedule.TestValidate(Schedule(firstDueDate: null));
        var malformed = _schedule.TestValidate(Schedule(firstDueDate: "31/01/2026"));
        var impossible = _schedule.TestValidate(Schedule(firstDueDate: "2026-02-30"));

        // Assert
        missing.IsValid.Should().BeFalse();
        malformed.ShouldHaveValidationErrorFor(nameof(DebtScheduleRequest.FirstDueDate));
        impossible.ShouldHaveValidationErrorFor(nameof(DebtScheduleRequest.FirstDueDate));
    }

    /// <summary>
    ///     (EN) The minimum day, which the database stores as -infinity, is rejected on FirstDueDate, while the day after it
    ///     is accepted.<br />
    ///     (VI) Ngày nhỏ nhất, được database lưu thành -infinity, bị từ chối trên FirstDueDate, còn ngày liền sau thì được nhận.
    /// </summary>
    [Fact]
    public void Schedule_Should_Reject_The_Minimum_Day_As_First_Due_Date()
    {
        // Act
        var minimum = _schedule.TestValidate(Schedule(firstDueDate: "0001-01-01"));
        var nextDay = _schedule.TestValidate(Schedule(firstDueDate: "0001-01-02"));

        // Assert
        minimum.ShouldHaveValidationErrorFor(nameof(DebtScheduleRequest.FirstDueDate));
        nextDay.ShouldNotHaveValidationErrorFor(nameof(DebtScheduleRequest.FirstDueDate));
    }

    /// <summary>
    ///     (EN) A direction outside borrow and lend is rejected on Direction.<br />
    ///     (VI) Chiều ngoài borrow và lend bị từ chối trên Direction.
    /// </summary>
    [Fact]
    public void Schedule_Should_Reject_A_Direction_Outside_The_Allowed_Set()
    {
        // Act
        var result = _schedule.TestValidate(Schedule(direction: "sideways"));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtScheduleRequest.Direction));
    }

    /// <summary>
    ///     (EN) The debt name and the counterparty accept 200 characters and reject 201 on their own field.<br />
    ///     (VI) Tên khoản và đối tác chấp nhận 200 ký tự và từ chối 201 ký tự trên đúng field của chúng.
    /// </summary>
    [Theory]
    [InlineData("DebtName")]
    [InlineData("DebtCounterparty")]
    public void Schedule_Should_Accept_A_Label_Of_200_Characters_And_Reject_201(string field)
    {
        // Arrange
        var atLimit = new string('l', 200);
        var overLimit = new string('l', 201);
        var accepted = field == "DebtName"
            ? Schedule(debtName: atLimit)
            : Schedule(debtCounterparty: atLimit);
        var rejected = field == "DebtName"
            ? Schedule(debtName: overLimit)
            : Schedule(debtCounterparty: overLimit);

        // Act
        var acceptedResult = _schedule.TestValidate(accepted);
        var rejectedResult = _schedule.TestValidate(rejected);

        // Assert
        acceptedResult.ShouldNotHaveValidationErrorFor(field);
        rejectedResult.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) Every bad installment is reported under its own index, the good ones stay silent, and one validation
    ///     exception carries all the errors.<br />
    ///     (VI) Mọi kỳ sai được báo dưới index của chính nó, kỳ đúng không bị báo, và một validation exception mang mọi lỗi.
    /// </summary>
    [Fact]
    public void Schedule_Should_Report_Every_Bad_Installment_Under_Its_Own_Index()
    {
        // Arrange
        var request = Schedule([
            Installment(100m, 10m), Installment(-1m, 10m), Installment(100m, 10m), Installment(100m, 10.001m)
        ]);

        // Act
        var result = _schedule.TestValidate(request);
        var thrown = Record.Exception(() => _schedule.ValidateAndThrow(request));

        // Assert
        result.Errors.Select(error => error.PropertyName).Should().BeEquivalentTo(
            new[] { "Installments[1].Principal", "Installments[3].Interest" });
        thrown.Should().BeOfType<ValidationException>().Which.Errors.Should().HaveCount(2);
    }

    /// <summary>
    ///     (EN) A negative part, more than two decimals, or a zero total in one installment is rejected under that
    ///     installment's index only.<br />
    ///     (VI) Phần âm, hơn hai chữ số thập phân hoặc tổng bằng 0 trong một kỳ bị từ chối chỉ dưới index của kỳ đó.
    /// </summary>
    [Theory]
    [InlineData(-0.01, 10)]
    [InlineData(10, -0.01)]
    [InlineData(10.001, 5)]
    [InlineData(10, 5.001)]
    [InlineData(0, 0)]
    public void Schedule_Should_Reject_A_Bad_Amount_Under_The_Index_Of_That_Installment(double principal, double interest)
    {
        // Arrange
        var request = Schedule([
            Installment(100m, 10m), Installment(100m, 10m), Installment((decimal)principal, (decimal)interest)
        ]);

        // Act
        var result = _schedule.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty();
        result.Errors.Should().OnlyContain(error => error.PropertyName.StartsWith("Installments[2]"));
    }

    /// <summary>
    ///     (EN) A request without the installment list is rejected on that list alone, while an empty list is valid.<br />
    ///     (VI) Request không có danh sách kỳ bị từ chối chỉ trên danh sách đó, trong khi danh sách rỗng là hợp lệ.
    /// </summary>
    [Fact]
    public void Schedule_Should_Reject_A_Missing_List_Of_Installments()
    {
        // Arrange
        var request = Schedule();
        request.Installments = null;

        // Act
        var result = _schedule.TestValidate(request);

        // Assert
        result.Errors.Should().ContainSingle().Which.PropertyName.Should().Be(nameof(DebtScheduleRequest.Installments));
    }

    /// <summary>
    ///     (EN) A missing item inside the list is rejected under its own index and the good items stay silent.<br />
    ///     (VI) Phần tử thiếu trong danh sách bị từ chối dưới index của chính nó và các phần tử đúng không bị báo.
    /// </summary>
    [Fact]
    public void Schedule_Should_Reject_A_Missing_Installment_Under_Its_Own_Index()
    {
        // Arrange
        var request = Schedule();
        request.Installments = [Installment(100m, 10m), null!, Installment(100m, 10m)];

        // Act
        var result = _schedule.TestValidate(request);

        // Assert
        result.Errors.Should().NotBeEmpty();
        result.Errors.Should().OnlyContain(error => error.PropertyName.StartsWith("Installments[1]"));
    }

    // ------------------------------------------------------------------ installment adjustment

    /// <summary>
    ///     (EN) A positive total with parts of at least zero and a reason of 1 to 500 characters is accepted.<br />
    ///     (VI) Tổng dương với các phần từ 0 trở lên và lý do từ 1 đến 500 ký tự được chấp nhận.
    /// </summary>
    [Theory]
    [MemberData(nameof(PositiveTotals))]
    public void Adjust_Should_Accept_A_Positive_Total_With_A_Reason(decimal principal, decimal interest)
    {
        // Act
        var result = _adjust.TestValidate(Adjust(principal, interest, new string('r', 500)));

        // Assert
        result.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) A missing, empty or blank reason is rejected on Reason.<br />
    ///     (VI) Lý do thiếu, rỗng hoặc chỉ có khoảng trắng bị từ chối trên Reason.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Adjust_Should_Reject_A_Blank_Reason(string? reason)
    {
        // Act
        var result = _adjust.TestValidate(Adjust(800m, 50m, reason!));

        // Assert
        result.ShouldHaveValidationErrorFor(nameof(DebtInstallmentAdjustRequest.Reason));
    }

    /// <summary>
    ///     (EN) A reason of 501 characters is rejected on Reason while 500 is accepted.<br />
    ///     (VI) Lý do 501 ký tự bị từ chối trên Reason trong khi 500 ký tự được chấp nhận.
    /// </summary>
    [Fact]
    public void Adjust_Should_Reject_A_Reason_Of_501_Characters_And_Accept_500()
    {
        // Act
        var accepted = _adjust.TestValidate(Adjust(800m, 50m, new string('r', 500)));
        var rejected = _adjust.TestValidate(Adjust(800m, 50m, new string('r', 501)));

        // Assert
        accepted.ShouldNotHaveValidationErrorFor(nameof(DebtInstallmentAdjustRequest.Reason));
        rejected.ShouldHaveValidationErrorFor(nameof(DebtInstallmentAdjustRequest.Reason));
    }

    /// <summary>
    ///     (EN) A negative principal or interest is rejected on its own field.<br />
    ///     (VI) Gốc hoặc lãi âm bị từ chối ngay trên field của nó.
    /// </summary>
    [Theory]
    [MemberData(nameof(NegativeParts))]
    public void Adjust_Should_Reject_A_Negative_Part(decimal principal, decimal interest, string field)
    {
        // Act
        var result = _adjust.TestValidate(Adjust(principal, interest, "Rate change"));

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) More than two decimals are rejected on the field that carries them.<br />
    ///     (VI) Hơn hai chữ số thập phân bị từ chối trên field mang chúng.
    /// </summary>
    [Theory]
    [MemberData(nameof(TooManyDecimals))]
    public void Adjust_Should_Reject_More_Than_Two_Decimals(decimal principal, decimal interest, string field)
    {
        // Act
        var result = _adjust.TestValidate(Adjust(principal, interest, "Rate change"));

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) Principal and interest that are both zero are rejected.<br />
    ///     (VI) Gốc và lãi cùng bằng 0 bị từ chối.
    /// </summary>
    [Fact]
    public void Adjust_Should_Reject_A_Zero_Total()
    {
        // Act
        var result = _adjust.TestValidate(Adjust(0m, 0m, "Rate change"));

        // Assert
        result.IsValid.Should().BeFalse();
    }

    // ------------------------------------------------------------------ labels

    /// <summary>
    ///     (EN) Labels of 200 characters are accepted and a missing counterparty is accepted.<br />
    ///     (VI) Nhãn 200 ký tự được chấp nhận và đối tác để trống cũng được chấp nhận.
    /// </summary>
    [Fact]
    public void Labels_Should_Accept_Labels_Of_200_Characters_And_A_Missing_Counterparty()
    {
        // Act
        var full = _labels.TestValidate(Labels(new string('l', 200), new string('l', 200)));
        var withoutCounterparty = _labels.TestValidate(Labels("Car loan", null));

        // Assert
        full.ShouldNotHaveAnyValidationErrors();
        withoutCounterparty.ShouldNotHaveAnyValidationErrors();
    }

    /// <summary>
    ///     (EN) A label of 201 characters is rejected on its own field.<br />
    ///     (VI) Nhãn 201 ký tự bị từ chối trên đúng field của nó.
    /// </summary>
    [Theory]
    [InlineData("DebtName")]
    [InlineData("DebtCounterparty")]
    public void Labels_Should_Reject_A_Label_Of_201_Characters(string field)
    {
        // Arrange
        var overLimit = new string('l', 201);
        var request = field == "DebtName" ? Labels(overLimit, "Bank A") : Labels("Car loan", overLimit);

        // Act
        var result = _labels.TestValidate(request);

        // Assert
        result.ShouldHaveValidationErrorFor(field);
    }

    /// <summary>
    ///     (EN) A missing, empty or blank debt name is rejected on DebtName alone with the required-name message.<br />
    ///     (VI) Tên khoản thiếu, rỗng hoặc chỉ có khoảng trắng bị từ chối chỉ trên DebtName với message bắt buộc có tên.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Labels_Should_Reject_A_Blank_Debt_Name(string? debtName)
    {
        // Act
        var result = _labels.TestValidate(Labels(debtName!, "Bank A"));

        // Assert
        var error = result.Errors.Should().ContainSingle().Subject;
        error.PropertyName.Should().Be(nameof(DebtLabelsRequest.DebtName));
        error.ErrorMessage.Should().Be(CoreFinanceMessages.DebtNameRequired);
    }

    // ------------------------------------------------------------------ message

    /// <summary>
    ///     (EN) Every rejection carries a message, because the controller returns the first one to the caller.<br />
    ///     (VI) Mọi lần từ chối đều có message, vì controller trả message đầu tiên cho người gọi.
    /// </summary>
    [Fact]
    public void Every_Validator_Should_Give_Every_Rejection_A_Message()
    {
        // Act
        var results = new[]
        {
            _payment.Validate(Payment(mode: "unknown", principal: -1m, paymentDate: "bad")).Errors,
            _disbursement.Validate(Disbursement(mode: "unknown", amount: 0m, date: "bad")).Errors,
            _schedule.Validate(Schedule([Installment(-1m, 0m)], direction: "sideways", firstDueDate: "bad")).Errors,
            _adjust.Validate(Adjust(0m, 0m, "")).Errors,
            _labels.Validate(Labels(new string('l', 201), new string('l', 201))).Errors
        };

        // Assert
        results.Should().OnlyContain(errors => errors.Count > 0);
        results.SelectMany(errors => errors).Should().OnlyContain(error => !string.IsNullOrWhiteSpace(error.ErrorMessage));
    }

    // ------------------------------------------------------------------ builders

    private static DebtPaymentRecordRequest Payment(string? mode = "create", string? direction = "borrow",
        decimal principal = 800m, decimal interest = 50m, Guid? accountId = default, string? paymentDate = "2026-11-23",
        Guid? transactionId = null, Guid? installmentId = null, string? debtName = "Car loan") => new()
    {
        Mode = mode!,
        Direction = direction,
        Principal = principal,
        Interest = interest,
        AccountId = accountId == default && mode == "create" ? SampleId : accountId,
        PaymentDate = paymentDate,
        TransactionId = transactionId,
        InstallmentId = installmentId,
        DebtName = debtName
    };

    private static DebtDisbursementRequest Disbursement(string? mode = "create", string? direction = "borrow",
        decimal amount = 5000m, Guid? accountId = default, string? date = "2026-11-23", Guid? transactionId = null,
        string? debtName = "Car loan") => new()
    {
        Mode = mode!,
        Direction = direction,
        Amount = amount,
        AccountId = accountId == default && mode == "create" ? SampleId : accountId,
        Date = date,
        TransactionId = transactionId,
        DebtName = debtName
    };

    private static DebtScheduleRequest Schedule(IEnumerable<DebtScheduleInstallmentRequest>? installments = null,
        string? direction = "borrow", string? firstDueDate = "2026-01-31", string? debtName = "Car loan",
        string? debtCounterparty = "Bank A") => new()
    {
        Direction = direction!,
        FirstDueDate = firstDueDate,
        DebtName = debtName,
        DebtCounterparty = debtCounterparty,
        Installments = [.. installments ?? new[] { Installment(100m, 10m) }]
    };

    private static DebtScheduleInstallmentRequest Installment(decimal principal, decimal interest) =>
        new() { Principal = principal, Interest = interest };

    private static DebtInstallmentAdjustRequest Adjust(decimal principal, decimal interest, string reason) =>
        new() { Principal = principal, Interest = interest, Reason = reason };

    private static DebtLabelsRequest Labels(string debtName, string? debtCounterparty) =>
        new() { DebtName = debtName, DebtCounterparty = debtCounterparty };
}
