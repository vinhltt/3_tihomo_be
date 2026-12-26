using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using CoreFinance.Api.Consumers;
using CoreFinance.Api.Middleware;
using CoreFinance.Api.Tests.Helpers;
using CoreFinance.Application.Interfaces;
using CoreFinance.Contracts.Messages;
using FluentAssertions.Execution;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Events;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     Sends marker values through the real API host and requires logs and traces to stay free of them while requests and
///     failed import rows remain traceable. (EN)<br />
///     Gửi giá trị đánh dấu qua host API thật, yêu cầu log và trace không chứa chúng mà vẫn tra được request và dòng
///     import lỗi. (VI)
/// </summary>
[Trait("Category", "LogPrivacy")]
public class LogPrivacyTests
{
    private const string Balance = "9137421.53";
    private const string Limit = "8246310.77";
    private const string Spent = "7351209.19";
    private const string Revenue = "6462108.41";

    // Both renderings of the marker date: ISO and the invariant culture used for captured log values.
    private static readonly DateTime RowDate = new(1987, 3, 19, 0, 0, 0, DateTimeKind.Utc);

    private readonly Guid _userId = Guid.CreateVersion7();

    /// <summary>
    ///     (EN) Creating an account leaves its name, card number and balances out of logs and traces.<br />
    ///     (VI) Tạo account không để tên, số thẻ và số dư vào log và trace.
    /// </summary>
    [Fact]
    public async Task CreateAccount_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var name = Marker();
        var cardNumber = Marker();

        var traceId = await SendAsync(host, HttpMethod.Post, "/api/Account",
            AccountForm(name, cardNumber), HttpStatusCode.OK);

        AssertRequestLogged(host, traceId, HttpStatusCode.OK);
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber),
            ("initial balance", Balance), ("available limit", Limit));
    }

    /// <summary>
    ///     (EN) Updating an account leaves its new name, card number and limit out of logs and traces.<br />
    ///     (VI) Sửa account không để tên mới, số thẻ và hạn mức vào log và trace.
    /// </summary>
    [Fact]
    public async Task UpdateAccount_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var accountId = await SeedAccountAsync(host);
        var name = Marker();
        var cardNumber = Marker();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Account/{accountId}",
            AccountForm(name, cardNumber, accountId), HttpStatusCode.OK);

        AssertRequestLogged(host, traceId, HttpStatusCode.OK);
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber), ("available limit", Limit));
    }

    /// <summary>
    ///     (EN) Creating a transaction leaves its texts, amounts and balance out of logs and traces.<br />
    ///     (VI) Tạo giao dịch không để nội dung, số tiền và số dư vào log và trace.
    /// </summary>
    [Fact]
    public async Task CreateTransaction_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var accountId = await SeedAccountAsync(host);
        var description = Marker();
        var note = Marker();

        var traceId = await SendAsync(host, HttpMethod.Post, "/api/Transaction",
            TransactionForm(accountId, description, note), HttpStatusCode.OK);

        AssertRequestLogged(host, traceId, HttpStatusCode.OK);
        AssertNoLeaks(host, ("description", description), ("note", note), ("spent amount", Spent),
            ("revenue amount", Revenue), ("balance", Balance));
    }

    /// <summary>
    ///     (EN) Updating a transaction leaves its texts, amounts and balance out of logs and traces.<br />
    ///     (VI) Sửa giao dịch không để nội dung, số tiền và số dư vào log và trace.
    /// </summary>
    [Fact]
    public async Task UpdateTransaction_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var accountId = await SeedAccountAsync(host);
        var transactionId = Guid.CreateVersion7();
        using (var scope = host.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CoreFinanceDbContext>();
            context.Transactions.Add(new Transaction
            {
                Id = transactionId, UserId = _userId, AccountId = accountId, TransactionDate = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        var description = Marker();
        var note = Marker();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Transaction/{transactionId}",
            TransactionForm(accountId, description, note, transactionId), HttpStatusCode.OK);

        AssertRequestLogged(host, traceId, HttpStatusCode.OK);
        AssertNoLeaks(host, ("description", description), ("note", note), ("spent amount", Spent),
            ("revenue amount", Revenue), ("balance", Balance));
    }

    /// <summary>
    ///     (EN) A request rejected with 400 leaves the submitted values out of logs and traces.<br />
    ///     (VI) Request bị từ chối 400 không để giá trị đã gửi vào log và trace.
    /// </summary>
    [Fact]
    public async Task RejectedRequest_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var name = Marker();
        var cardNumber = Marker();

        // Only the name length rule fails.
        var traceId = await SendAsync(host, HttpMethod.Post, "/api/Account",
            AccountForm(name + new string('x', 100), cardNumber), HttpStatusCode.BadRequest);

        AssertRequestLogged(host, traceId, HttpStatusCode.BadRequest);
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber),
            ("initial balance", Balance), ("available limit", Limit));
    }

    /// <summary>
    ///     (EN) Updating an unknown account, answered with 500, leaves the submitted values out of logs and traces.<br />
    ///     (VI) Sửa account không tồn tại, trả 500, không để giá trị đã gửi vào log và trace.
    /// </summary>
    [Fact]
    public async Task FailedRequest_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var accountId = Guid.CreateVersion7();
        var name = Marker();
        var cardNumber = Marker();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Account/{accountId}",
            AccountForm(name, cardNumber, accountId), HttpStatusCode.InternalServerError);

        AssertRequestLogged(host, traceId, HttpStatusCode.InternalServerError);
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber), ("available limit", Limit));
    }

    /// <summary>
    ///     (EN) The bearer token and its name and email claims appear in no log or trace.<br />
    ///     (VI) Token và claim tên, email không xuất hiện trong log hay trace.
    /// </summary>
    [Fact]
    public async Task AuthenticatedRequest_ShouldNotLogOrTraceTokenOrClaims()
    {
        await using var host = new LogPrivacyHost();
        var userName = Marker();
        var email = $"{Marker()}@example.test";
        var bearer = TestJwt.Bearer(_userId, new Claim(ClaimTypes.Name, userName), new Claim(ClaimTypes.Email, email));

        var createTraceId = await SendAsync(host, HttpMethod.Post, "/api/Account",
            AccountForm("Claims account", "none"), HttpStatusCode.OK, bearer);
        var readTraceId = await SendAsync(host, HttpMethod.Get, "/api/Account/selections",
            null, HttpStatusCode.OK, bearer);

        AssertRequestLogged(host, createTraceId, HttpStatusCode.OK);
        AssertRequestLogged(host, readTraceId, HttpStatusCode.OK);
        AssertNoLeaks(host, ("name claim", userName), ("email claim", email), ("bearer token", bearer.Parameter!));
    }

    /// <summary>
    ///     (EN) Query string values appear in no log or trace.<br />
    ///     (VI) Giá trị trong query string không xuất hiện trong log hay trace.
    /// </summary>
    [Fact]
    public async Task QueryString_ShouldNotBeLoggedOrTraced()
    {
        await using var host = new LogPrivacyHost();
        var search = Marker();

        var traceId = await SendAsync(host, HttpMethod.Get,
            $"/api/Account/selections?search={search}&balance={Balance}", null, HttpStatusCode.OK);

        AssertRequestLogged(host, traceId, HttpStatusCode.OK);
        AssertNoLeaks(host, ("query text", search), ("query amount", Balance));
    }

    /// <summary>
    ///     (EN) A batch with one valid and one failing row leaves its file name and row content out of logs and traces.<br />
    ///     (VI) Lô có một dòng hợp lệ và một dòng lỗi không để tên file và nội dung dòng vào log và trace.
    /// </summary>
    [Fact]
    public async Task TransactionBatchImport_ShouldNotLogOrTraceRowContent()
    {
        await using var host = new LogPrivacyHost();

        var batch = await ImportBatchAsync(host);

        FailedRowLogs<TransactionBatchConsumer>(host, batch.Message.CorrelationId).Count.Should().Be(1,
            "the failed row must be logged, or the leak check proves nothing");
        AssertNoLeaks(host, batch.Forbidden);
    }

    /// <summary>
    ///     (EN) An upload with one valid and two failing rows leaves its file name and row content out of logs and traces.<br />
    ///     (VI) File upload có một dòng hợp lệ và hai dòng lỗi không để tên file và nội dung dòng vào log và trace.
    /// </summary>
    [Fact]
    public async Task TransactionDataImport_ShouldNotLogOrTraceRowContent()
    {
        await using var host = new LogPrivacyHost();

        var upload = await ImportUploadAsync(host);

        FailedRowLogs<TransactionDataConsumer>(host, upload.Message.CorrelationId).Count.Should().Be(2,
            "both failed rows must be logged, or the leak check proves nothing");
        AssertNoLeaks(host, upload.Forbidden);
    }

    /// <summary>
    ///     (EN) A successful request is found by trace id with method, path without query, status and duration.<br />
    ///     (VI) Request thành công tra được theo trace id với method, path không kèm query, status và thời gian xử lý.
    /// </summary>
    [Fact]
    public async Task SuccessfulRequest_ShouldBeTraceableByTraceId()
    {
        await using var host = new LogPrivacyHost();

        var traceId = await SendAsync(host, HttpMethod.Get, "/api/Account/selections?page=1", null, HttpStatusCode.OK);

        AssertRequestSummary(host, traceId, "GET", "/api/Account/selections", HttpStatusCode.OK);
    }

    /// <summary>
    ///     (EN) A failed request is found by trace id with method, path, status, duration and the exception with its stack.<br />
    ///     (VI) Request lỗi tra được theo trace id với method, path, status, thời gian xử lý và exception kèm stack.
    /// </summary>
    [Fact]
    public async Task FailedRequest_ShouldBeTraceableByTraceIdWithErrorType()
    {
        await using var host = new LogPrivacyHost();
        var accountId = Guid.CreateVersion7();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Account/{accountId}",
            AccountForm("Unknown account", "none", accountId), HttpStatusCode.InternalServerError);

        AssertRequestSummary(host, traceId, "PUT", $"/api/Account/{accountId}", HttpStatusCode.InternalServerError);
        host.Logs.Any(log => log.Property("TraceId") == traceId && log.Exception != null
                                                              && log.Exception.Contains("EntityNotFoundException")
                                                              && log.Exception.Contains("   at "))
            .Should().BeTrue("the error type and stack trace must be found by the same trace id");
    }

    /// <summary>
    ///     (EN) A failed batch row is logged with correlation id, batch id, transaction id and error type.<br />
    ///     (VI) Dòng lỗi của lô được log kèm correlation id, batch id, id giao dịch và loại lỗi.
    /// </summary>
    [Fact]
    public async Task TransactionBatchImport_FailedRow_ShouldBeTraceable()
    {
        await using var host = new LogPrivacyHost();

        var batch = await ImportBatchAsync(host);

        var failedRows = FailedRowLogs<TransactionBatchConsumer>(host, batch.Message.CorrelationId);
        failedRows.Count.Should().Be(1);
        var row = failedRows[0];
        new[] { "CorrelationId", "BatchId", "TransactionId", "ErrorType" }
            .Where(name => row.Property(name) == null)
            .Should().BeEmpty("a failed row must be traceable from the log alone");
        row.Property("BatchId").Should().Be(batch.Message.BatchId.ToString());
        row.Property("TransactionId").Should().Be(batch.Message.Transactions[1].TransactionId.ToString());
        row.Property("ErrorType").Should().Contain(nameof(ArgumentException));
        (row.Exception != null).Should().BeTrue("the exception keeps the stack trace");
    }

    /// <summary>
    ///     (EN) Each failed upload row is logged with correlation id, its 1-based row number and error type.<br />
    ///     (VI) Mỗi dòng lỗi của file upload được log kèm correlation id, số thứ tự dòng tính từ 1 và loại lỗi.
    /// </summary>
    [Fact]
    public async Task TransactionDataImport_FailedRow_ShouldBeTraceable()
    {
        await using var host = new LogPrivacyHost();

        var upload = await ImportUploadAsync(host);

        var failedRows = FailedRowLogs<TransactionDataConsumer>(host, upload.Message.CorrelationId);
        failedRows.Count.Should().Be(2);
        new[] { "CorrelationId", "RowNumber", "ErrorType" }
            .Where(name => failedRows.Any(row => row.Property(name) == null))
            .Should().BeEmpty("a failed row must be traceable from the log alone");
        failedRows.Select(row => row.Property("RowNumber")).Should().BeEquivalentTo("2", "3");
        failedRows.Should().OnlyContain(row => row.Property("ErrorType")!.Contains(nameof(ArgumentException))
                                               && row.Exception != null);
    }

    /// <summary>
    ///     (EN) An unhandled exception is logged by both middlewares, with method, path, status 500 and duration, and typed on
    ///     the trace, while its message stays out of log messages, log properties and all trace data. Only the two middleware
    ///     logs may keep it in the exception.<br />
    ///     (VI) Exception không được xử lý được cả hai middleware ghi log, kèm method, path, status 500 và thời gian xử lý,
    ///     và gắn loại lỗi trên trace, còn message của nó không nằm trong message, property của log hay dữ liệu trace. Chỉ hai
    ///     log của middleware được giữ nó trong exception.
    /// </summary>
    [Fact]
    public async Task UnhandledException_ShouldNotCopyItsMessageIntoLogsOrTraces()
    {
        var marker = Marker();
        // GET selections has no try/catch of its own, so the exception reaches both middlewares.
        await using var host = new LogPrivacyHost(services => services.Replace(ServiceDescriptor.Scoped<IAccountService>(
            _ =>
            {
                var service = DispatchProxy.Create<IAccountService, ThrowingAccountService>();
                ((ThrowingAccountService)(object)service).Message = marker;
                return service;
            })));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);

        var request = () => client.GetAsync("/api/Account/selections");

        await request.Should().ThrowAsync<InvalidOperationException>().WithMessage(marker);
        var correlationLog = SingleErrorLog<CorrelationMiddleware>(host);
        var traceId = correlationLog.Property("TraceId")!;
        await host.WaitForRequestTraceAsync(traceId);
        var tracingLog = SingleErrorLog<TracingMiddleware>(host);
        tracingLog.Property("TraceId").Should().Be(traceId);
        new[] { correlationLog, tracingLog }.Should().OnlyContain(
            log => log.Exception != null && log.Exception.Contains(nameof(InvalidOperationException)),
            "both logs keep the exception object for its type and stack");
        host.ActivityTag(traceId, "GET /api/Account/selections", "error.type")
            .Should().Be(typeof(InvalidOperationException).FullName);

        var leaks = host.FindLeaks(log => log == correlationLog || log == tracingLog, ("exception message", marker));
        // One scope, so a failure reports the missing request fields and the leaks together.
        using (new AssertionScope())
        {
            correlationLog.Property("Method").Should().Be("GET");
            correlationLog.Property("Path").Should().Be("/api/Account/selections");
            correlationLog.Property("StatusCode").Should().Be("500",
                "a request that fails before the response starts is still traceable by status");
            correlationLog.Property("ElapsedMs").Should().NotBeNull();
            (leaks.Count == 0).Should().BeTrue("an exception message must not be copied into logs or traces:\n{0}",
                string.Join("\n", leaks));
        }
    }

    /// <summary>
    ///     (EN) Stands in for the account service and fails every call with the given message.<br />
    ///     (VI) Thay cho account service và làm mọi lời gọi lỗi với message cho trước.
    /// </summary>
    public class ThrowingAccountService : DispatchProxy
    {
        public string Message { get; set; } = string.Empty;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException(Message);
    }

    private static CapturedLog SingleErrorLog<TSource>(LogPrivacyHost host)
    {
        var logs = host.Logs.Where(log => log.Level == LogEventLevel.Error
                                          && log.Property("SourceContext") == typeof(TSource).FullName)
            .ToList();
        logs.Count.Should().Be(1, "{0} must log the unhandled exception", typeof(TSource).Name);
        return logs[0];
    }

    private static string Marker() => $"mk{Guid.NewGuid():N}";

    private static Dictionary<string, string> AccountForm(string name, string cardNumber, Guid? id = null)
    {
        var form = new Dictionary<string, string>
        {
            ["Name"] = name, ["Type"] = nameof(AccountType.Bank), ["Currency"] = "USD",
            ["CardNumber"] = cardNumber, ["AvailableLimit"] = Limit
        };
        if (id is null) form["InitialBalance"] = Balance;
        else form["Id"] = id.Value.ToString();
        return form;
    }

    private static Dictionary<string, string> TransactionForm(Guid accountId, string description, string note,
        Guid? id = null)
    {
        var form = new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(), ["TransactionDate"] = "2026-10-02T00:00:00Z",
            ["RevenueAmount"] = Revenue, ["SpentAmount"] = Spent, ["Balance"] = Balance,
            ["Description"] = description, ["Note"] = note
        };
        if (id is not null) form["Id"] = id.Value.ToString();
        return form;
    }

    private async Task<Guid> SeedAccountAsync(LogPrivacyHost host)
    {
        using var scope = host.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CoreFinanceDbContext>();
        var account = new Account
        {
            Id = Guid.CreateVersion7(), UserId = _userId, Name = "Seeded account", Type = AccountType.Bank,
            Currency = "USD"
        };
        context.Accounts.Add(account);
        await context.SaveChangesAsync();
        return account.Id;
    }

    // Sends one request, checks its status and returns its trace id once the server activity has stopped.
    private async Task<string> SendAsync(LogPrivacyHost host, HttpMethod method, string url,
        Dictionary<string, string>? form, HttpStatusCode expected, AuthenticationHeaderValue? bearer = null)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = bearer ?? TestJwt.Bearer(_userId);
        if (form is not null) request.Content = new FormUrlEncodedContent(form);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(expected);
        var traceId = response.Headers.GetValues("X-Trace-ID").Single();
        await host.WaitForRequestTraceAsync(traceId);
        return traceId;
    }

    private static void AssertRequestLogged(LogPrivacyHost host, string traceId, HttpStatusCode status) =>
        host.Logs.Any(log => log.Property("TraceId") == traceId && log.Property("StatusCode") == $"{(int)status}")
            .Should().BeTrue("the completion line of this request must be captured, or the leak check proves nothing");

    private static void AssertRequestSummary(LogPrivacyHost host, string traceId, string method, string path,
        HttpStatusCode status)
    {
        var completed = host.Logs.Where(log => log.Property("TraceId") == traceId && log.Property("StatusCode") != null)
            .ToList();
        completed.Count.Should().Be(1, "one line summarises the request");
        completed[0].Property("Method").Should().Be(method);
        completed[0].Property("Path").Should().Be(path);
        completed[0].Property("StatusCode").Should().Be($"{(int)status}");
        completed[0].Property("ElapsedMs").Should().NotBeNull();
    }

    // Booleans and short call descriptions only: a failure never prints the captured log.
    private static void AssertNoLeaks(LogPrivacyHost host, params (string Label, string Value)[] forbidden)
    {
        var leaks = host.FindLeaks(forbidden);
        (leaks.Count == 0).Should().BeTrue("logs and traces must not carry submitted data:\n{0}",
            string.Join("\n", leaks));
    }

    private static List<CapturedLog> FailedRowLogs<TConsumer>(LogPrivacyHost host, Guid correlationId) =>
        host.Logs.Where(log => log.Level == LogEventLevel.Error
                               && log.Property("SourceContext") == typeof(TConsumer).FullName
                               && log.Property("CorrelationId") == correlationId.ToString())
            .ToList();

    private static async Task<(TransactionBatchInitiated Message, (string, string)[] Forbidden)> ImportBatchAsync(
        LogPrivacyHost host)
    {
        var fileName = Marker();
        var validDescription = Marker();
        var failedDescription = Marker();
        var category = Marker();
        var message = new TransactionBatchInitiated
        {
            BatchId = Guid.CreateVersion7(), CorrelationId = Guid.CreateVersion7(), OccurredAt = DateTime.UtcNow,
            TransactionCount = 2, FileName = fileName,
            Transactions =
            [
                new TransactionData
                {
                    TransactionId = Guid.CreateVersion7(), TransactionDate = RowDate, Description = validDescription,
                    Amount = decimal.Parse(Spent, System.Globalization.CultureInfo.InvariantCulture), Category = category
                },
                // No date: the row fails while carrying a description and an amount.
                new TransactionData
                {
                    TransactionId = Guid.CreateVersion7(), Description = failedDescription,
                    Amount = decimal.Parse(Revenue, System.Globalization.CultureInfo.InvariantCulture),
                    Category = category
                }
            ]
        };

        var harness = await StartHarnessAsync(host);
        await harness.Bus.Publish(message);
        (await harness.Consumed.Any<TransactionBatchInitiated>(x => x.Context.Message.BatchId == message.BatchId))
            .Should().BeTrue("the batch consumer must finish");
        (await harness.Published.Any<TransactionBatchCompleted>(x =>
                x.Context.Message.BatchId == message.BatchId && x.Context.Message is { ProcessedCount: 1, FailedCount: 1 }))
            .Should().BeTrue("one row succeeds and one fails");

        return (message,
        [
            ("file name", fileName), ("valid row description", validDescription),
            ("failed row description", failedDescription), ("category", category), ("valid row amount", Spent),
            ("failed row amount", Revenue), ("row date", "1987-03-19"), ("row date", "03/19/1987")
        ]);
    }

    private static async Task<(UploadTransactionDataMessage Message, (string, string)[] Forbidden)> ImportUploadAsync(
        LogPrivacyHost host)
    {
        var fileName = Marker();
        var validDescription = Marker();
        var zeroAmountDescription = Marker();
        var undatedDescription = Marker();
        var message = new UploadTransactionDataMessage
        {
            CorrelationId = Guid.CreateVersion7(), FileName = fileName, UploadedAt = DateTime.UtcNow,
            TransactionData =
            [
                new TransactionDataRow
                {
                    TransactionDate = RowDate, Description = validDescription,
                    Amount = decimal.Parse(Spent, System.Globalization.CultureInfo.InvariantCulture)
                },
                new TransactionDataRow { TransactionDate = RowDate, Description = zeroAmountDescription, Amount = 0 },
                new TransactionDataRow
                {
                    Description = undatedDescription,
                    Amount = decimal.Parse(Revenue, System.Globalization.CultureInfo.InvariantCulture)
                }
            ]
        };

        var harness = await StartHarnessAsync(host);
        await harness.Bus.Publish(message);
        (await harness.Consumed.Any<UploadTransactionDataMessage>(x =>
                x.Context.Message.CorrelationId == message.CorrelationId))
            .Should().BeTrue("the upload consumer must finish");
        (await harness.Published.Any<TransactionProcessedMessage>(x =>
                x.Context.Message.CorrelationId == message.CorrelationId
                && x.Context.Message is { ProcessedCount: 1, FailedCount: 2 }))
            .Should().BeTrue("one row succeeds and two fail");

        return (message,
        [
            ("file name", fileName), ("valid row description", validDescription),
            ("zero amount row description", zeroAmountDescription), ("undated row description", undatedDescription),
            ("valid row amount", Spent), ("failed row amount", Revenue), ("row date", "1987-03-19"),
            ("row date", "03/19/1987")
        ]);
    }

    private static async Task<ITestHarness> StartHarnessAsync(LogPrivacyHost host)
    {
        var harness = host.Services.GetTestHarness();
        await harness.Start();
        harness.Bus.Address.Scheme.Should().Be("loopback", "the harness must replace the RabbitMQ transport");
        return harness;
    }
}
