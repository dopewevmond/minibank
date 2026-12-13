using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniBank.Api.Messaging;

namespace MiniBank.Api.Features.Transfers;

[ApiController]
[Authorize]
[Route("api/v1/transfers")]
public sealed class TransfersController : ControllerBase
{
    private readonly ITransferService _transferService;

    public TransfersController(ITransferService transferService)
    {
        _transferService = transferService;
    }

    [HttpPost]
    [ProducesResponseType(typeof(CreateTransferResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<CreateTransferResponse>> RequestTransfer(
        [FromBody] CreateTransferRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var correlationId = CorrelationIdContext.GetOrCreate(HttpContext);
        var response = await _transferService.RequestTransferAsync(
            request,
            idempotencyKey,
            correlationId,
            cancellationToken);

        return AcceptedAtAction(
            nameof(GetByReference),
            new { reference = response.Reference },
            response);
    }

    [HttpGet("{reference}")]
    [ProducesResponseType(typeof(TransferStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TransferStatusResponse>> GetByReference(
        string reference,
        CancellationToken cancellationToken)
    {
        var response = await _transferService.GetByReferenceAsync(reference, cancellationToken);
        return Ok(response);
    }
}
