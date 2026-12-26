using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using CoreFinance.Api.Tests.Integration;
using CoreFinance.Migrations;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Tests.Shared.Helpers;

namespace CoreFinance.Api.Tests.Helpers;

/// <summary>
///     One captured log event with its rendered message, properties and exception text. (EN)<br />
///     Một sự kiện log đã bắt, gồm message đã render, các property và nội dung exception. (VI)
/// </summary>
public sealed record CapturedLog(
    LogEventLevel Level,
    string Template,
    string Message,
    IReadOnlyDictionary<string, string> Properties,
    string? Exception)
{
    public string? Property(string name) => Properties.GetValueOrDefault(name);
}

/// <summary>
///     One captured activity: its source, operation, trace id, status and every text part it carries. (EN)<br />
///     Một activity đã bắt: source, operation, trace id, status và mọi phần chữ nó mang theo. (VI)
/// </summary>
public sealed record CapturedActivity(
    string Source,
    string Operation,
    string TraceId,
    ActivityStatusCode Status,
    IReadOnlyList<(string Part, string Text)> Parts);

/// <summary>
///     The real API host with the MassTransit test harness, capturing every log event and activity. It runs on EF
///     InMemory by default, or on its own PostgreSQL database when created with <see cref="CreateOnPostgresAsync" />. (EN)<br />
///     Host API thật với MassTransit test harness, bắt mọi sự kiện log và activity. Mặc định chạy trên EF InMemory, hoặc
///     trên database PostgreSQL riêng khi tạo bằng <see cref="CreateOnPostgresAsync" />. (VI)
/// </summary>
public sealed class LogPrivacyHost : WebApplicationFactory<Program>
{
    // Matched by operation name: the API registers its own ActivitySource, which ASP.NET Core hosting then uses too.
    public const string ServerOperation = "Microsoft.AspNetCore.Hosting.HttpRequestIn";

    private readonly string _databaseName = $"LogPrivacy_{Guid.CreateVersion7():N}";
    private readonly ConcurrentQueue<CapturedLog> _logs = new();
    private readonly ConcurrentQueue<CapturedActivity> _activities = new();
    private readonly ActivityListener? _listener;
    private readonly Action<IServiceCollection>? _overrideServices;
    private readonly string? _postgresConnectionString;
    private bool _postgresDatabaseCreated;

    public LogPrivacyHost(Action<IServiceCollection>? overrideServices = null) : this(overrideServices, null)
    {
    }

    private LogPrivacyHost(Action<IServiceCollection>? overrideServices, string? postgresConnectionString)
    {
        _overrideServices = overrideServices;
        _postgresConnectionString = postgresConnectionString;
        TestJwt.Configure();
        // On PostgreSQL, spans are read from the app's own tracer provider instead: a listener that samples every source
        // would see spans the app never exports, and would see them before the app's processors have run.
        if (postgresConnectionString is not null) return;

        _listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => _activities.Enqueue(Capture(activity))
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public IReadOnlyList<CapturedLog> Logs => _logs.ToArray();

    public IReadOnlyList<CapturedActivity> Activities => _activities.ToArray();

    /// <summary>
    ///     Opt-in real Npgsql mode: a throwaway database on the loopback server of TIHOMO_TEST_PG, migrated from the EF
    ///     migrations and dropped on dispose. The host runs as Production, so the API registers its own DbContext and
    ///     tracing. (EN)<br />
    ///     Chế độ Npgsql thật, phải chọn riêng: database dùng một lần trên server loopback của TIHOMO_TEST_PG, migrate từ
    ///     EF migrations và xóa khi dispose. Host chạy như Production nên API tự đăng ký DbContext và tracing của nó. (VI)
    /// </summary>
    public static async Task<LogPrivacyHost> CreateOnPostgresAsync()
    {
        var configured = ExternalBackend.Require("TIHOMO_TEST_PG");
        // The guard runs before any connection is opened or any database is created.
        Thm3PostgresFixture.EnsureLoopbackHost(configured);
        // Match the actual application's timestamp-without-time-zone compatibility setting.
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        var connectionString = new NpgsqlConnectionStringBuilder(configured)
        {
            Database = $"logprivacy_{Guid.NewGuid():N}"
        }.ConnectionString;

        var host = new LogPrivacyHost(null, connectionString);
        try
        {
            await host.ExecuteOnServerAsync($"CREATE DATABASE \"{host.PostgresDatabaseName}\"");
            host._postgresDatabaseCreated = true;
            await using var context = new CoreFinanceDbContext(
                DesignTimeDbContextFactory.CreateOptions(connectionString), null!);
            await context.GetService<IMigrator>().MigrateAsync();
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (!_postgresDatabaseCreated) return;

        _postgresDatabaseCreated = false;
        await using var ownPool = new NpgsqlConnection(_postgresConnectionString);
        NpgsqlConnection.ClearPool(ownPool);
        // The name is generated privately by this host; never target another database.
        await ExecuteOnServerAsync($"DROP DATABASE IF EXISTS \"{PostgresDatabaseName}\" WITH (FORCE)");
    }

    /// <summary>
    ///     Waits for the server activity of a request, which stops after the client already has the response. (EN)<br />
    ///     Chờ activity phía server của request, activity này dừng sau khi client đã nhận response. (VI)
    /// </summary>
    public async Task WaitForRequestTraceAsync(string traceId)
    {
        var waited = Stopwatch.StartNew();
        while (!_activities.Any(activity => activity.Operation == ServerOperation && activity.TraceId == traceId))
        {
            if (waited.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException("No server activity was captured for the request trace id.");
            await Task.Delay(10);
        }
    }

    /// <summary>
    ///     Lists the log calls and trace parts that carry a forbidden value, without echoing any captured content. (EN)<br />
    ///     Liệt kê lời gọi log và phần trace chứa giá trị cấm, không in lại nội dung đã bắt. (VI)
    /// </summary>
    public IReadOnlyList<string> FindLeaks(params (string Label, string Value)[] forbidden)
    {
        List<string> LabelsIn(string text) => forbidden
            .Where(item => text.Contains(item.Value, StringComparison.OrdinalIgnoreCase))
            .Select(item => item.Label)
            .ToList();

        var leaks = new List<string>();
        foreach (var log in _logs)
        {
            var parts = log.Properties.Select(property => (Part: $"property {property.Key}", Text: property.Value))
                .Append((Part: "message", Text: log.Message))
                .Append((Part: "exception", Text: log.Exception ?? string.Empty));
            var found = parts.SelectMany(part => LabelsIn(part.Text).Select(label => (Label: label, part.Part))).ToList();
            if (found.Count == 0) continue;

            // Some calls pass user data as the template itself, so a template is only shown when it is clean.
            var template = LabelsIn(log.Template).Count > 0 ? "(template holds submitted data)" : log.Template;
            leaks.Add($"log {log.Property("SourceContext")} [{log.Level}] '{template[..Math.Min(template.Length, 60)]}': "
                      + $"{string.Join(", ", found.Select(item => item.Label).Distinct())} "
                      + $"in {string.Join(", ", found.Select(item => item.Part).Distinct())}");
        }

        leaks.AddRange(
            from activity in _activities
            from part in activity.Parts
            from label in LabelsIn(part.Text)
            select $"trace {activity.Source} {part.Part}: {label}");

        return leaks.Distinct().ToList();
    }

    /// <summary>
    ///     Waits for a log written after the client has stopped waiting for the server. (EN)<br />
    ///     Chờ một log được ghi sau khi client đã thôi chờ server. (VI)
    /// </summary>
    public async Task<CapturedLog> WaitForLogAsync(Func<CapturedLog, bool> matches)
    {
        var waited = Stopwatch.StartNew();
        CapturedLog? found;
        while ((found = _logs.FirstOrDefault(matches)) is null)
        {
            if (waited.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException("The expected log was not captured.");
            await Task.Delay(10);
        }

        return found;
    }

    /// <summary>
    ///     A logger with only the minimum levels of one shipped settings file, to ask what that file lets through. (EN)<br />
    ///     Logger chỉ có các mức log tối thiểu của một file cấu hình đang phát hành, để hỏi file đó cho qua những gì. (VI)
    /// </summary>
    public Serilog.Core.Logger CreateShippedLevelLogger(string fileName)
    {
        var shipped = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Services.GetRequiredService<IHostEnvironment>().ContentRootPath, fileName),
                optional: false)
            .Build();
        var levels = new ConfigurationBuilder()
            .AddInMemoryCollection(shipped.AsEnumerable().Where(entry => entry.Value != null
                && entry.Key.StartsWith("Serilog:MinimumLevel", StringComparison.Ordinal)))
            .Build();

        return new LoggerConfiguration().ReadFrom.Configuration(levels).CreateLogger();
    }

    public string? ActivityTag(string traceId, string operation, string tag) => _activities
        .Where(activity => activity.TraceId == traceId && activity.Operation == operation)
        .SelectMany(activity => activity.Parts)
        .FirstOrDefault(part => part.Part == $"tag {tag}").Text;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Testing skips the API's own DbContext registration, which the InMemory mode replaces.
        builder.UseEnvironment(_postgresConnectionString is null ? "Testing" : "Production");
        if (_postgresConnectionString is not null)
        {
            builder.UseSetting($"ConnectionStrings:{CoreFinanceDbContext.DEFAULT_CONNECTION_STRING}",
                _postgresConnectionString);
            builder.UseSetting("RecurringGeneration:Enabled", "false");
        }

        // An unresolvable broker: if the harness ever stopped replacing RabbitMQ, the import tests would fail loudly.
        builder.UseSetting("RabbitMQ:Host", "rabbitmq.invalid");
        builder.ConfigureTestServices(services =>
        {
            if (_postgresConnectionString is null)
                services.AddDbContext<CoreFinanceDbContext>(options =>
                {
                    options.UseInMemoryDatabase(_databaseName);
                    options.ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));
                });
            else
                // Appended after every processor and exporter of Program.cs.
                services.ConfigureOpenTelemetryTracerProvider(tracing =>
                    tracing.AddProcessor(new CaptureProcessor(_activities)));
            services.AddMassTransitTestHarness(harness =>
                harness.SetTestTimeouts(testInactivityTimeout: TimeSpan.FromSeconds(10)));
            services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(provider => new SerilogLoggerFactory(
                CreateLogger(provider.GetRequiredService<IHostEnvironment>().ContentRootPath), dispose: true)));
            _overrideServices?.Invoke(services);
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _listener?.Dispose();
        base.Dispose(disposing);
    }

    private string PostgresDatabaseName => new NpgsqlConnectionStringBuilder(_postgresConnectionString).Database!;

    private async Task ExecuteOnServerAsync(string sql)
    {
        var administrationConnectionString = new NpgsqlConnectionStringBuilder(_postgresConnectionString)
        {
            Database = "postgres",
            Pooling = false
        }.ConnectionString;
        await using var connection = new NpgsqlConnection(administrationConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    // The levels and enrichers of the shipped appsettings.json, with its sinks swapped for the in-memory one.
    private Serilog.Core.Logger CreateLogger(string contentRootPath)
    {
        var shipped = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(contentRootPath, "appsettings.json"), optional: false)
            .Build();
        var withoutSinks = new ConfigurationBuilder()
            .AddInMemoryCollection(shipped.AsEnumerable()
                .Where(entry => entry.Value != null && !entry.Key.StartsWith("Serilog:WriteTo", StringComparison.Ordinal)))
            .Build();

        return new LoggerConfiguration()
            .ReadFrom.Configuration(withoutSinks)
            .MinimumLevel.Verbose()
            // The API's own authentication events log under a Microsoft.* category, which the override would hide.
            .MinimumLevel.Override(typeof(JwtBearerEvents).FullName!, LogEventLevel.Verbose)
            .Enrich.FromLogContext()
            .WriteTo.Sink(new MemorySink(_logs))
            .CreateLogger();
    }

    private static CapturedActivity Capture(Activity activity)
    {
        var parts = new List<(string Part, string Text)>
        {
            ("name", activity.OperationName),
            ("display name", activity.DisplayName),
            ("status description", activity.StatusDescription ?? string.Empty)
        };
        parts.AddRange(activity.TagObjects.Select(tag => ($"tag {tag.Key}", TagText(tag.Value))));
        foreach (var activityEvent in activity.Events)
        {
            parts.Add(("event name", activityEvent.Name));
            parts.AddRange(activityEvent.Tags.Select(tag => ($"event {activityEvent.Name} tag {tag.Key}", TagText(tag.Value))));
        }

        return new CapturedActivity(activity.Source.Name, activity.OperationName, activity.TraceId.ToString(),
            activity.Status, parts);
    }

    private static string TagText(object? value) => value is IEnumerable values and not string
        ? string.Join(",", values.Cast<object?>())
        : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private sealed class CaptureProcessor(ConcurrentQueue<CapturedActivity> activities) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => activities.Enqueue(Capture(data));
    }

    private sealed class MemorySink(ConcurrentQueue<CapturedLog> logs) : ILogEventSink
    {
        public void Emit(LogEvent logEvent) => logs.Enqueue(new CapturedLog(
            logEvent.Level,
            logEvent.MessageTemplate.Text,
            logEvent.RenderMessage(CultureInfo.InvariantCulture),
            logEvent.Properties.ToDictionary(property => property.Key, property => Text(property.Value)),
            logEvent.Exception?.ToString()));

        private static string Text(LogEventPropertyValue value) => value is ScalarValue scalar
            ? Convert.ToString(scalar.Value, CultureInfo.InvariantCulture) ?? string.Empty
            : value.ToString(null, CultureInfo.InvariantCulture);
    }
}
