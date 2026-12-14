using System.Diagnostics;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using MiniBank.Api.Common;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Accounts;
using MiniBank.Api.Messaging;
using MiniBank.Api.Observability;
using MiniBank.Api.Security;
using Npgsql;

namespace MiniBank.Api.Features.Transfers;

public enum TransferExecutionOutcomeKind
{
    AlreadyHandled,
    Completed,
    Failed
}

public sealed record TransferExecutionOutcome(
    TransferExecutionOutcomeKind Kind,
    TransferCompletedMessage? CompletedEvent = null,
    TransferFailedMessage? FailedEvent = null)
{
    public static TransferExecutionOutcome AlreadyHandled() =>
        new(TransferExecutionOutcomeKind.AlreadyHandled);

    public static TransferExecutionOutcome Completed(TransferCompletedMessage evt) =>
        new(TransferExecutionOutcomeKind.Completed, CompletedEvent: evt);

    public static TransferExecutionOutcome Failed(TransferFailedMessage evt) =>
        new(TransferExecutionOutcomeKind.Failed, FailedEvent: evt);
}

public interface ITransferService
{
    Task<CreateTransferResponse> RequestTransferAsync(
        CreateTransferRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken);

    Task<TransferStatusResponse> GetByReferenceAsync(string reference, CancellationToken cancellationToken);
}

public interface ITransferExecutionService
{
    Task<TransferExecutionOutcome> ProcessTransferAsync(Guid transferId, CancellationToken cancellationToken);
}

public sealed class TransferService : ITransferService, ITransferExecutionService
{
    private readonly BankDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IValidator<CreateTransferRequest> _validator;
    private readonly IMessagePublisher _messagePublisher;
    private readonly MiniBankMetrics _metrics;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TransferService> _logger;

    public TransferService(
        BankDbContext dbContext,
        ICurrentUser currentUser,
        IValidator<CreateTransferRequest> validator,
        IMessagePublisher messagePublisher,
        MiniBankMetrics metrics,
        TimeProvider timeProvider,
        ILogger<TransferService> logger)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _validator = validator;
        _messagePublisher = messagePublisher;
        _metrics = metrics;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<CreateTransferResponse> RequestTransferAsync(
        CreateTransferRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            throw DomainException.BadRequest(
                ErrorCodes.MissingIdempotencyKey,
                "The Idempotency-Key header is required for transfer requests.");
        }

        var trimmedKey = idempotencyKey.Trim();
        if (trimmedKey.Length > 128)
        {
            throw DomainException.BadRequest(
                ErrorCodes.ValidationError,
                "Idempotency-Key must not exceed 128 characters.");
        }

        await _validator.ValidateAndThrowAsync(request, cancellationToken);

        var existingTransfer = await _dbContext.Transfers
            .AsNoTracking()
            .Include(t => t.SourceAccount)
            .FirstOrDefaultAsync(t => t.IdempotencyKey == trimmedKey, cancellationToken);

        if (existingTransfer is not null)
        {
            if (existingTransfer.SourceAccount is not null)
            {
                _currentUser.EnsureCanAccessAccount(existingTransfer.SourceAccount);
            }

            _logger.LogInformation(
                "Idempotent transfer request matched existing transfer {TransferReference} with status {Status}",
                existingTransfer.Reference,
                existingTransfer.Status);

            return new CreateTransferResponse(existingTransfer.Reference, existingTransfer.Status);
        }

        if (string.Equals(request.SourceAccount, request.TargetAccount, StringComparison.Ordinal))
        {
            throw DomainException.Unprocessable(
                ErrorCodes.SameAccount,
                "Source and target accounts must be different.");
        }

        var accounts = await _dbContext.Accounts
            .AsNoTracking()
            .Where(a => a.AccountNumber == request.SourceAccount || a.AccountNumber == request.TargetAccount)
            .ToListAsync(cancellationToken);

        var sourceAccount = accounts.FirstOrDefault(a => a.AccountNumber == request.SourceAccount)
            ?? throw DomainException.NotFound("Source account was not found.");

        var targetAccount = accounts.FirstOrDefault(a => a.AccountNumber == request.TargetAccount)
            ?? throw DomainException.NotFound("Target account was not found.");

        _currentUser.EnsureCanAccessAccount(sourceAccount);

        if (sourceAccount.Status != AccountStatus.ACTIVE || targetAccount.Status != AccountStatus.ACTIVE)
        {
            throw DomainException.Unprocessable(
                ErrorCodes.AccountNotActive,
                "Both source and target accounts must be ACTIVE.");
        }

        var normalizedCurrency = MoneyHelper.NormalizeCurrency(request.Currency);
        if (!string.Equals(sourceAccount.Currency, targetAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(sourceAccount.Currency, normalizedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw DomainException.Unprocessable(
                ErrorCodes.CurrencyMismatch,
                "Source account, target account, and transfer currency must match.");
        }

        var now = _timeProvider.GetUtcNow();
        var transfer = new Transfer
        {
            Id = Guid.NewGuid(),
            Reference = ReferenceGenerator.Generate("TRF", now),
            Type = TransferType.TRANSFER,
            SourceAccountId = sourceAccount.Id,
            TargetAccountId = targetAccount.Id,
            Amount = MoneyHelper.Normalize(request.Amount),
            Currency = normalizedCurrency,
            Narration = string.IsNullOrWhiteSpace(request.Narration) ? null : request.Narration.Trim(),
            Status = TransferStatus.PENDING,
            IdempotencyKey = trimmedKey,
            CorrelationId = correlationId,
            CreatedAt = now
        };

        try
        {
            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            _dbContext.Transfers.Add(transfer);
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            var raced = await _dbContext.Transfers
                .AsNoTracking()
                .Include(t => t.SourceAccount)
                .FirstOrDefaultAsync(t => t.IdempotencyKey == trimmedKey, cancellationToken);

            if (raced is not null)
            {
                if (raced.SourceAccount is not null)
                {
                    _currentUser.EnsureCanAccessAccount(raced.SourceAccount);
                }

                return new CreateTransferResponse(raced.Reference, raced.Status);
            }

            throw;
        }

        // Publish ONLY after SaveChangesAsync and transaction commit succeed
        await _messagePublisher.PublishTransferRequestedAsync(
            new TransferRequestedMessage(transfer.Id, transfer.Reference, correlationId),
            cancellationToken);

        _logger.LogInformation(
            "Queued transfer {TransferReference} of {Amount} {Currency} from {SourceMasked} to {TargetMasked}",
            transfer.Reference,
            transfer.Amount,
            transfer.Currency,
            SensitiveDataMasker.MaskAccountNumber(sourceAccount.AccountNumber),
            SensitiveDataMasker.MaskAccountNumber(targetAccount.AccountNumber));

        return new CreateTransferResponse(transfer.Reference, transfer.Status);
    }

    public async Task<TransferStatusResponse> GetByReferenceAsync(string reference, CancellationToken cancellationToken)
    {
        var transfer = await _dbContext.Transfers
            .AsNoTracking()
            .Include(t => t.SourceAccount)
            .Include(t => t.TargetAccount)
            .FirstOrDefaultAsync(t => t.Reference == reference, cancellationToken);

        if (transfer is null)
        {
            throw DomainException.NotFound($"Transfer '{reference}' was not found.");
        }

        if (!_currentUser.IsAdmin)
        {
            var ownsSource = transfer.SourceAccount is not null && _currentUser.CustomerId == transfer.SourceAccount.CustomerId;
            var ownsTarget = transfer.TargetAccount is not null && _currentUser.CustomerId == transfer.TargetAccount.CustomerId;
            if (!ownsSource && !ownsTarget)
            {
                throw DomainException.Forbidden("You do not have permission to view this transfer.");
            }
        }

        return new TransferStatusResponse(
            transfer.Id,
            transfer.Reference,
            transfer.SourceAccount?.AccountNumber,
            transfer.TargetAccount?.AccountNumber,
            transfer.Amount,
            transfer.Currency,
            transfer.Narration,
            transfer.Status,
            transfer.FailureCode,
            transfer.FailureReason,
            transfer.CreatedAt,
            transfer.ProcessedAt);
    }

    public async Task<TransferExecutionOutcome> ProcessTransferAsync(
        Guid transferId,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var transfer = await _dbContext.Transfers
            .FromSqlInterpolated($"SELECT * FROM transfers WHERE id = {transferId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (transfer is null)
        {
            _logger.LogWarning("Transfer {TransferId} not found during processing; skipping", transferId);
            await transaction.CommitAsync(cancellationToken);
            return TransferExecutionOutcome.AlreadyHandled();
        }

        if (transfer.Status != TransferStatus.PENDING)
        {
            _logger.LogInformation(
                "Transfer {TransferReference} is already in terminal status {Status}; skipping duplicate delivery",
                transfer.Reference,
                transfer.Status);
            await transaction.CommitAsync(cancellationToken);
            return TransferExecutionOutcome.AlreadyHandled();
        }

        if (!transfer.SourceAccountId.HasValue || !transfer.TargetAccountId.HasValue)
        {
            transfer.Status = TransferStatus.FAILED;
            transfer.FailureCode = ErrorCodes.ValidationError;
            transfer.FailureReason = "Transfer is missing source or target account.";
            transfer.ProcessedAt = _timeProvider.GetUtcNow();
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            _metrics.RecordTransferFailed(transfer.Currency, transfer.FailureCode, stopwatch.Elapsed.TotalMilliseconds);
            return TransferExecutionOutcome.Failed(new TransferFailedMessage(
                transfer.Id,
                transfer.Reference,
                "******",
                "******",
                transfer.Amount,
                transfer.Currency,
                transfer.FailureCode,
                transfer.FailureReason,
                transfer.CorrelationId,
                transfer.ProcessedAt.Value));
        }

        var sourceId = transfer.SourceAccountId.Value;
        var targetId = transfer.TargetAccountId.Value;

        // Lock both accounts in deterministic ascending UUID string order to prevent deadlocks between processors.
        // FOR NO KEY UPDATE (not FOR UPDATE): we only change balances, and it doesn't conflict with the
        // FOR KEY SHARE locks Postgres takes for foreign-key checks when new transfers are inserted
        // concurrently. FOR UPDATE does, and deadlocked against those inserts (40P01 -> HTTP 500).
        var (firstId, secondId) = string.CompareOrdinal(sourceId.ToString("D"), targetId.ToString("D")) <= 0
            ? (sourceId, targetId)
            : (targetId, sourceId);

        var firstAccount = await _dbContext.Accounts
            .FromSqlInterpolated($"SELECT * FROM accounts WHERE id = {firstId} FOR NO KEY UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        Account? secondAccount = firstId == secondId
            ? firstAccount
            : await _dbContext.Accounts
                .FromSqlInterpolated($"SELECT * FROM accounts WHERE id = {secondId} FOR NO KEY UPDATE")
                .SingleOrDefaultAsync(cancellationToken);

        var sourceAccount = firstId == sourceId ? firstAccount : secondAccount;
        var targetAccount = firstId == targetId ? firstAccount : secondAccount;

        var now = _timeProvider.GetUtcNow();

        if (sourceAccount is null || targetAccount is null)
        {
            transfer.Status = TransferStatus.FAILED;
            transfer.FailureCode = ErrorCodes.NotFound;
            transfer.FailureReason = "Source or target account no longer exists.";
            transfer.ProcessedAt = now;
            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            _metrics.RecordTransferFailed(transfer.Currency, transfer.FailureCode, stopwatch.Elapsed.TotalMilliseconds);
            return TransferExecutionOutcome.Failed(new TransferFailedMessage(
                transfer.Id,
                transfer.Reference,
                SensitiveDataMasker.MaskAccountNumber(sourceAccount?.AccountNumber),
                SensitiveDataMasker.MaskAccountNumber(targetAccount?.AccountNumber),
                transfer.Amount,
                transfer.Currency,
                transfer.FailureCode,
                transfer.FailureReason,
                transfer.CorrelationId,
                now));
        }

        var startOfDayUtc = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var todaysCompletedOutgoing = await _dbContext.Transfers
            .AsNoTracking()
            .Where(t => t.SourceAccountId == sourceAccount.Id
                && t.Status == TransferStatus.COMPLETED
                && t.ProcessedAt >= startOfDayUtc)
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0.00m;

        var evaluation = TransferRuleValidator.Evaluate(
            sourceAccount,
            targetAccount,
            transfer.Amount,
            transfer.Currency,
            todaysCompletedOutgoing);

        var sourceMasked = SensitiveDataMasker.MaskAccountNumber(sourceAccount.AccountNumber);
        var targetMasked = SensitiveDataMasker.MaskAccountNumber(targetAccount.AccountNumber);

        if (!evaluation.IsValid)
        {
            transfer.Status = TransferStatus.FAILED;
            transfer.FailureCode = evaluation.ErrorCode;
            transfer.FailureReason = evaluation.FailureReason;
            transfer.ProcessedAt = now;

            await _dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            _metrics.RecordTransferFailed(
                transfer.Currency,
                evaluation.ErrorCode ?? ErrorCodes.ValidationError,
                stopwatch.Elapsed.TotalMilliseconds);

            _logger.LogWarning(
                "Transfer {TransferReference} failed business rule {ErrorCode}: {SourceMasked} -> {TargetMasked} ({Amount} {Currency})",
                transfer.Reference,
                evaluation.ErrorCode,
                sourceMasked,
                targetMasked,
                transfer.Amount,
                transfer.Currency);

            return TransferExecutionOutcome.Failed(new TransferFailedMessage(
                transfer.Id,
                transfer.Reference,
                sourceMasked,
                targetMasked,
                transfer.Amount,
                transfer.Currency,
                evaluation.ErrorCode ?? ErrorCodes.ValidationError,
                evaluation.FailureReason ?? "Transfer failed validation.",
                transfer.CorrelationId,
                now));
        }

        sourceAccount.Balance = MoneyHelper.Normalize(sourceAccount.Balance - transfer.Amount);
        sourceAccount.Version++;

        targetAccount.Balance = MoneyHelper.Normalize(targetAccount.Balance + transfer.Amount);
        targetAccount.Version++;

        transfer.Status = TransferStatus.COMPLETED;
        transfer.ProcessedAt = now;

        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _metrics.RecordTransferCompleted(transfer.Currency, stopwatch.Elapsed.TotalMilliseconds);

        _logger.LogInformation(
            "Transfer {TransferReference} completed: {Amount} {Currency} moved from {SourceMasked} to {TargetMasked}",
            transfer.Reference,
            transfer.Amount,
            transfer.Currency,
            sourceMasked,
            targetMasked);

        return TransferExecutionOutcome.Completed(new TransferCompletedMessage(
            transfer.Id,
            transfer.Reference,
            sourceMasked,
            targetMasked,
            transfer.Amount,
            transfer.Currency,
            transfer.CorrelationId,
            now));
    }
}
