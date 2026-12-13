using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using MiniBank.Api.Common;
using NSubstitute;

namespace MiniBank.UnitTests;

public sealed class GlobalExceptionHandlerTests
{
    [Fact]
    public async Task TryHandleAsync_DomainException_WritesProblemDetailsWithErrorCode()
    {
        var problemDetailsService = Substitute.For<IProblemDetailsService>();
        ProblemDetailsContext? captured = null;
        problemDetailsService
            .TryWriteAsync(Arg.Do<ProblemDetailsContext>(ctx => captured = ctx))
            .Returns(ValueTask.FromResult(true));

        var logger = Substitute.For<ILogger<GlobalExceptionHandler>>();
        var handler = new GlobalExceptionHandler(problemDetailsService, logger);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/v1/transfers";

        var handled = await handler.TryHandleAsync(
            httpContext,
            DomainException.Unprocessable(ErrorCodes.InsufficientFunds, "Insufficient funds."),
            CancellationToken.None);

        Assert.True(handled);
        Assert.NotNull(captured);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, captured!.ProblemDetails.Status);
        Assert.Equal(ErrorCodes.InsufficientFunds, captured.ProblemDetails.Extensions["errorCode"]);
        Assert.True(captured.ProblemDetails.Extensions.ContainsKey("correlationId"));
    }

    [Fact]
    public async Task TryHandleAsync_UnexpectedException_HidesStackTraceAndInternalMessage()
    {
        var problemDetailsService = Substitute.For<IProblemDetailsService>();
        ProblemDetailsContext? captured = null;
        problemDetailsService
            .TryWriteAsync(Arg.Do<ProblemDetailsContext>(ctx => captured = ctx))
            .Returns(ValueTask.FromResult(true));

        var logger = Substitute.For<ILogger<GlobalExceptionHandler>>();
        var handler = new GlobalExceptionHandler(problemDetailsService, logger);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/v1/accounts";

        var handled = await handler.TryHandleAsync(
            httpContext,
            new InvalidOperationException("Sensitive SQL detail that must not leak"),
            CancellationToken.None);

        Assert.True(handled);
        Assert.NotNull(captured);
        Assert.Equal(StatusCodes.Status500InternalServerError, captured!.ProblemDetails.Status);
        Assert.DoesNotContain("Sensitive SQL", captured.ProblemDetails.Detail);
        Assert.Equal(ErrorCodes.InternalError, captured.ProblemDetails.Extensions["errorCode"]);
    }
}
