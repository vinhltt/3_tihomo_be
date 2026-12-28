using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using PlanningInvestment.Application.DTOs.Debt;
using PlanningInvestment.Application.Exceptions;
using PlanningInvestment.Application.Interfaces;
using PlanningInvestment.Application.Services;
using PlanningInvestment.Domain.Entities;
using PlanningInvestment.Domain.Enums;
using PlanningInvestment.Infrastructure.CoreFinance;

namespace PlanningInvestment.Application.Tests;

/// <summary>
///     Debt rules that need no database, and how answers of CoreFinance are read. (EN)<br />
///     Quy tắc khoản nợ không cần database, và cách đọc câu trả lời của CoreFinance. (VI)
/// </summary>
public class DebtServiceTests
{
    // ------------------------------------------------------------------ money and rates

    [Theory]
    [InlineData("0.01")]
    [InlineData("10.50")]
    [InlineData("10.500")]
    [InlineData("9999999999999999.99")]
    public void RequirePositive_Should_Return_The_Amount_Unchanged_When_The_Columns_Can_Hold_It(string amount)
    {
        DebtMoneyRules.RequirePositive(Number(amount), "Amount").Should().Be(Number(amount));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("-0.01")]
    [InlineData("0.001")]
    [InlineData("10.005")]
    [InlineData("10000000000000000")]
    [InlineData("79228162514264337593543950335")]
    public void RequirePositive_Should_Refuse_And_Never_Round_When_The_Amount_Is_Not_Allowed(string? amount)
    {
        var act = () => DebtMoneyRules.RequirePositive(amount == null ? null : Number(amount), "Amount");

        act.Should().Throw<DebtRuleException>().Which.Code.Should().Be(DebtErrorCodes.InvalidRequest);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("8.75")]
    [InlineData("99.99")]
    [InlineData("100")]
    public void RequireRate_Should_Accept_The_Rate_When_It_Is_From_0_To_100_With_Two_Decimals(string? rate)
    {
        decimal? value = rate == null ? null : Number(rate);

        DebtMoneyRules.RequireRate(value).Should().Be(value);
    }

    [Theory]
    [InlineData("8.755")]
    [InlineData("-1")]
    [InlineData("-0.01")]
    [InlineData("100.01")]
    [InlineData("1000")]
    public void RequireRate_Should_Refuse_The_Rate_When_It_Is_Out_Of_Range_Or_Too_Precise(string rate)
    {
        var act = () => DebtMoneyRules.RequireRate(Number(rate));

        act.Should().Throw<DebtRuleException>().Which.Code.Should().Be(DebtErrorCodes.InvalidRequest);
    }

    [Theory]
    [InlineData("0.01", "100", true)]
    [InlineData("100", "100", true)]
    [InlineData("100.01", "100", false)]
    [InlineData("0", "100", false)]
    [InlineData("-1", "100", false)]
    [InlineData("10.005", "100", false)]
    public void RequireInitialBalance_Should_Require_A_Value_Above_Zero_Up_To_The_Original_Amount(string initial,
        string original, bool allowed)
    {
        var act = () => DebtMoneyRules.RequireInitialBalance(Number(initial), Number(original));

        if (allowed) act.Should().NotThrow().Which.Should().Be(Number(initial));
        else act.Should().Throw<DebtRuleException>().Which.Code.Should().Be(DebtErrorCodes.InvalidRequest);
    }

    // ------------------------------------------------------------------ request

    [Fact]
    public void RequireType_Should_Keep_Lending_Apart_From_Borrowing_And_Allow_Other_Both_Ways()
    {
        var borrowed = Enum.GetValues<DebtType>().Where(type => Accepts(type, DebtDirection.Borrow));
        var lent = Enum.GetValues<DebtType>().Where(type => Accepts(type, DebtDirection.Lend));

        borrowed.Should().BeEquivalentTo([
            DebtType.CreditCard, DebtType.PersonalLoan, DebtType.Mortgage, DebtType.CarLoan, DebtType.StudentLoan,
            DebtType.BusinessLoan, DebtType.Other
        ]);
        lent.Should().BeEquivalentTo([DebtType.PersonalLending, DebtType.Other]);
        Accepts(null, DebtDirection.Borrow).Should().BeFalse();
        Accepts((DebtType)99, DebtDirection.Borrow).Should().BeFalse();

        static bool Accepts(DebtType? type, DebtDirection direction)
        {
            try
            {
                return DebtRequestRules.RequireType(type, direction) == type;
            }
            catch (DebtRuleException)
            {
                return false;
            }
        }
    }

    [Theory]
    [InlineData(DebtDirection.Borrow, "borrow")]
    [InlineData(DebtDirection.Lend, "lend")]
    public void ToDisbursement_Should_Disburse_The_Original_Amount_In_The_Direction_Of_The_Debt(DebtDirection direction,
        string expected)
    {
        Guid accountId = Guid.NewGuid(), transactionId = Guid.NewGuid();
        var debt = new Debt
        {
            Name = "Loan", Direction = direction, OriginalAmount = 500.25m, InitialBalance = 300, StartDate = new DateOnly(2026, 3, 9)
        };

        DebtRequestRules.ToDisbursement(debt, new DebtDisbursementInput
            {
                Mode = "create", AccountId = accountId, TransactionId = transactionId
            })
            .Should().Be(new CoreFinanceDisbursementRequest("create", expected, 500.25m, accountId, "2026-03-09", null, "Loan"));
        DebtRequestRules.ToDisbursement(debt, new DebtDisbursementInput
            {
                Mode = "create", AccountId = accountId, Date = new DateOnly(2026, 1, 2)
            })
            .Date.Should().Be("2026-01-02");
        DebtRequestRules.ToDisbursement(debt, new DebtDisbursementInput
            {
                Mode = "link", AccountId = accountId, TransactionId = transactionId
            })
            .Should().Be(new CoreFinanceDisbursementRequest("link", expected, 500.25m, null, null, transactionId, "Loan"));
    }

    // ------------------------------------------------------------------ operation × status × pending operation

    public static TheoryData<DebtOperation, DebtStatus, DebtPendingOperation> Cells()
    {
        var cells = new TheoryData<DebtOperation, DebtStatus, DebtPendingOperation>();
        foreach (var operation in Enum.GetValues<DebtOperation>())
        foreach (var status in Enum.GetValues<DebtStatus>())
        foreach (var slot in Enum.GetValues<DebtPendingOperation>())
            cells.Add(operation, status, slot);
        return cells;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void EnsureAllowed_Should_Follow_The_Table_When_An_Operation_Meets_A_Status_And_A_Pending_Operation(
        DebtOperation operation, DebtStatus status, DebtPendingOperation slot)
    {
        var debt = new Debt { PendingOperation = slot };
        debt.MoveTo(status);
        var statuses = operation switch
        {
            DebtOperation.RecordPayment => "Active",
            DebtOperation.ApplyPayment => "Active",
            DebtOperation.ApplyCountedPayment => "Active Settled",
            DebtOperation.CancelPayment => "Active Settled",
            DebtOperation.FinishCancellation => "Active Settled",
            DebtOperation.WriteSchedule => "Active",
            DebtOperation.AdjustInstallment => "Active",
            DebtOperation.Edit => "Active Settled Closed",
            DebtOperation.EditAmounts => "Active",
            DebtOperation.Close => "Active Settled",
            DebtOperation.Delete => "Provisioning Active Closed",
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var slotNeeded = operation == DebtOperation.FinishCancellation ? "Cancelling" : "None";
        var expected = !statuses.Split(' ').Contains(status.ToString()) ? "DEBT_INVALID_STATE"
            : slot.ToString() != slotNeeded ? "DEBT_BUSY"
            : null;

        var act = () => DebtOperationRules.EnsureAllowed(debt, operation);

        if (expected == null)
        {
            act.Should().NotThrow();
            return;
        }

        var refusal = act.Should().Throw<DebtRuleException>().Which;
        refusal.Code.Should().Be(expected);
        refusal.Failure.Should().Be(DebtRuleFailure.Conflict);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(59, 1)]
    [InlineData(59.4, 1)]
    [InlineData(60, null)]
    [InlineData(61, null)]
    public void EnsureOldEnoughToCancel_Should_Refuse_With_The_Remaining_Seconds_Before_60_Seconds(double age, int? remaining)
    {
        var now = new DateTime(2026, 11, 24, 3, 0, 0, DateTimeKind.Utc);

        var act = () => DebtOperationRules.EnsureOldEnoughToCancel(now.AddSeconds(-age), now);

        if (remaining == null)
        {
            act.Should().NotThrow();
            return;
        }

        var refusal = act.Should().Throw<DebtRuleException>().Which;
        refusal.Code.Should().Be("DEBT_CANCEL_TOO_EARLY");
        refusal.Message.Should().Contain($"{remaining} ");
    }

    // ------------------------------------------------------------------ answers of CoreFinance

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(409)]
    public async Task Client_Should_Report_A_Refusal_When_CoreFinance_Answers_With_Its_Error_Contract(int status)
    {
        var client = Client((HttpStatusCode)status, """{"code":"some_code","message":"some message"}""");

        var refusal = (await client.Invoking(c => c.CloseAsync(Guid.NewGuid())).Should()
            .ThrowAsync<CoreFinanceRejectedException>()).Which;

        refusal.StatusCode.Should().Be(status);
        refusal.Code.Should().Be("some_code");
        refusal.Message.Should().Be("some message");
    }

    [Fact]
    public async Task Client_Should_Report_A_Refusal_When_CoreFinance_Answers_That_The_Date_Is_Before_The_Start_Of_The_Account()
    {
        var client = Client(HttpStatusCode.Conflict, """{"code":"transaction_before_init_date","message":"before 2026-02-03"}""");
        var payment = new CoreFinancePaymentRequest("create", "borrow", 10.5m, 0m, Guid.NewGuid(), "2026-02-02", null, null, "Loan");

        foreach (var call in new Func<Task>[]
                 {
                     () => client.RecordPaymentAsync(Guid.NewGuid(), Guid.NewGuid(), payment),
                     () => client.RecordDisbursementAsync(Guid.NewGuid(), AnyDisbursement())
                 })
        {
            var refusal = (await call.Should().ThrowAsync<CoreFinanceRejectedException>()).Which;
            (refusal.StatusCode, refusal.Code, refusal.Message).Should().Be((409, "transaction_before_init_date", "before 2026-02-03"));
        }
    }

    [Theory]
    [InlineData(400, "")]
    [InlineData(404, "")]
    [InlineData(404, "<html>not found</html>")]
    [InlineData(409, "{}")]
    [InlineData(409, """{"code":""}""")]
    [InlineData(409, """{"code":null,"message":"m"}""")]
    [InlineData(401, """{"code":"some_code","message":"m"}""")]
    [InlineData(403, """{"code":"some_code","message":"m"}""")]
    [InlineData(307, "")]
    [InlineData(408, "")]
    [InlineData(500, """{"code":"persistence_error","message":"m"}""")]
    [InlineData(502, "")]
    [InlineData(503, "")]
    public async Task Client_Should_Report_An_Unknown_Outcome_When_The_Answer_Is_Not_A_Clear_Refusal(int status, string body)
    {
        var client = Client((HttpStatusCode)status, body);

        await client.Invoking(c => c.CloseAsync(Guid.NewGuid())).Should().ThrowAsync<CoreFinanceUnknownException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("<html></html>")]
    [InlineData("""{"transactionId":"0198e1c2-0000-7000-8000-000000000001","date":"2026-01-02"}""")]
    [InlineData("""{"transactionId":"0198e1c2-0000-7000-8000-000000000001","date":"2026-01-02","amount":1,"origin":null}""")]
    public async Task Client_Should_Report_An_Unknown_Outcome_When_A_Success_Cannot_Be_Read(string body)
    {
        var client = Client(HttpStatusCode.OK, body);

        await client.Invoking(c => c.RecordDisbursementAsync(Guid.NewGuid(), AnyDisbursement())).Should()
            .ThrowAsync<CoreFinanceUnknownException>();
    }

    [Fact]
    public async Task Client_Should_Report_An_Unknown_Outcome_When_The_Call_Times_Out_Or_The_Connection_Breaks()
    {
        Exception[] failures = [new TaskCanceledException(), new HttpRequestException("broken"), new IOException("cut")];
        foreach (var failure in failures)
        {
            var client = new CoreFinanceDebtClient(Http(_ => throw failure));

            await client.Invoking(c => c.DeleteAsync(Guid.NewGuid())).Should().ThrowAsync<CoreFinanceUnknownException>();
        }
    }

    [Fact]
    public async Task Client_Should_Call_The_Contract_And_Read_The_Disbursement()
    {
        var debtId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var calls = new List<string>();
        var client = new CoreFinanceDebtClient(Http(request =>
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            calls.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {body}".Trim());
            return Answer(HttpStatusCode.OK,
                """{"transactionId":"0198e1c2-0000-7000-8000-000000000001","date":"2026-01-02","amount":10.5,"origin":"created"}""");
        }));

        var disbursement = await client.RecordDisbursementAsync(debtId, AnyDisbursement());
        await client.GetDisbursementAsync(debtId);
        await client.DeleteAsync(debtId);
        await client.CloseAsync(debtId);
        await client.ReleasePaymentAsync(debtId, paymentId);
        await client.UpdateLabelsAsync(debtId, new CoreFinanceLabels("Loan", "Bank"));

        disbursement.Should().Be(new CoreFinanceDisbursement(Guid.Parse("0198e1c2-0000-7000-8000-000000000001"),
            new DateOnly(2026, 1, 2), 10.5m, "created"));
        calls.Should().Equal(
            $"POST /internal/debt/{debtId}/disbursement " + JsonSerializer.Serialize(AnyDisbursement(), JsonSerializerOptions.Web),
            $"GET /internal/debt/{debtId}/disbursement",
            $"DELETE /internal/debt/{debtId}",
            $"POST /internal/debt/{debtId}/close",
            $"POST /internal/debt/{debtId}/payments/{paymentId}/release",
            $"PUT /internal/debt/{debtId}/labels " + """{"debtName":"Loan","debtCounterparty":"Bank"}""");
    }

    [Fact]
    public async Task Client_Should_Return_No_Disbursement_Only_When_CoreFinance_Says_There_Is_None()
    {
        (await Client(HttpStatusCode.NotFound, """{"code":"debt_disbursement_not_found","message":"m"}""")
            .GetDisbursementAsync(Guid.NewGuid())).Should().BeNull();

        await Client(HttpStatusCode.NotFound, """{"code":"other","message":"m"}""")
            .Invoking(c => c.GetDisbursementAsync(Guid.NewGuid())).Should().ThrowAsync<CoreFinanceRejectedException>();
        await Client(HttpStatusCode.NotFound, "")
            .Invoking(c => c.GetDisbursementAsync(Guid.NewGuid())).Should().ThrowAsync<CoreFinanceUnknownException>();
    }

    [Theory]
    [InlineData("Bearer abc.def.ghi", "Bearer abc.def.ghi")]
    [InlineData(null, null)]
    public async Task Handler_Should_Forward_The_Inbound_Authorization_And_Nothing_Else(string? inbound, string? expected)
    {
        var context = new DefaultHttpContext();
        if (inbound != null) context.Request.Headers.Authorization = inbound;
        context.Request.Headers.Cookie = "session=1";
        context.Request.Headers["X-Custom"] = "1";
        HttpRequestMessage? sent = null;
        using var http = new HttpClient(new BearerTokenForwardingHandler(new HttpContextAccessor { HttpContext = context })
        {
            InnerHandler = new StubHandler(request =>
            {
                sent = request;
                return Answer(HttpStatusCode.OK, "true");
            })
        });

        await http.GetAsync("http://localhost/anything");

        sent!.Headers.Authorization?.ToString().Should().Be(expected);
        sent.Headers.Select(header => header.Key).Should().BeEquivalentTo(expected == null ? [] : new[] { "Authorization" });
    }

    private static decimal Number(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static CoreFinanceDisbursementRequest AnyDisbursement() =>
        new("create", "borrow", 10.5m, Guid.Parse("0198e1c2-0000-7000-8000-000000000002"), "2026-01-02", null, "Loan");

    private static CoreFinanceDebtClient Client(HttpStatusCode status, string body) => new(Http(_ => Answer(status, body)));

    private static HttpClient Http(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new StubHandler(respond)) { BaseAddress = new Uri("http://localhost") };

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
