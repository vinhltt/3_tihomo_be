using System.Diagnostics;
using OpenTelemetry;

namespace CoreFinance.Api.Infrastructures.Telemetry;

/// <summary>
///     Removes from every span what can repeat submitted data: SQL text, the URL query string, exception messages and
///     status descriptions. Error status, error type and stack stay. Register it before the exporters. (EN)<br />
///     Gỡ khỏi mọi span những phần có thể lặp lại dữ liệu đã gửi: câu SQL, query string của URL, message của exception
///     và status description. Status lỗi, loại lỗi và stack được giữ. Đăng ký trước các exporter. (VI)
/// </summary>
public sealed class SensitiveTraceDataProcessor : BaseProcessor<Activity>
{
    // An exception event cannot be edited once it is on a span, so its message is kept out while .NET builds it.
    private readonly ActivityListener _exceptionEventListener = new()
    {
        ShouldListenTo = _ => true,
        ExceptionRecorder = RemoveExceptionMessage
    };

    public SensitiveTraceDataProcessor() => ActivitySource.AddActivityListener(_exceptionEventListener);

    /// <inheritdoc />
    public override void OnEnd(Activity data)
    {
        // A null value removes the tag.
        data.SetTag("db.query.text", null);
        data.SetTag("db.statement", null);
        data.SetTag("url.query", null);
        // A status description is often the exception message. Setting the status again clears it.
        if (data.Status == ActivityStatusCode.Error) data.SetStatus(ActivityStatusCode.Error);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing) _exceptionEventListener.Dispose();
        base.Dispose(disposing);
    }

    // Activity.AddException fills in only the keys that are absent, so a null value here keeps the message out.
    private static void RemoveExceptionMessage(Activity activity, Exception exception, ref TagList tags)
    {
        tags.Add("exception.message", null);
        // The default stack trace is Exception.ToString(), which repeats the message.
        tags.Add("exception.stacktrace", exception.StackTrace);
    }
}
