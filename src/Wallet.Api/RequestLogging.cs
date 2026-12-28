using System.Diagnostics;

namespace Wallet.Api;

/// <summary>
/// Makes every request traceable (ADR 0017). The correlation ID is the trace ID ASP.NET Core
/// already creates for the request: it goes back to the client in a response header, and
/// every log entry written while handling the request carries it as its <c>TraceId</c>.
/// Each request is logged once, with its method, route, status, and duration, and never
/// with a request or response body.
/// </summary>
internal sealed partial class RequestLogging(RequestDelegate next, TimeProvider clock, ILogger<RequestLogging> logger)
{
    /// <summary>The response header that carries the correlation ID.</summary>
    public const string CorrelationIdHeader = "X-Correlation-Id";

    private static readonly object CorrelationIdKey = new();

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = CorrelationId(context);
        context.Items[CorrelationIdKey] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationIdHeader] = correlationId;
            return Task.CompletedTask;
        });

        var started = clock.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)";
            LogRequest(
                logger,
                context.Request.Method,
                route,
                context.Response.StatusCode,
                clock.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    /// <summary>
    /// The request's correlation ID: the same value as the <see cref="CorrelationIdHeader"/>
    /// response header.
    /// </summary>
    public static string CorrelationIdOf(HttpContext context) =>
        context.Items.TryGetValue(CorrelationIdKey, out var value) && value is string correlationId
            ? correlationId
            : CorrelationId(context);

    private static string CorrelationId(HttpContext context) =>
        Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;

    [LoggerMessage(
        EventName = "Request",
        Level = LogLevel.Information,
        Message = "{Method} {Route} answered {StatusCode} in {DurationMs} ms")]
    private static partial void LogRequest(ILogger logger, string method, string route, int statusCode, double durationMs);
}
