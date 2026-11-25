using System.Globalization;
using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;

namespace PlanningInvestment.Application.Services;

/// <summary>
///     Payment rules that need no stored data, and the CoreFinance call of a stored payment. (EN)<br />
///     Quy tắc thanh toán không cần dữ liệu đang lưu, và lời gọi CoreFinance của thanh toán đang lưu. (VI)
/// </summary>
public static class DebtPaymentRules
{
    /// <summary>
    ///     Builds the pending payment of a request with a new transaction. (EN)<br />
    ///     Dựng thanh toán chờ từ yêu cầu dùng giao dịch mới. (VI)
    /// </summary>
    public static DebtPayment ToPayment(Guid debtId, DebtPaymentCreateRequest request)
    {
        var payment = NewPayment(debtId, request);
        payment.AccountId = RequireId(request.AccountId, nameof(request.AccountId));
        // The two ends of the calendar are stored as infinity.
        if (request.PaymentDate is not { } date || date == DateOnly.MinValue || date == DateOnly.MaxValue)
            throw DebtRuleException.Invalid("PaymentDate is required / Ngày thanh toán là bắt buộc");
        payment.PaymentDate = date;
        return payment;
    }

    /// <summary>
    ///     Builds the pending payment of a request with an existing transaction. (EN)<br />
    ///     Dựng thanh toán chờ từ yêu cầu dùng giao dịch có sẵn. (VI)
    /// </summary>
    public static DebtPayment ToPayment(Guid debtId, DebtPaymentLinkRequest request)
    {
        var payment = NewPayment(debtId, request);
        payment.TransactionId = RequireId(request.TransactionId, nameof(request.TransactionId));
        payment.CountedInInitialBalance = request.CountedInInitialBalance ?? throw DebtRuleException.Invalid(
            "CountedInInitialBalance is required / CountedInInitialBalance là bắt buộc");
        if (payment is { CountedInInitialBalance: true, ExpectedTransactionId: not null })
            throw DebtRuleException.Invalid(
                "A payment counted in the initial balance has no installment / Thanh toán đã tính trong dư nợ ban đầu không gắn với kỳ");
        return payment;
    }

    /// <summary>
    ///     Tells whether a request repeats a recorded payment. What CoreFinance fills in later is not compared: the status,
    ///     the transaction of a new payment, and the day of a linked one. (EN)<br />
    ///     Cho biết yêu cầu có lặp lại thanh toán đã ghi không. Không so điều CoreFinance điền sau: trạng thái, giao dịch của
    ///     thanh toán tạo mới, và ngày của thanh toán liên kết. (VI)
    /// </summary>
    public static bool IsSameAttempt(DebtPayment recorded, DebtPayment attempt) =>
        recorded.DebtId == attempt.DebtId
        && recorded.Principal == attempt.Principal
        && recorded.Interest == attempt.Interest
        && recorded.AccountId == attempt.AccountId
        && recorded.ExpectedTransactionId == attempt.ExpectedTransactionId
        && recorded.CountedInInitialBalance == attempt.CountedInInitialBalance
        && (attempt.AccountId != null
            ? recorded.PaymentDate == attempt.PaymentDate
            : recorded.TransactionId == attempt.TransactionId);

    /// <summary>
    ///     Gets the operation that applies the payment. (EN)<br />
    ///     Lấy thao tác áp thanh toán. (VI)
    /// </summary>
    public static DebtOperation ApplyOperation(DebtPayment payment) =>
        payment.CountedInInitialBalance ? DebtOperation.ApplyCountedPayment : DebtOperation.ApplyPayment;

    /// <summary>
    ///     Gets the CoreFinance call of a stored payment. The row alone tells how it was recorded, so a resync sends what the
    ///     first call sent. (EN)<br />
    ///     Lấy lời gọi CoreFinance của thanh toán đang lưu. Chỉ riêng dòng này cho biết cách ghi nhận, nên lần đồng bộ lại gửi
    ///     đúng nội dung lần đầu. (VI)
    /// </summary>
    public static CoreFinancePaymentRequest ToCoreFinance(Debt debt, DebtPayment payment)
    {
        var isNew = payment.AccountId != null;
        return new CoreFinancePaymentRequest(
            payment.CountedInInitialBalance ? CoreFinanceDebtValues.ModeCountedInInitialBalance
            : isNew ? CoreFinanceDebtValues.ModeCreate
            : CoreFinanceDebtValues.ModeLink,
            debt.Direction == DebtDirection.Borrow ? CoreFinanceDebtValues.DirectionBorrow : CoreFinanceDebtValues.DirectionLend,
            payment.Principal,
            payment.Interest,
            payment.AccountId,
            isNew ? payment.PaymentDate?.ToString(CoreFinanceDebtValues.DateFormat, CultureInfo.InvariantCulture) : null,
            isNew ? null : payment.TransactionId,
            payment.ExpectedTransactionId,
            debt.Name);
    }

    private static DebtPayment NewPayment(Guid debtId, DebtPaymentRequest request)
    {
        var principal = DebtMoneyRules.RequireAmount(request.Principal ?? 0, nameof(request.Principal));
        var interest = DebtMoneyRules.RequireAmount(request.Interest ?? 0, nameof(request.Interest));
        DebtMoneyRules.RequirePositive(principal + interest, "Principal + Interest");
        return new DebtPayment
        {
            Id = Guid.CreateVersion7(),
            DebtId = debtId,
            Principal = principal,
            Interest = interest,
            Status = DebtPaymentStatus.Pending,
            ExpectedTransactionId = request.InstallmentId,
            ClientIdempotencyKey = RequireId(request.ClientIdempotencyKey, nameof(request.ClientIdempotencyKey))
        };
    }

    private static Guid RequireId(Guid? id, string field) => id is { } value && value != Guid.Empty
        ? value
        : throw DebtRuleException.Invalid($"{field} is required / {field} là bắt buộc");
}
