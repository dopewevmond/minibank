using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MiniBank.Api.Common;
using MiniBank.Api.Messaging;
using MiniBank.Api.Security;

namespace MiniBank.Api.Features.Accounts;

[ApiController]
[Authorize]
[Route("api/v1/accounts")]
public sealed class AccountsController : ControllerBase
{
    private readonly IAccountService _accountService;

    public AccountsController(IAccountService accountService)
    {
        _accountService = accountService;
    }

    [HttpPost]
    [ProducesResponseType(typeof(AccountResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountResponse>> OpenAccount(
        [FromBody] OpenAccountRequest request,
        CancellationToken cancellationToken)
    {
        var account = await _accountService.OpenAccountAsync(request, cancellationToken);
        return CreatedAtAction(
            nameof(GetByAccountNumber),
            new { accountNumber = account.AccountNumber },
            account);
    }

    [HttpGet("{accountNumber}")]
    [ProducesResponseType(typeof(AccountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AccountResponse>> GetByAccountNumber(
        string accountNumber,
        CancellationToken cancellationToken)
    {
        var account = await _accountService.GetByAccountNumberAsync(accountNumber, cancellationToken);
        return Ok(account);
    }

    [HttpPost("{accountNumber}/deposits")]
    [ProducesResponseType(typeof(TransactionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TransactionResponse>> Deposit(
        string accountNumber,
        [FromBody] DepositRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var correlationId = CorrelationIdContext.GetOrCreate(HttpContext);
        var transaction = await _accountService.DepositAsync(
            accountNumber,
            request,
            idempotencyKey,
            correlationId,
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, transaction);
    }

    [HttpPost("{accountNumber}/withdrawals")]
    [ProducesResponseType(typeof(TransactionResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<TransactionResponse>> Withdraw(
        string accountNumber,
        [FromBody] WithdrawalRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var correlationId = CorrelationIdContext.GetOrCreate(HttpContext);
        var transaction = await _accountService.WithdrawAsync(
            accountNumber,
            request,
            idempotencyKey,
            correlationId,
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, transaction);
    }

    [HttpGet("{accountNumber}/transactions")]
    [ProducesResponseType(typeof(PagedResponse<TransactionResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<PagedResponse<TransactionResponse>>> GetTransactions(
        string accountNumber,
        [FromQuery] int page = 0,
        [FromQuery] int size = 20,
        CancellationToken cancellationToken = default)
    {
        var transactions = await _accountService.GetTransactionsAsync(accountNumber, page, size, cancellationToken);
        return Ok(transactions);
    }

    [HttpPatch("{accountNumber}/status")]
    [Authorize(Policy = Policies.AdminOnly)]
    [ProducesResponseType(typeof(AccountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<AccountResponse>> UpdateStatus(
        string accountNumber,
        [FromBody] UpdateAccountStatusRequest request,
        CancellationToken cancellationToken)
    {
        var account = await _accountService.UpdateStatusAsync(accountNumber, request, cancellationToken);
        return Ok(account);
    }
}
