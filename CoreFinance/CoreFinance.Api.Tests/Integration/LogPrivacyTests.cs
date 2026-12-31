using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using CoreFinance.Api.Consumers;
using CoreFinance.Api.Controllers;
using CoreFinance.Api.Middleware;
using CoreFinance.Api.Tests.Helpers;
using CoreFinance.Application.Interfaces;
using CoreFinance.Contracts.Messages;
using FluentAssertions.Execution;
using MassTransit;
using MassTransit.Testing;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Tokens;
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
    private const string CreditLimit = "4027153.82";
    private const string ManualLimit = "2915038.64";
    private const string BankLimit = "5138264.93";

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
            ("initial balance", Balance), ("available limit", Limit), ("credit limit", CreditLimit));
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
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber), ("initial balance", Balance),
            ("available limit", Limit), ("credit limit", CreditLimit));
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
            ("revenue amount", Revenue), ("balance", Balance), ("manual limit", ManualLimit),
            ("bank limit", BankLimit));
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
            ("revenue amount", Revenue), ("balance", Balance), ("manual limit", ManualLimit),
            ("bank limit", BankLimit));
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
            ("initial balance", Balance), ("available limit", Limit), ("credit limit", CreditLimit));
    }

    /// <summary>
    ///     (EN) Updating an unknown account, answered with 404, leaves the submitted values out of logs and traces.<br />
    ///     (VI) Sửa account không tồn tại, trả 404, không để giá trị đã gửi vào log và trace.
    /// </summary>
    [Fact]
    public async Task UnknownAccountUpdate_ShouldNotLogOrTraceSubmittedValues()
    {
        await using var host = new LogPrivacyHost();
        var accountId = Guid.CreateVersion7();
        var name = Marker();
        var cardNumber = Marker();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Account/{accountId}",
            AccountForm(name, cardNumber, accountId), HttpStatusCode.NotFound);

        AssertRequestLogged(host, traceId, HttpStatusCode.NotFound);
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber), ("initial balance", Balance),
            ("available limit", Limit), ("credit limit", CreditLimit));
    }

    /// <summary>
    ///     (EN) A failed account update, answered with 500, leaves the submitted values and the exception message out of
    ///     logs and traces.<br />
    ///     (VI) Sửa account bị lỗi, trả 500, không để giá trị đã gửi và message của exception vào log và trace.
    /// </summary>
    [Fact]
    public async Task FailedRequest_ShouldNotLogOrTraceSubmittedValues()
    {
        var marker = Marker();
        // No request reaches a server error through the real service here, so the update itself is made to fail.
        await using var host = HostWithAccountSelections(_ => () => throw new InvalidOperationException(marker));
        var accountId = Guid.CreateVersion7();
        var name = Marker();
        var cardNumber = Marker();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Account/{accountId}",
            AccountForm(name, cardNumber, accountId), HttpStatusCode.InternalServerError);

        AssertRequestLogged(host, traceId, HttpStatusCode.InternalServerError);
        AssertNoLeaks(host, ("account name", name), ("card number", cardNumber), ("initial balance", Balance),
            ("available limit", Limit), ("credit limit", CreditLimit), ("exception message", marker));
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
    ///     (EN) With import writing on, a written batch, a refused batch and a batch the database refuses with a message that
    ///     repeats the row leave row content out of logs, traces, results and the dead-letter reason.<br />
    ///     (VI) Khi bật ghi import, lô được ghi, lô bị từ chối và lô bị database từ chối bằng message lặp lại nội dung dòng
    ///     đều không để nội dung dòng vào log, trace, kết quả và lý do hàng lỗi.
    /// </summary>
    [Fact]
    public async Task PersistedImport_ShouldNotLogTraceOrAnswerWithRowContent()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        await using var importing = host.WithWebHostBuilder(builder =>
            builder.UseSetting("ImportPersistence:Enabled", "true"));
        var harness = importing.Services.GetTestHarness();
        await harness.Start();
        harness.Bus.Address.Scheme.Should().Be("loopback", "the harness must replace the RabbitMQ transport");
        // Waited for by polling: the harness stops waiting for good once the bus was idle for its inactivity time.
        var published = new PublishedMessages();
        using var observer = harness.Bus.ConnectPublishObserver(published);
        Guid accountId, refusedAccountId;
        var databaseMessage = Marker();
        using (var scope = importing.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CoreFinanceDbContext>();
            var accounts = Enumerable.Range(0, 2).Select(_ => new Account
            {
                Id = Guid.CreateVersion7(), UserId = _userId, Name = "Import account", Type = AccountType.Bank,
                Currency = "USD"
            }).ToList();
            context.Accounts.AddRange(accounts);
            await context.SaveChangesAsync();
            (accountId, refusedAccountId) = (accounts[0].Id, accounts[1].Id);
            // The message of the database error repeats the row, as a constraint or trigger error can.
            await context.Database.ExecuteSqlRawAsync(
                "CREATE FUNCTION refuse_import() RETURNS trigger LANGUAGE plpgsql AS "
                + $"'BEGIN RAISE EXCEPTION ''{databaseMessage} % %'', NEW.description, NEW.spent_amount; END';"
                + "CREATE TRIGGER refuse_import BEFORE INSERT ON transactions FOR EACH ROW "
                + $"WHEN (NEW.account_id = '{refusedAccountId}') EXECUTE FUNCTION refuse_import();");
        }

        var forbidden = new List<(string Label, string Value)>
        {
            ("spent amount", Spent), ("revenue amount", Revenue), ("row date", "1987-03-19"),
            ("row date", "03/19/1987"), ("database error message", databaseMessage), ("SQL text", "INSERT INTO")
        };

        UploadTransactionDataMessage Upload(Guid account, decimal spent)
        {
            var fileName = Marker();
            var description = Marker();
            var reference = Marker();
            var raw = Marker();
            forbidden.AddRange([
                ("file name", fileName), ("description", description), ("reference", reference), ("raw data", raw)
            ]);
            return new UploadTransactionDataMessage
            {
                CorrelationId = Guid.CreateVersion7(), FileName = fileName, UploadedAt = DateTime.UtcNow,
                OwnerId = _userId, AccountId = account, BatchId = Guid.CreateVersion7(),
                TransactionData =
                [
                    new TransactionDataRow
                    {
                        TransactionDate = RowDate, Description = description, Reference = reference,
                        RevenueAmount = decimal.Parse(Revenue, System.Globalization.CultureInfo.InvariantCulture),
                        SpentAmount = spent, RawData = new Dictionary<string, string> { ["Memo"] = raw }
                    }
                ]
            };
        }

        var spentAmount = decimal.Parse(Spent, System.Globalization.CultureInfo.InvariantCulture);
        (UploadTransactionDataMessage Message, string? Code)[] cases =
        [
            (Upload(accountId, spentAmount), null),
            (Upload(accountId, -spentAmount), "invalid_request"),
            (Upload(refusedAccountId, spentAmount), "persistence_error")
        ];

        var answers = new List<string>();
        foreach (var (message, code) in cases)
        {
            await harness.Bus.Publish(message);
            var result = await published.WaitForAsync<TransactionProcessedMessage>(x =>
                x.CorrelationId == message.CorrelationId);
            result.ErrorCode.Should().Be(code);
            result.Success.Should().Be(code == null);
            answers.Add(System.Text.Json.JsonSerializer.Serialize(result));
            if (code == null) continue;

            // The fault repeats the message itself by design; its exceptions are what the dead-letter headers carry.
            var fault = await published.WaitForAsync<Fault<UploadTransactionDataMessage>>(x =>
                x.Message.CorrelationId == message.CorrelationId);
            fault.Exceptions.Should().ContainSingle().Which.InnerException.Should().BeNull();
            answers.Add(System.Text.Json.JsonSerializer.Serialize(fault.Exceptions));
        }

        host.Logs.Any(log => log.Level == LogEventLevel.Error).Should()
            .BeTrue("the failures must be logged, or the leak check proves nothing");
        host.Activities.Should().NotBeEmpty("spans must be captured, or the leak check proves nothing");
        var databaseRefusal = FailedRowLogs<TransactionDataConsumer>(host, cases[2].Message.CorrelationId)
            .Should().ContainSingle().Subject;
        databaseRefusal.Property("ErrorType").Should().Contain("Npgsql.PostgresException");
        AssertNoLeaks(host, [.. forbidden]);
        forbidden.Where(item => answers.Any(answer => answer.Contains(item.Value)))
            .Select(item => item.Label).Should().BeEmpty("results and dead-letter reasons must not carry row content");
    }

    /// <summary>
    ///     (EN) An unknown error that refuses an import batch is logged with its error types, inner one included, and neither
    ///     of its messages nor the row content reaches any log or trace.<br />
    ///     (VI) Lỗi không xác định làm lô import bị từ chối được log kèm loại lỗi, gồm cả inner, và không message nào của nó
    ///     hay nội dung dòng xuất hiện trong log hay trace.
    /// </summary>
    [Fact]
    public async Task PersistedImport_ShouldLogTheErrorTypeOnly_WhenAnUnknownErrorRefusesTheBatch()
    {
        var marker = Marker();
        var innerMarker = Marker();
        var description = Marker();
        await using var host = new LogPrivacyHost(services => services.Replace(
            ServiceDescriptor.Scoped<ITransactionBulkService>(_ =>
            {
                var service = DispatchProxy.Create<ITransactionBulkService, StubService>();
                ((StubService)(object)service).Handler = () =>
                    throw new InvalidOperationException(marker, new FormatException(innerMarker));
                return service;
            })));
        await using var importing = host.WithWebHostBuilder(builder =>
            builder.UseSetting("ImportPersistence:Enabled", "true"));
        var harness = importing.Services.GetTestHarness();
        await harness.Start();
        harness.Bus.Address.Scheme.Should().Be("loopback", "the harness must replace the RabbitMQ transport");
        var published = new PublishedMessages();
        using var observer = harness.Bus.ConnectPublishObserver(published);
        var message = new UploadTransactionDataMessage
        {
            CorrelationId = Guid.CreateVersion7(), FileName = "statement.xlsx", UploadedAt = DateTime.UtcNow,
            OwnerId = _userId, AccountId = Guid.CreateVersion7(), BatchId = Guid.CreateVersion7(),
            TransactionData =
            [
                new TransactionDataRow
                {
                    TransactionDate = RowDate, Description = description,
                    SpentAmount = decimal.Parse(Spent, System.Globalization.CultureInfo.InvariantCulture)
                }
            ]
        };

        await harness.Bus.Publish(message);
        // The fault comes after the consumer and MassTransit have logged the failure.
        await published.WaitForAsync<Fault<UploadTransactionDataMessage>>(x =>
            x.Message.CorrelationId == message.CorrelationId);

        var refusal = FailedRowLogs<TransactionDataConsumer>(host, message.CorrelationId)
            .Should().ContainSingle().Subject;
        refusal.Property("ErrorType").Should()
            .Be($"{typeof(InvalidOperationException).FullName} -> {typeof(FormatException).FullName}");
        AssertNoLeaks(host, ("exception message", marker), ("inner exception message", innerMarker),
            ("description", description), ("spent amount", Spent));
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
        await using var host = HostWithAccountSelections(_ => () => throw new InvalidOperationException());
        var accountId = Guid.CreateVersion7();

        var traceId = await SendAsync(host, HttpMethod.Put, $"/api/Account/{accountId}",
            AccountForm("Unknown account", "none", accountId), HttpStatusCode.InternalServerError);

        AssertRequestSummary(host, traceId, "PUT", $"/api/Account/{accountId}", HttpStatusCode.InternalServerError);
        var errorLog = SingleErrorLog<AccountController>(host);
        errorLog.Property("TraceId").Should().Be(traceId, "the error must be found by the same trace id");
        AssertErrorDetail(errorLog, typeof(InvalidOperationException));
    }

    /// <summary>
    ///     (EN) The transaction update action, which replaces the base one, also logs error type and stack trace only.<br />
    ///     (VI) Action sửa giao dịch, thay cho action cơ sở, cũng chỉ log loại lỗi và stack trace.
    /// </summary>
    [Fact]
    public async Task FailedTransactionUpdate_ShouldLogErrorTypeAndStackOnly()
    {
        var marker = Marker();
        // No request reaches a server error through the real service here, so the update itself is made to fail.
        await using var host = new LogPrivacyHost(services => services.Replace(
            ServiceDescriptor.Scoped<ITransactionService>(_ =>
            {
                var service = DispatchProxy.Create<ITransactionService, StubService>();
                ((StubService)(object)service).Handler = () => throw new InvalidOperationException(marker);
                return service;
            })));
        var transactionId = Guid.CreateVersion7();

        await SendAsync(host, HttpMethod.Put, $"/api/Transaction/{transactionId}",
            TransactionForm(Guid.CreateVersion7(), "Unknown transaction", "none", transactionId),
            HttpStatusCode.InternalServerError);

        AssertErrorDetail(SingleErrorLog<TransactionController>(host), typeof(InvalidOperationException));
        AssertNoLeaks(host, ("exception message", marker));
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
        failedRows.ForEach(row => AssertErrorDetail(row, typeof(ArgumentException)));
    }

    /// <summary>
    ///     (EN) An unhandled exception is logged by both middlewares with its error types, inner one included, and stack trace
    ///     but without the exception object, and is typed on the trace; neither message reaches any log or trace.<br />
    ///     (VI) Exception không được xử lý được cả hai middleware ghi log kèm loại lỗi, gồm cả inner, và stack trace nhưng
    ///     không kèm đối tượng exception, và gắn loại lỗi trên trace; không message nào xuất hiện trong log hay trace.
    /// </summary>
    [Fact]
    public async Task UnhandledException_ShouldNotCopyItsMessageIntoLogsOrTraces()
    {
        var marker = Marker();
        var innerMarker = Marker();
        // GET selections has no try/catch of its own, so the exception reaches both middlewares.
        await using var host = HostWithAccountSelections(_ => () =>
            throw new InvalidOperationException(marker, new TimeoutException(innerMarker)));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);

        var request = () => client.GetAsync("/api/Account/selections");

        await request.Should().ThrowAsync<InvalidOperationException>().WithMessage(marker);
        var correlationLog = SingleErrorLog<CorrelationMiddleware>(host);
        var traceId = correlationLog.Property("TraceId")!;
        await host.WaitForRequestTraceAsync(traceId);
        var tracingLog = SingleErrorLog<TracingMiddleware>(host);
        tracingLog.Property("TraceId").Should().Be(traceId);
        host.ActivityTag(traceId, "GET /api/Account/selections", "error.type")
            .Should().Be(typeof(InvalidOperationException).FullName);

        // One scope, so a failure reports the missing fields and the leaks together.
        using (new AssertionScope())
        {
            correlationLog.Property("Method").Should().Be("GET");
            correlationLog.Property("Path").Should().Be("/api/Account/selections");
            correlationLog.Property("StatusCode").Should().Be("500",
                "a request that fails before the response starts is still traceable by status");
            correlationLog.Property("ElapsedMs").Should().NotBeNull();
            AssertErrorDetail(correlationLog, typeof(InvalidOperationException), typeof(TimeoutException));
            AssertErrorDetail(tracingLog, typeof(InvalidOperationException), typeof(TimeoutException));
            AssertNoLeaks(host, ("exception message", marker), ("inner exception message", innerMarker));
        }
    }

    /// <summary>
    ///     (EN) A filter value that is not a valid account type or balance reaches the exception message, but no log or
    ///     trace; both middlewares log the error type and stack trace.<br />
    ///     (VI) Giá trị filter không phải loại account hay số dư hợp lệ đi vào message của exception nhưng không vào log
    ///     hay trace; cả hai middleware ghi loại lỗi và stack trace.
    /// </summary>
    [Theory]
    [InlineData(nameof(AccountViewModel.Type), typeof(ArgumentException))]
    [InlineData(nameof(AccountViewModel.InitialBalance), typeof(FormatException))]
    public async Task InvalidFilterValue_ShouldNotBeLoggedOrTraced(string attributeName, Type errorType)
    {
        await using var host = new LogPrivacyHost();
        var marker = Marker();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);
        var body = new
        {
            filter = new
            {
                logicalOperator = (int)FilterLogicalOperator.And,
                details = new[] { new { attributeName, value = marker, filterType = (int)FilterType.Equal } }
            }
        };

        var request = () => client.PostAsJsonAsync("/api/Account/filter", body);

        var thrown = (await request.Should().ThrowAsync<Exception>()).Which;
        thrown.Should().BeOfType(errorType);
        thrown.Message.Should().Contain(marker, "otherwise the leak check proves nothing");
        var correlationLog = SingleErrorLog<CorrelationMiddleware>(host);
        await host.WaitForRequestTraceAsync(correlationLog.Property("TraceId")!);
        var tracingLog = SingleErrorLog<TracingMiddleware>(host);
        using (new AssertionScope())
        {
            AssertErrorDetail(correlationLog, errorType);
            AssertErrorDetail(tracingLog, errorType);
            AssertNoLeaks(host, ("filter value", marker));
        }
    }

    /// <summary>
    ///     (EN) An unmapped exception from an expected-transaction action, whose message can hold a submitted filter value,
    ///     gets 500 and is logged with error type and stack trace only.<br />
    ///     (VI) Exception chưa được ánh xạ của action giao dịch dự kiến, message có thể chứa giá trị filter đã gửi, trả 500
    ///     và chỉ được log loại lỗi và stack trace.
    /// </summary>
    [Fact]
    public async Task UnmappedExpectedActionException_ShouldNotCopyItsMessageIntoLogsOrTraces()
    {
        var marker = Marker();
        // EF puts filter constants into its "could not be translated" message, which InMemory does not reproduce.
        await using var host = new LogPrivacyHost(services =>
            services.Replace(ServiceDescriptor.Scoped<IExpectedTransactionService>(_ =>
            {
                var service = DispatchProxy.Create<IExpectedTransactionService, StubService>();
                ((StubService)(object)service).Handler = () => throw new InvalidOperationException(marker);
                return service;
            })));
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);

        using var response = await client.PostAsJsonAsync("/api/ExpectedTransaction/filter", new { });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        await host.WaitForRequestTraceAsync(response.Headers.GetValues("X-Trace-ID").Single());
        var errorLog = SingleErrorLog<ExpectedTransactionController>(host);
        using (new AssertionScope())
        {
            AssertErrorDetail(errorLog, typeof(InvalidOperationException));
            AssertNoLeaks(host, ("exception message", marker));
        }
    }

    /// <summary>
    ///     (EN) An expired, wrong audience, wrong issuer or malformed token gets 401; its claims, marker audience or issuer
    ///     and token text stay out of logs and traces, and the failure is logged with error type and stack trace only.<br />
    ///     (VI) Token hết hạn, sai audience, sai issuer hoặc sai định dạng nhận 401; claim, audience hay issuer đánh dấu và
    ///     nội dung token không vào log và trace, còn lỗi xác thực được log chỉ với loại lỗi và stack trace.
    /// </summary>
    [Theory]
    [InlineData(RejectedToken.Expired, typeof(SecurityTokenExpiredException))]
    [InlineData(RejectedToken.WrongAudience, typeof(SecurityTokenInvalidAudienceException))]
    [InlineData(RejectedToken.WrongIssuer, typeof(SecurityTokenInvalidIssuerException))]
    [InlineData(RejectedToken.Malformed, typeof(SecurityTokenMalformedException))]
    public async Task RejectedToken_ShouldNotLogOrTraceTokenOrClaims(RejectedToken kind, Type errorType)
    {
        await using var host = new LogPrivacyHost();
        var userName = Marker();
        var email = $"{Marker()}@example.test";
        var foreignName = Marker();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        var now = DateTime.UtcNow;
        var expires = kind == RejectedToken.Expired ? now.AddMinutes(-30) : now.AddMinutes(30);
        var token = new JwtSecurityTokenHandler().CreateEncodedJwt(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, _userId.ToString()), new Claim(ClaimTypes.Name, userName),
                new Claim(ClaimTypes.Email, email)
            ]),
            Issuer = kind == RejectedToken.WrongIssuer ? foreignName : configuration["JwtSettings:Issuer"],
            Audience = kind == RejectedToken.WrongAudience ? foreignName : configuration["JwtSettings:Audience"],
            IssuedAt = now.AddHours(-1),
            NotBefore = now.AddHours(-1),
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configuration["JwtSettings:SecretKey"]!)),
                SecurityAlgorithms.HmacSha256)
        });
        // Without its signature part the token is no longer a compact JWS.
        if (kind == RejectedToken.Malformed) token = token[..token.LastIndexOf('.')];

        var traceId = await SendAsync(host, HttpMethod.Get, $"/api/ExpectedTransaction/{Guid.CreateVersion7()}", null,
            HttpStatusCode.Unauthorized, new AuthenticationHeaderValue("Bearer", token));

        AssertRequestLogged(host, traceId, HttpStatusCode.Unauthorized);
        var authenticationLogs = host.Logs.Where(log => log.Property("TraceId") == traceId
                && log.Property("SourceContext") == typeof(JwtBearerEvents).FullName)
            .ToList();
        authenticationLogs.Count(log => log.Template.Contains("challenge", StringComparison.OrdinalIgnoreCase))
            .Should().Be(1, "the challenge handler must run, or the leak check proves nothing about it");
        var failureLog = SingleErrorLog<JwtBearerEvents>(host);
        using (new AssertionScope())
        {
            AssertErrorDetail(failureLog, errorType);
            authenticationLogs.All(log => log.Exception == null)
                .Should().BeTrue("no authentication log may carry the exception object");
            AssertNoLeaks(host, ("name claim", userName), ("email claim", email),
                ("marker audience or issuer", foreignName), ("token", token), ("token payload", token.Split('.')[1]));
        }
    }

    /// <summary>
    ///     (EN) A request aborted by the client is logged at Information with status 499, not as an error.<br />
    ///     (VI) Request bị client hủy được log mức Information với status 499, không phải lỗi.
    /// </summary>
    [Fact]
    public async Task AbortedRequest_ShouldBeLoggedAsInformationWithStatus499()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = HostWithAccountSelections(provider =>
        {
            var aborted = provider.GetRequiredService<IHttpContextAccessor>().HttpContext!.RequestAborted;

            async Task<List<AccountSelectionViewModel>?> WaitForAbortAsync()
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, aborted);
                return null;
            }

            return WaitForAbortAsync;
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);
        using var abort = new CancellationTokenSource();

        var pending = client.GetAsync("/api/Account/selections", abort.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await abort.CancelAsync();

        var response = async () => await pending;
        await response.Should().ThrowAsync<OperationCanceledException>();
        var summary = await host.WaitForLogAsync(log =>
            log.Property("SourceContext") == typeof(CorrelationMiddleware).FullName
            && log.Property("StatusCode") != null);
        using (new AssertionScope())
        {
            summary.Level.Should().Be(LogEventLevel.Information);
            summary.Property("StatusCode").Should().Be("499");
            summary.Property("Method").Should().Be("GET");
            summary.Property("Path").Should().Be("/api/Account/selections");
            summary.Property("ElapsedMs").Should().NotBeNull();
        }
    }

    /// <summary>
    ///     (EN) A request that fails for its own reason stays an error with status 500 in both middlewares, even when the
    ///     client has already left.<br />
    ///     (VI) Request bị lỗi vì lý do riêng vẫn là lỗi với status 500 ở cả hai middleware, kể cả khi client đã rời đi.
    /// </summary>
    [Fact]
    public async Task FailureAfterClientAbort_ShouldStayServerError()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = HostWithAccountSelections(provider =>
        {
            var aborted = provider.GetRequiredService<IHttpContextAccessor>().HttpContext!.RequestAborted;

            async Task<List<AccountSelectionViewModel>?> FailAfterAbortAsync()
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, aborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw new InvalidOperationException();
            }

            return FailAfterAbortAsync;
        });
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);
        using var abort = new CancellationTokenSource();

        var pending = client.GetAsync("/api/Account/selections", abort.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await abort.CancelAsync();

        // The test server hands either the cancellation or the server exception to the client.
        var response = async () => await pending;
        await response.Should().ThrowAsync<Exception>();
        // The correlation line is written last, so the tracing line is there as well.
        await host.WaitForLogAsync(log => log.Property("SourceContext") == typeof(CorrelationMiddleware).FullName
                                          && log.Property("StatusCode") != null);
        var correlationLog = SingleErrorLog<CorrelationMiddleware>(host);
        correlationLog.Property("StatusCode").Should().Be("500");
        AssertErrorDetail(correlationLog, typeof(InvalidOperationException));
        AssertErrorDetail(SingleErrorLog<TracingMiddleware>(host), typeof(InvalidOperationException));
    }

    /// <summary>
    ///     (EN) A cancellation that the client did not cause is still logged as an error with status 500.<br />
    ///     (VI) Lỗi hủy không do client gây ra vẫn được log là lỗi với status 500.
    /// </summary>
    [Fact]
    public async Task CancellationWithoutClientAbort_ShouldStayServerError()
    {
        await using var host = HostWithAccountSelections(_ => () => throw new TaskCanceledException());
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);

        var request = () => client.GetAsync("/api/Account/selections");

        await request.Should().ThrowAsync<OperationCanceledException>();
        SingleErrorLog<CorrelationMiddleware>(host).Property("StatusCode").Should().Be("500");
    }

    /// <summary>
    ///     (EN) When publishing the upload result fails, the upload consumer logs error type and stack trace without the
    ///     exception object or its message.<br />
    ///     (VI) Khi publish kết quả upload bị lỗi, upload consumer log loại lỗi và stack trace, không kèm đối tượng
    ///     exception hay message.
    /// </summary>
    [Fact]
    public async Task TransactionDataImport_PublishFailure_ShouldLogErrorTypeAndStackOnly()
    {
        await using var host = new LogPrivacyHost();
        var message = new UploadTransactionDataMessage
        {
            CorrelationId = Guid.CreateVersion7(), FileName = "upload.xlsx", UploadedAt = DateTime.UtcNow,
            TransactionData = [new TransactionDataRow { TransactionDate = RowDate, Description = "row", Amount = 1 }]
        };

        await AssertPublishFailureLogAsync<TransactionDataConsumer>(host, message, message.CorrelationId);
    }

    /// <summary>
    ///     (EN) Each shipped settings file drops EF command, query and update logs and the Kestrel and ASP.NET Core
    ///     diagnostics logs below Fatal, and still writes the middleware error log that reports the failure.<br />
    ///     (VI) Mỗi file cấu hình đang phát hành loại log lệnh, truy vấn và cập nhật của EF cùng log của Kestrel, ASP.NET
    ///     Core diagnostics dưới mức Fatal, mà vẫn ghi log lỗi của middleware để báo lỗi đó.
    /// </summary>
    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Development.json")]
    public async Task ShippedLogLevels_ShouldDropSqlCommandsAndUnhandledExceptionLogs(string fileName)
    {
        await using var host = new LogPrivacyHost();
        using var logger = host.CreateShippedLevelLogger(fileName);

        bool Writes(string category, LogEventLevel level) =>
            logger.ForContext(Serilog.Core.Constants.SourceContextPropertyName, category).IsEnabled(level);

        using (new AssertionScope())
        {
            Writes("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Error)
                .Should().BeFalse("EF logs a failed command with its SQL text, where filter values are literals");
            Writes("Microsoft.EntityFrameworkCore.Query", LogEventLevel.Error)
                .Should().BeFalse("EF logs a failed query with the exception message");
            Writes("Microsoft.EntityFrameworkCore.Update", LogEventLevel.Error)
                .Should().BeFalse("EF logs a failed save with the exception message");
            Writes("Microsoft.AspNetCore.Server.Kestrel", LogEventLevel.Error)
                .Should().BeFalse("Kestrel logs an unhandled exception again, with its message");
            Writes("Microsoft.AspNetCore.Diagnostics.DeveloperExceptionPageMiddleware", LogEventLevel.Error)
                .Should().BeFalse("the developer exception page logs the exception message");
            Writes(typeof(CorrelationMiddleware).FullName!, LogEventLevel.Error)
                .Should().BeTrue("the middleware log is what still reports the failure");
        }
    }

    /// <summary>
    ///     (EN) The one reason each rejected token is rejected.<br />
    ///     (VI) Lý do duy nhất khiến mỗi token bị từ chối.
    /// </summary>
    public enum RejectedToken
    {
        Expired,
        WrongAudience,
        WrongIssuer,
        Malformed
    }

    /// <summary>
    ///     (EN) Stands in for the account service and runs the given handler for every call.<br />
    ///     (VI) Thay cho account service và chạy handler cho trước ở mọi lời gọi.
    /// </summary>
    public class StubService : DispatchProxy
    {
        public Func<object?> Handler { get; set; } = () => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler();
    }

    // The factory runs once per request scope, so the handler it returns can read that request's services.
    private static LogPrivacyHost HostWithAccountSelections(Func<IServiceProvider, Func<object?>> createHandler) =>
        new(services => services.Replace(ServiceDescriptor.Scoped<IAccountService>(provider =>
        {
            var service = DispatchProxy.Create<IAccountService, StubService>();
            ((StubService)(object)service).Handler = createHandler(provider);
            return service;
        })));

    // Booleans only: a failure never prints the captured exception or stack.
    private static void AssertErrorDetail(CapturedLog log, params Type[] errorTypes)
    {
        using var scope = new AssertionScope();
        var source = log.Property("SourceContext");
        foreach (var errorType in errorTypes)
            (log.Property("ErrorType")?.Contains(errorType.FullName!) ?? false)
                .Should().BeTrue("{0} must log ErrorType holding {1}", source, errorType.FullName);
        (log.Property("StackTrace")?.Contains("   at ") ?? false)
            .Should().BeTrue("{0} must log the StackTrace property", source);
        (log.Exception == null).Should().BeTrue("{0} must not pass the exception object to the logger", source);
    }

    // Only the consumer's own log is checked: MassTransit reports the failed consume with the exception as well.
    private static async Task AssertPublishFailureLogAsync<TConsumer>(LogPrivacyHost host, object message,
        Guid correlationId)
    {
        var marker = Marker();
        var harness = await StartHarnessAsync(host);
        using var observer = harness.Bus.ConnectPublishObserver(new FailingResultPublish(marker));

        await harness.Bus.Publish(message, message.GetType());

        var log = await host.WaitForLogAsync(entry => entry.Level == LogEventLevel.Error
                                                      && entry.Property("SourceContext") == typeof(TConsumer).FullName
                                                      && entry.Property("CorrelationId") == correlationId.ToString());
        using var scope = new AssertionScope();
        AssertErrorDetail(log, typeof(InvalidOperationException));
        log.Properties.Values.Append(log.Message).Append(log.Exception ?? string.Empty)
            .Any(text => text.Contains(marker))
            .Should().BeFalse("the exception message must not be logged");
    }

    private sealed class PublishedMessages : IPublishObserver
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<object> _messages = new();

        public async Task<T> WaitForAsync<T>(Func<T, bool> matches) where T : class
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            T? found;
            while ((found = _messages.OfType<T>().FirstOrDefault(matches)) is null)
            {
                if (watch.Elapsed > TimeSpan.FromSeconds(30))
                    throw new TimeoutException($"No matching {typeof(T).Name} was published.");
                await Task.Delay(20);
            }

            return found;
        }

        public Task PrePublish<T>(PublishContext<T> context) where T : class => Task.CompletedTask;

        public Task PostPublish<T>(PublishContext<T> context) where T : class
        {
            _messages.Enqueue(context.Message);
            return Task.CompletedTask;
        }

        public Task PublishFault<T>(PublishContext<T> context, Exception exception) where T : class =>
            Task.CompletedTask;
    }

    private sealed class FailingResultPublish(string error) : IPublishObserver
    {
        public Task PrePublish<T>(PublishContext<T> context) where T : class =>
            context.Message is TransactionProcessedMessage
                ? Task.FromException(new InvalidOperationException(error))
                : Task.CompletedTask;

        public Task PostPublish<T>(PublishContext<T> context) where T : class => Task.CompletedTask;

        public Task PublishFault<T>(PublishContext<T> context, Exception exception) where T : class =>
            Task.CompletedTask;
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
            ["CardNumber"] = cardNumber, ["AvailableLimit"] = Limit, ["CreditLimit"] = CreditLimit,
            ["InitialBalance"] = Balance,
            ["InitDate"] = BackendFinanceClient.PastInitDate
        };
        if (id is not null) form["Id"] = id.Value.ToString();
        return form;
    }

    private static Dictionary<string, string> TransactionForm(Guid accountId, string description, string note,
        Guid? id = null)
    {
        var form = new Dictionary<string, string>
        {
            ["AccountId"] = accountId.ToString(), ["TransactionDate"] = "2026-10-02T00:00:00Z",
            ["RevenueAmount"] = Revenue, ["SpentAmount"] = Spent, ["Balance"] = Balance,
            ["Description"] = description, ["Note"] = note, ["AvailableLimitManual"] = ManualLimit,
            ["AvailableLimitBank"] = BankLimit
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
