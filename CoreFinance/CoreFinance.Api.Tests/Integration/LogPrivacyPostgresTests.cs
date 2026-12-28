using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreFinance.Api.Middleware;
using CoreFinance.Api.Tests.Helpers;
using Npgsql;
using Serilog.Events;

namespace CoreFinance.Api.Tests.Integration;

/// <summary>
///     Sends marker values through the real API host on PostgreSQL and requires logs and exported spans to stay free of
///     them, of SQL text and of query strings. EF InMemory produces no SQL, so these cases need a real server. (EN)<br />
///     Gửi giá trị đánh dấu qua host API thật trên PostgreSQL, yêu cầu log và span được export không chứa chúng, không
///     chứa câu SQL và query string. EF InMemory không sinh SQL nên các case này cần server thật. (VI)
/// </summary>
[Trait("Category", "Characterization")]
[Trait("Suite", "LogPrivacyRelational")]
public class LogPrivacyPostgresTests
{
    // Differ from the InMemory suite's amounts: its listener sees every span of the test process.
    private const string Balance = "5528140.63";
    private const string Spent = "4417260.87";
    private const string Revenue = "3306180.29";

    private static readonly Regex SqlStatement = new(@"\b(SELECT|INSERT INTO|UPDATE|DELETE FROM)\s");

    private readonly Guid _userId = Guid.CreateVersion7();

    /// <summary>
    ///     (EN) Creating an account and a transaction leaves their texts and amounts out of logs and spans.<br />
    ///     (VI) Tạo account và giao dịch không để nội dung và số tiền vào log và span.
    /// </summary>
    [Fact]
    public async Task CreateRequests_ShouldNotCopyMarkersIntoLogsOrSpans()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        using var client = CreateClient(host);
        var markers = Markers.New();

        var traceIds = await CreateAccountAndTransactionAsync(host, client, markers);

        AssertTraced(host, traceIds);
        AssertNoLeaks(host, markers.Forbidden);
    }

    /// <summary>
    ///     (EN) Filtering by description, search value and amount leaves those values out of logs and spans.<br />
    ///     (VI) Lọc theo mô tả, search value và số tiền không để các giá trị đó vào log và span.
    /// </summary>
    [Fact]
    public async Task FilterRequests_ShouldNotCopyMarkersIntoLogsOrSpans()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        using var client = CreateClient(host);
        var markers = Markers.New();
        await CreateAccountAndTransactionAsync(host, client, markers);

        var traceIds = new[]
        {
            await FilterAsync(host, client, "/api/Transaction/filter", new { searchValue = markers.Description }),
            await FilterAsync(host, client, "/api/Transaction/filter",
                Details("Description", markers.Description, "Contains")),
            await FilterAsync(host, client, "/api/Transaction/filter", Details("SpentAmount", Spent, "Equal")),
            await FilterAsync(host, client, "/api/Account/filter", new { searchValue = markers.AccountName }),
            await FilterAsync(host, client, "/api/Account/filter", Details("InitialBalance", Balance, "Equal"))
        };

        AssertTraced(host, traceIds);
        AssertNoLeaks(host, markers.Forbidden);
    }

    /// <summary>
    ///     (EN) Marker values in a query string appear in no log or span of a request that reads the database.<br />
    ///     (VI) Giá trị đánh dấu trong query string không xuất hiện trong log hay span của request đọc database.
    /// </summary>
    [Fact]
    public async Task QueryStringRequest_ShouldNotCopyMarkersIntoLogsOrSpans()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        using var client = CreateClient(host);
        var search = Marker();

        var traceId = await SendAsync(host, client,
            new HttpRequestMessage(HttpMethod.Get, $"/api/Account/selections?search={search}&balance={Balance}"));

        AssertTraced(host, traceId);
        AssertNoLeaks(host, [("query text", search), ("query amount", Balance)]);
    }

    /// <summary>
    ///     (EN) An insert rejected by a column limit fails in PostgreSQL and leaves the submitted values out of logs and
    ///     spans.<br />
    ///     (VI) Lệnh insert bị giới hạn độ dài cột từ chối lỗi ở PostgreSQL và không để giá trị đã gửi vào log và span.
    /// </summary>
    [Fact]
    public async Task FailedDatabaseCommand_ShouldNotCopyMarkersIntoLogsOrSpans()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        using var client = CreateClient(host);
        var markers = Markers.New();
        var accountId = Guid.CreateVersion7();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<CoreFinanceDbContext>();
            context.Accounts.Add(new Account
            {
                Id = accountId, UserId = _userId, Name = "Seeded account", Type = AccountType.Bank, Currency = "USD"
            });
            await context.SaveChangesAsync();
        }

        // No validator limits the transaction code, so only the database can reject the row.
        var form = TransactionForm(accountId, markers);
        form["TransactionCode"] = new string('x', 51);
        var request = () => client.PostAsync("/api/Transaction", new FormUrlEncodedContent(form));

        var failure = await request.Should().ThrowAsync<DbUpdateException>();
        failure.WithInnerException<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.StringDataRightTruncation);
        var errorLog = host.Logs.Single(log => log.Level == LogEventLevel.Error
                                               && log.Property("SourceContext") == typeof(CorrelationMiddleware).FullName);
        var traceId = errorLog.Property("TraceId")!;
        await host.WaitForRequestTraceAsync(traceId);
        DatabaseSpans(host, traceId).Should().Contain(span => span.Status == ActivityStatusCode.Error,
            "the failed command must be traced, or the leak check proves nothing about it");
        AssertNoLeaks(host, markers.Forbidden);
    }

    /// <summary>
    ///     (EN) A command PostgreSQL rejects with the value in its message exports a span that keeps the error status, type
    ///     and stack, without the message or a status description.<br />
    ///     (VI) Lệnh bị PostgreSQL từ chối với message lặp lại giá trị được export thành span còn status lỗi, loại lỗi và
    ///     stack, không còn message hay status description.
    /// </summary>
    [Fact]
    public async Task FailedCommandSpan_ShouldKeepErrorTypeWithoutExceptionMessage()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        var marker = Marker();
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CoreFinanceDbContext>();
        using var parent = new Activity("rejected command").Start();

        // No API path makes PostgreSQL repeat a value in a message, so the command uses the app's context directly.
        var command = () => context.Database.ExecuteSqlAsync($"SELECT CAST({marker} AS integer)");

        var failure = await command.Should().ThrowAsync<PostgresException>();
        failure.Which.MessageText.Should().Contain(marker, "otherwise the leak check proves nothing");
        var span = DatabaseSpans(host, parent.TraceId.ToString()).Single(item => item.Status == ActivityStatusCode.Error);
        span.Parts.Select(part => part.Part).Should()
            .Contain(["tag error.type", "event exception tag exception.type", "event exception tag exception.stacktrace"]);
        // .NET keeps the key with a null value, which holds no text.
        span.Parts.Where(part => part.Part == "event exception tag exception.message").Should()
            .OnlyContain(part => part.Text == string.Empty);
        span.Parts.Single(part => part.Part == "status description").Text.Should().BeEmpty();
        AssertNoLeaks(host, [("rejected value", marker)]);
    }

    /// <summary>
    ///     (EN) The Npgsql spans of writes and filters carry no SQL text, as a tag or as an event.<br />
    ///     (VI) Span Npgsql của thao tác ghi và lọc không mang câu SQL, dù ở tag hay event.
    /// </summary>
    [Fact]
    public async Task DatabaseSpans_ShouldNotCarrySqlText()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        using var client = CreateClient(host);
        var markers = Markers.New();

        var traceIds = (await CreateAccountAndTransactionAsync(host, client, markers))
            .Append(await FilterAsync(host, client, "/api/Transaction/filter",
                Details("Description", markers.Description, "Contains")))
            .ToArray();

        AssertTraced(host, traceIds);
        var carriers = (
            from span in traceIds.SelectMany(traceId => DatabaseSpans(host, traceId))
            from part in span.Parts
            where part.Part.EndsWith("tag db.statement", StringComparison.Ordinal)
                  || part.Part.EndsWith("tag db.query.text", StringComparison.Ordinal)
                  || SqlStatement.IsMatch(part.Text)
            select part.Part).Distinct().ToList();
        // Part names only: the failure never echoes the statement.
        carriers.Should().BeEmpty("an SQL statement can hold submitted values as literals");
    }

    /// <summary>
    ///     (EN) HTTP server spans carry no url.query tag, with or without a query string on the request.<br />
    ///     (VI) Span HTTP phía server không có tag url.query, dù request có query string hay không.
    /// </summary>
    [Fact]
    public async Task ServerSpans_ShouldNotCarryUrlQuery()
    {
        await using var host = await LogPrivacyHost.CreateOnPostgresAsync();
        using var client = CreateClient(host);

        var traceIds = new[]
        {
            await SendAsync(host, client,
                new HttpRequestMessage(HttpMethod.Get, $"/api/Account/selections?search={Marker()}")),
            await FilterAsync(host, client, "/api/Account/filter", new { searchValue = Marker() }, expectedRows: 0)
        };

        var spans = traceIds.Select(traceId => ServerSpan(host, traceId)).ToList();
        spans.Should().OnlyContain(span => span.Parts.Any(part => part.Part == "tag url.path"),
            "the ASP.NET Core instrumentation must have tagged the span, or the check proves nothing");
        spans.SelectMany(span => span.Parts).Where(part => part.Part == "tag url.query").Should()
            .BeEmpty("a query string can hold submitted values");
    }

    private HttpClient CreateClient(LogPrivacyHost host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = TestJwt.Bearer(_userId);
        return client;
    }

    private static async Task<string[]> CreateAccountAndTransactionAsync(LogPrivacyHost host, HttpClient client,
        Markers markers)
    {
        using var accountRequest = new HttpRequestMessage(HttpMethod.Post, "/api/Account")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["Name"] = markers.AccountName, ["Type"] = nameof(AccountType.Bank), ["Currency"] = "USD",
                ["CardNumber"] = markers.CardNumber, ["InitialBalance"] = Balance,
                ["InitDate"] = BackendFinanceClient.PastInitDate
            })
        };
        using var accountResponse = await client.SendAsync(accountRequest);
        accountResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var accountTraceId = await TraceIdAsync(host, accountResponse);
        var account = await accountResponse.Content.ReadFromJsonAsync<JsonElement>();

        var transactionTraceId = await SendAsync(host, client, new HttpRequestMessage(HttpMethod.Post, "/api/Transaction")
        {
            Content = new FormUrlEncodedContent(TransactionForm(account.GetProperty("id").GetGuid(), markers))
        });

        return [accountTraceId, transactionTraceId];
    }

    private static Dictionary<string, string> TransactionForm(Guid accountId, Markers markers) => new()
    {
        ["AccountId"] = accountId.ToString(), ["TransactionDate"] = "2026-10-02T00:00:00Z",
        ["RevenueAmount"] = Revenue, ["SpentAmount"] = Spent, ["Balance"] = Balance,
        ["Description"] = markers.Description, ["Note"] = markers.Note
    };

    private static object Details(string attributeName, string value, string filterType) => new
    {
        filter = new { logicalOperator = "And", details = new[] { new { attributeName, value, filterType } } }
    };

    // The row count proves the value reached the query: a filter that was dropped would leave nothing to leak.
    private static async Task<string> FilterAsync(LogPrivacyHost host, HttpClient client, string url, object body,
        int expectedRows = 1)
    {
        using var response = await client.PostAsJsonAsync(url, body);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await response.Content.ReadFromJsonAsync<JsonElement>();
        page.GetProperty("pagination").GetProperty("totalRow").GetInt32().Should().Be(expectedRows);
        return await TraceIdAsync(host, response);
    }

    private static async Task<string> SendAsync(LogPrivacyHost host, HttpClient client, HttpRequestMessage request)
    {
        using (request)
        {
            using var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return await TraceIdAsync(host, response);
        }
    }

    private static async Task<string> TraceIdAsync(LogPrivacyHost host, HttpResponseMessage response)
    {
        var traceId = response.Headers.GetValues("X-Trace-ID").Single();
        await host.WaitForRequestTraceAsync(traceId);
        return traceId;
    }

    private static CapturedActivity ServerSpan(LogPrivacyHost host, string traceId) => host.Activities
        .Single(span => span.TraceId == traceId && span.Operation == LogPrivacyHost.ServerOperation);

    private static List<CapturedActivity> DatabaseSpans(LogPrivacyHost host, string traceId) => host.Activities
        .Where(span => span.TraceId == traceId && span.Source == "Npgsql")
        .ToList();

    // Without the request's log line, server span and Npgsql span, the absence of a marker proves nothing.
    private static void AssertTraced(LogPrivacyHost host, params string[] traceIds)
    {
        foreach (var traceId in traceIds)
        {
            host.Logs.Any(log => log.Property("TraceId") == traceId && log.Property("StatusCode") != null)
                .Should().BeTrue("the completion line of each request must be captured");
            ServerSpan(host, traceId);
            (DatabaseSpans(host, traceId).Count > 0).Should().BeTrue("each request must export an Npgsql span");
        }
    }

    // Short call and part descriptions only: a failure never prints the captured log or span.
    private static void AssertNoLeaks(LogPrivacyHost host, (string Label, string Value)[] forbidden)
    {
        var leaks = host.FindLeaks(forbidden);
        (leaks.Count == 0).Should().BeTrue("logs and spans must not carry submitted data:\n{0}",
            string.Join("\n", leaks));
    }

    // Short enough for the card number column, which PostgreSQL limits to 32 characters.
    private static string Marker() => $"mk{Guid.NewGuid():N}"[..28];

    private sealed record Markers(string AccountName, string CardNumber, string Description, string Note)
    {
        public (string Label, string Value)[] Forbidden =>
        [
            ("account name", AccountName), ("card number", CardNumber), ("description", Description), ("note", Note),
            ("balance", Balance), ("spent amount", Spent), ("revenue amount", Revenue)
        ];

        public static Markers New() => new(Marker(), Marker(), Marker(), Marker());
    }
}
