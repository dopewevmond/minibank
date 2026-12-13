using Serilog.Context;

namespace MiniBank.Api.Messaging;

public static class CorrelationIdContext
{
    public const string HeaderName = "X-Correlation-Id";
    public const string MessagePropertyName = "CorrelationId";
    private const string HttpContextItemKey = "MiniBank.CorrelationId";

    public static string GetOrCreate(HttpContext? httpContext)
    {
        if (httpContext is null)
        {
            return Guid.NewGuid().ToString("D");
        }

        if (httpContext.Items.TryGetValue(HttpContextItemKey, out var existing) &&
            existing is string existingId &&
            !string.IsNullOrWhiteSpace(existingId))
        {
            return existingId;
        }

        var headerValue = httpContext.Request.Headers[HeaderName].FirstOrDefault();
        var correlationId = !string.IsNullOrWhiteSpace(headerValue) && headerValue.Length <= 128
            ? headerValue.Trim()
            : Guid.NewGuid().ToString("D");

        httpContext.Items[HttpContextItemKey] = correlationId;
        return correlationId;
    }
}

public sealed class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = CorrelationIdContext.GetOrCreate(context);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationIdContext.HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty(CorrelationIdContext.MessagePropertyName, correlationId))
        {
            await _next(context);
        }
    }
}
