using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using MassTransit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;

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
///     The real API host on EF InMemory and the MassTransit test harness, capturing every log event and activity. (EN)<br />
///     Host API thật trên EF InMemory và MassTransit test harness, bắt mọi sự kiện log và activity. (VI)
/// </summary>
public sealed class LogPrivacyHost : WebApplicationFactory<Program>
{
    // Matched by operation name: the API registers its own ActivitySource, which ASP.NET Core hosting then uses too.
    private const string ServerOperation = "Microsoft.AspNetCore.Hosting.HttpRequestIn";

    private readonly string _databaseName = $"LogPrivacy_{Guid.CreateVersion7():N}";
    private readonly ConcurrentQueue<CapturedLog> _logs = new();
    private readonly ConcurrentQueue<CapturedActivity> _activities = new();
    private readonly ActivityListener _listener;
    private readonly Action<IServiceCollection>? _overrideServices;

    public LogPrivacyHost(Action<IServiceCollection>? overrideServices = null)
    {
        _overrideServices = overrideServices;
        TestJwt.Configure();
        _listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => _activities.Enqueue(Capture(activity))
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public IReadOnlyList<CapturedLog> Logs => _logs.ToArray();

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
        builder.UseEnvironment("Testing");
        // An unresolvable broker: if the harness ever stopped replacing RabbitMQ, the import tests would fail loudly.
        builder.UseSetting("RabbitMQ:Host", "rabbitmq.invalid");
        builder.ConfigureTestServices(services =>
        {
            services.AddDbContext<CoreFinanceDbContext>(options =>
            {
                options.UseInMemoryDatabase(_databaseName);
                options.ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning));
            });
            services.AddMassTransitTestHarness(harness =>
                harness.SetTestTimeouts(testInactivityTimeout: TimeSpan.FromSeconds(10)));
            services.Replace(ServiceDescriptor.Singleton<ILoggerFactory>(provider => new SerilogLoggerFactory(
                CreateLogger(provider.GetRequiredService<IHostEnvironment>().ContentRootPath), dispose: true)));
            _overrideServices?.Invoke(services);
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _listener.Dispose();
        base.Dispose(disposing);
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
            ("display name", activity.DisplayName),
            ("status description", activity.StatusDescription ?? string.Empty)
        };
        parts.AddRange(activity.TagObjects.Select(tag => ($"tag {tag.Key}", TagText(tag.Value))));
        foreach (var activityEvent in activity.Events)
        {
            parts.Add(("event name", activityEvent.Name));
            parts.AddRange(activityEvent.Tags.Select(tag => ($"event {activityEvent.Name} tag {tag.Key}", TagText(tag.Value))));
        }

        return new CapturedActivity(activity.Source.Name, activity.OperationName, activity.TraceId.ToString(), parts);
    }

    private static string TagText(object? value) => value is IEnumerable values and not string
        ? string.Join(",", values.Cast<object?>())
        : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private sealed record CapturedActivity(
        string Source,
        string Operation,
        string TraceId,
        IReadOnlyList<(string Part, string Text)> Parts);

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
