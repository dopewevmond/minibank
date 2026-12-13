using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MiniBank.Api.Messaging;

namespace MiniBank.Api.Common;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly IProblemDetailsService _problemDetailsService;
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(
        IProblemDetailsService problemDetailsService,
        ILogger<GlobalExceptionHandler> logger)
    {
        _problemDetailsService = problemDetailsService;
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var correlationId = CorrelationIdContext.GetOrCreate(httpContext);

        var (statusCode, title, detail, errorCode, errors) = exception switch
        {
            DomainException domainEx => (
                domainEx.StatusCode,
                GetTitle(domainEx.StatusCode),
                domainEx.Message,
                domainEx.ErrorCode,
                (IDictionary<string, string[]>?)null),

            ValidationException validationEx => (
                StatusCodes.Status400BadRequest,
                "Validation Failed",
                "One or more validation errors occurred.",
                ErrorCodes.ValidationError,
                validationEx.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray())),

            DbUpdateConcurrencyException => (
                StatusCodes.Status409Conflict,
                "Concurrency Conflict",
                "The resource was modified concurrently. Please retry the operation.",
                ErrorCodes.ConcurrencyConflict,
                (IDictionary<string, string[]>?)null),

            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                "An unexpected error occurred while processing your request.",
                ErrorCodes.InternalError,
                (IDictionary<string, string[]>?)null)
        };

        if (statusCode >= 500)
        {
            _logger.LogError(
                exception,
                "Unhandled exception occurred for {Method} {Path} with CorrelationId {CorrelationId}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                correlationId);
        }
        else
        {
            _logger.LogWarning(
                "Request failed with {ErrorCode} ({StatusCode}) for {Method} {Path} with CorrelationId {CorrelationId}",
                errorCode,
                statusCode,
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                correlationId);
        }

        ProblemDetails problemDetails = errors is not null
            ? new ValidationProblemDetails(errors)
            : new ProblemDetails();

        problemDetails.Status = statusCode;
        problemDetails.Title = title;
        problemDetails.Detail = detail;
        problemDetails.Type = $"https://minibank.local/errors/{errorCode.ToLowerInvariant()}";
        problemDetails.Instance = httpContext.Request.Path;
        problemDetails.Extensions["errorCode"] = errorCode;
        problemDetails.Extensions["correlationId"] = correlationId;

        httpContext.Response.StatusCode = statusCode;

        return await _problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = problemDetails
        });
    }

    private static string GetTitle(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "Bad Request",
        StatusCodes.Status401Unauthorized => "Unauthorized",
        StatusCodes.Status403Forbidden => "Forbidden",
        StatusCodes.Status404NotFound => "Not Found",
        StatusCodes.Status409Conflict => "Conflict",
        StatusCodes.Status422UnprocessableEntity => "Unprocessable Entity",
        _ => "Error"
    };
}
