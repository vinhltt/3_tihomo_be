using System.Diagnostics;
using Serilog.Context;

namespace CoreFinance.Api.Middleware;

/// <summary>
///     Middleware to handle correlation ID tracking and structured logging
///     Middleware để xử lý correlation ID tracking và structured logging
/// </summary>
public class CorrelationMiddleware(RequestDelegate next, ILogger<CorrelationMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // Use TraceId as primary correlation identifier - more standards-compliant
        // Sử dụng TraceId làm identifier chính - tuân thủ chuẩn W3C
        var traceId = GetOrCreateTraceId(context);
        
        // Add TraceId to Serilog context for all logs in this request
        using (LogContext.PushProperty("TraceId", traceId))
        using (LogContext.PushProperty("RequestPath", context.Request.Path))
        using (LogContext.PushProperty("RequestMethod", context.Request.Method))
        {
            var stopwatch = Stopwatch.StartNew();

            logger.LogInformation("Request started: {Method} {Path}",
                context.Request.Method, context.Request.Path);

            try
            {
                await next(context);

                stopwatch.Stop();
                logger.LogInformation(
                    "Request completed: {Method} {Path} - Status: {StatusCode} - Duration: {ElapsedMs}ms",
                    context.Request.Method,
                    context.Request.Path,
                    context.Response.StatusCode,
                    stopwatch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client is gone, so no response reaches it and the request did not fail on the server.
                stopwatch.Stop();
                logger.LogInformation(
                    "Request aborted by client: {Method} {Path} - Status: {StatusCode} - Duration: {ElapsedMs}ms",
                    context.Request.Method,
                    context.Request.Path,
                    StatusCodes.Status499ClientClosedRequest,
                    stopwatch.ElapsedMilliseconds);
                throw;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                // Before the response starts the client gets 500, while Response.StatusCode still reads 200.
                var statusCode = context.Response.HasStarted
                    ? context.Response.StatusCode
                    : StatusCodes.Status500InternalServerError;
                logger.LogError(
                    "Request failed: {Method} {Path} - Status: {StatusCode} - Duration: {ElapsedMs}ms - ErrorType: {ErrorType} - StackTrace: {StackTrace}",
                    context.Request.Method,
                    context.Request.Path,
                    statusCode,
                    stopwatch.ElapsedMilliseconds,
                    ex.GetErrorType(),
                    ex.StackTrace);
                throw;
            }
        }
    }

    private string GetOrCreateTraceId(HttpContext context)
    {
        // First try to get TraceId from current OpenTelemetry Activity
        var currentTraceId = Activity.Current?.TraceId.ToString();
        if (!string.IsNullOrEmpty(currentTraceId) && currentTraceId != "00000000000000000000000000000000")
        {
            // Add to response header for client reference
            context.Response.Headers["X-Trace-ID"] = currentTraceId;
            return currentTraceId;
        }

        // Try to get from incoming header (for external clients)
        if (context.Request.Headers.TryGetValue("X-Trace-ID", out var headerValue))
        {
            var traceId = headerValue.FirstOrDefault();
            if (!string.IsNullOrEmpty(traceId))
            {
                // Add to response header
                context.Response.Headers["X-Trace-ID"] = traceId;
                return traceId;
            }
        }

        // Generate new TraceId as fallback
        var newTraceId = Guid.CreateVersion7().ToString("N"); // 32 chars hex, similar to OpenTelemetry format
        context.Response.Headers["X-Trace-ID"] = newTraceId;
        context.Items["TraceId"] = newTraceId;

        return newTraceId;
    }
}

/// <summary>
///     Names an exception for logs without its message, which can repeat submitted data (EN)<br />
///     Định danh exception cho log mà không dùng message, vì message có thể lặp lại dữ liệu đã gửi (VI)
/// </summary>
public static class ExceptionLogExtensions
{
    /// <summary>
    ///     Type names of the exception and its inner exceptions, outermost first (EN)<br />
    ///     Tên kiểu của exception và các inner exception, ngoài cùng trước (VI)
    /// </summary>
    public static string GetErrorType(this Exception exception) =>
        exception.InnerException is { } inner
            ? $"{exception.GetType().FullName} -> {inner.GetErrorType()}"
            : exception.GetType().FullName!;
}
