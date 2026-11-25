using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using PlanningInvestment.Application.DTOs.DebtPayment;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Application.Services;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;
using PlanningInvestment.Infrastructure.CoreFinance;

namespace PlanningInvestment.Application.Tests;

/// <summary>
///     Payment rules that need no database. (EN)<br />
///     Quy tắc thanh toán không cần database. (VI)
/// </summary>
public class DebtPaymentServiceTests
{
    private static readonly Guid DebtId = Guid.NewGuid();
    private static readonly Guid Key = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    [Theory]
    [InlineData("100", "0")]
    [InlineData("0", "0.01")]
    [InlineData("0.50", "0.25")]
    [InlineData("9999999999999999.99", "0")]
    [InlineData(null, "5")]
    [InlineData("5", null)]
    public void ToPayment_Should_Keep_The_Amounts_When_They_Are_Not_Negative_And_Not_Both_Zero(string? principal, string? interest)
    {
        var request = NewCreate();
        request.Principal = Number(principal);
        request.Interest = Number(interest);

        var payment = DebtPaymentRules.ToPayment(DebtId, request);

        (payment.Principal, payment.Interest).Should().Be((Number(principal) ?? 0, Number(interest) ?? 0));
        (payment.DebtId, payment.Status, payment.ClientIdempotencyKey, payment.CountedInInitialBalance)
            .Should().Be((DebtId, DebtPaymentStatus.Pending, Key, false));
        (payment.AccountId, payment.PaymentDate, payment.TransactionId)
            .Should().Be((request.AccountId, new DateOnly(2026, 2, 3), null));
        payment.Id.Should().NotBe(Guid.Empty).And.NotBe(Key);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData(null, null)]
    [InlineData("-1", "2")]
    [InlineData("2", "-1")]
    [InlineData("0.505", "0")]
    [InlineData("1", "0.001")]
    [InlineData("10000000000000000", "0")]
    [InlineData("9999999999999999.99", "0.01")]
    public void ToPayment_Should_Refuse_And_Never_Round_When_The_Amounts_Are_Not_Allowed(string? principal, string? interest)
    {
        foreach (var request in new DebtPaymentRequest[] { NewCreate(), NewLink() })
        {
            request.Principal = Number(principal);
            request.Interest = Number(interest);

            ShouldBeInvalid(request);
        }
    }

    [Fact]
    public void ToPayment_Should_Refuse_When_A_Required_Field_Is_Missing()
    {
        foreach (var empty in new Guid?[] { null, Guid.Empty })
        {
            ShouldBeInvalid(With(NewCreate(), request => request.ClientIdempotencyKey = empty));
            ShouldBeInvalid(With(NewCreate(), request => request.AccountId = empty));
            ShouldBeInvalid(With(NewLink(), request => request.ClientIdempotencyKey = empty));
            ShouldBeInvalid(With(NewLink(), request => request.TransactionId = empty));
        }

        foreach (var date in new DateOnly?[] { null, DateOnly.MinValue, DateOnly.MaxValue })
            ShouldBeInvalid(With(NewCreate(), request => request.PaymentDate = date));
        ShouldBeInvalid(With(NewLink(), request => request.CountedInInitialBalance = null));
    }

    [Fact]
    public void ToPayment_Should_Refuse_An_Installment_Only_When_The_Principal_Is_Counted_In_The_Initial_Balance()
    {
        ShouldBeInvalid(With(NewLink(), request =>
        {
            request.CountedInInitialBalance = true;
            request.InstallmentId = Other;
        }));

        var payment = DebtPaymentRules.ToPayment(DebtId, With(NewLink(), request => request.InstallmentId = Other));
        (payment.ExpectedTransactionId, payment.CountedInInitialBalance, payment.AccountId, payment.PaymentDate)
            .Should().Be((Other, false, null, null));
    }

    [Fact]
    public void IsSameAttempt_Should_Compare_Everything_The_Client_Sent()
    {
        var create = NewCreate();
        var link = NewLink();
        var differences = new (DebtPaymentRequest Request, Action<DebtPaymentRequest> Change)[]
        {
            (create, request => request.Principal = 101),
            (create, request => request.Interest = 6),
            (create, request => request.InstallmentId = Other),
            (create, request => ((DebtPaymentCreateRequest)request).AccountId = Other),
            (create, request => ((DebtPaymentCreateRequest)request).PaymentDate = new DateOnly(2026, 2, 4)),
            (link, request => request.Principal = 101),
            (link, request => request.Interest = 6),
            (link, request => request.InstallmentId = Other),
            (link, request => ((DebtPaymentLinkRequest)request).TransactionId = Other),
            (link, request => ((DebtPaymentLinkRequest)request).CountedInInitialBalance = true)
        };

        foreach (var (request, change) in differences)
        {
            var recorded = ToPayment(DebtId, request);
            DebtPaymentRules.IsSameAttempt(recorded, ToPayment(DebtId, request)).Should().BeTrue();
            DebtPaymentRules.IsSameAttempt(recorded, ToPayment(Other, request)).Should().BeFalse();
            DebtPaymentRules.IsSameAttempt(recorded, ToPayment(DebtId, With(Copy(request), change))).Should().BeFalse();
        }

        DebtPaymentRules.IsSameAttempt(ToPayment(DebtId, create), ToPayment(DebtId, link)).Should().BeFalse();
        DebtPaymentRules.IsSameAttempt(ToPayment(DebtId, link), ToPayment(DebtId, create)).Should().BeFalse();
    }

    [Fact]
    public void IsSameAttempt_Should_Ignore_What_CoreFinance_Filled_In_Later()
    {
        var created = ToPayment(DebtId, NewCreate());
        created.TransactionId = Other;
        created.Status = DebtPaymentStatus.Applied;
        var linked = ToPayment(DebtId, NewLink());
        linked.PaymentDate = new DateOnly(2026, 1, 20);
        linked.Status = DebtPaymentStatus.Cancelled;

        DebtPaymentRules.IsSameAttempt(created, ToPayment(DebtId, NewCreate())).Should().BeTrue();
        DebtPaymentRules.IsSameAttempt(linked, ToPayment(DebtId, NewLink())).Should().BeTrue();
    }

    [Theory]
    [InlineData(DebtDirection.Borrow, "borrow")]
    [InlineData(DebtDirection.Lend, "lend")]
    public void ToCoreFinance_Should_Rebuild_The_Same_Call_From_The_Stored_Row(DebtDirection direction, string expected)
    {
        var debt = new Debt { Name = "Loan", Direction = direction };
        var created = ToPayment(DebtId, With(NewCreate(), request => request.InstallmentId = Other));
        var linked = ToPayment(DebtId, NewLink());
        var counted = ToPayment(DebtId, With(NewLink(), request => request.CountedInInitialBalance = true));

        DebtPaymentRules.ToCoreFinance(debt, created).Should().Be(new CoreFinancePaymentRequest("create", expected, 100, 5,
            created.AccountId, "2026-02-03", null, Other, "Loan"));
        DebtPaymentRules.ToCoreFinance(debt, linked).Should().Be(new CoreFinancePaymentRequest("link", expected, 100, 5,
            null, null, linked.TransactionId, null, "Loan"));
        DebtPaymentRules.ToCoreFinance(debt, counted).Should().Be(new CoreFinancePaymentRequest("countedInInitialBalance",
            expected, 100, 5, null, null, counted.TransactionId, null, "Loan"));

        created.TransactionId = Other;
        linked.PaymentDate = new DateOnly(2026, 1, 20);
        DebtPaymentRules.ToCoreFinance(debt, created).TransactionId.Should().BeNull("a new payment is only known by its reference");
        DebtPaymentRules.ToCoreFinance(debt, linked).PaymentDate.Should().BeNull("the day of a linked payment comes from CoreFinance");
    }

    [Fact]
    public void ApplyOperation_Should_Tell_A_Counted_Payment_Apart()
    {
        DebtPaymentRules.ApplyOperation(new DebtPayment()).Should().Be(DebtOperation.ApplyPayment);
        DebtPaymentRules.ApplyOperation(new DebtPayment { CountedInInitialBalance = true }).Should().Be(DebtOperation.ApplyCountedPayment);
    }

    [Fact]
    public async Task Client_Should_Call_The_Payment_Contract_And_Read_The_Transaction()
    {
        var paymentId = Guid.NewGuid();
        var body = new CoreFinancePaymentRequest("create", "borrow", 100, 5.25m, Other, "2026-02-03", null, null, "Loan");
        var calls = new List<string>();
        var client = new CoreFinanceDebtClient(new HttpClient(new StubHandler(request =>
        {
            calls.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {request.Content?.ReadAsStringAsync().GetAwaiter().GetResult()}".Trim());
            return """{"transactionId":"0198e1c2-0000-7000-8000-000000000001","paymentDate":"2026-02-03","amount":105.25}""";
        })) { BaseAddress = new Uri("http://localhost") });

        var recorded = await client.RecordPaymentAsync(DebtId, paymentId, body);
        await client.SettleAsync(DebtId);
        await client.RestoreAsync(DebtId);

        recorded.Should().Be(new CoreFinancePayment(Guid.Parse("0198e1c2-0000-7000-8000-000000000001"), new DateOnly(2026, 2, 3)));
        calls.Should().Equal(
            $"POST /internal/debt/{DebtId}/payments/{paymentId}/record " + JsonSerializer.Serialize(body, JsonSerializerOptions.Web),
            $"POST /internal/debt/{DebtId}/settle",
            $"POST /internal/debt/{DebtId}/restore");
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"transactionId":"0198e1c2-0000-7000-8000-000000000001"}""")]
    [InlineData("""{"paymentDate":"2026-02-03"}""")]
    public async Task Client_Should_Report_An_Unknown_Outcome_When_The_Recorded_Transaction_Cannot_Be_Read(string answer)
    {
        var client = new CoreFinanceDebtClient(new HttpClient(new StubHandler(_ => answer)) { BaseAddress = new Uri("http://localhost") });

        await client.Invoking(c => c.RecordPaymentAsync(DebtId, Other,
                new CoreFinancePaymentRequest("create", "borrow", 1, 0, Other, "2026-02-03", null, null, "Loan")))
            .Should().ThrowAsync<CoreFinanceUnknownException>();
    }

    private static DebtPaymentCreateRequest NewCreate() => new()
    {
        Principal = 100, Interest = 5, ClientIdempotencyKey = Key, AccountId = Key, PaymentDate = new DateOnly(2026, 2, 3)
    };

    private static DebtPaymentLinkRequest NewLink() => new()
    {
        Principal = 100, Interest = 5, ClientIdempotencyKey = Key, TransactionId = Key, CountedInInitialBalance = false
    };

    private static T With<T>(T request, Action<T> change)
    {
        change(request);
        return request;
    }

    private static DebtPaymentRequest Copy(DebtPaymentRequest request) => request is DebtPaymentCreateRequest ? NewCreate() : NewLink();

    private static DebtPayment ToPayment(Guid debtId, DebtPaymentRequest request) => request is DebtPaymentCreateRequest create
        ? DebtPaymentRules.ToPayment(debtId, create)
        : DebtPaymentRules.ToPayment(debtId, (DebtPaymentLinkRequest)request);

    private static void ShouldBeInvalid(DebtPaymentRequest request)
    {
        var act = () => ToPayment(DebtId, request);

        act.Should().Throw<DebtRuleException>().Which.Code.Should().Be(DebtErrorCodes.InvalidRequest);
    }

    private static decimal? Number(string? value) => value == null ? null : decimal.Parse(value, CultureInfo.InvariantCulture);

    private sealed class StubHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
            });
    }
}
