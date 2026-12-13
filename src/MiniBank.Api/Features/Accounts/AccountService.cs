using System.Security.Cryptography;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using MiniBank.Api.Common;
using MiniBank.Api.Data;
using MiniBank.Api.Features.Transfers;
using MiniBank.Api.Messaging;
using MiniBank.Api.Security;

namespace MiniBank.Api.Features.Accounts;

public interface IAccountService
{
    Task<AccountResponse> OpenAccountAsync(OpenAccountRequest request, CancellationToken cancellationToken);

    Task<AccountResponse> GetByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken);

    Task<TransactionResponse> DepositAsync(
        string accountNumber,
        DepositRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken);

    Task<TransactionResponse> WithdrawAsync(
        string accountNumber,
        WithdrawalRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken);

    Task<PagedResponse<TransactionResponse>> GetTransactionsAsync(
        string accountNumber,
        int page,
        int size,
        CancellationToken cancellationToken);

    Task<AccountResponse> UpdateStatusAsync(
        string accountNumber,
        UpdateAccountStatusRequest request,
        CancellationToken cancellationToken);
}

public sealed class AccountService : IAccountService
{
    private readonly BankDbContext _dbContext;
    private readonly ICurrentUser _currentUser;
    private readonly IValidator<OpenAccountRequest> _openAccountValidator;
    private readonly IValidator<DepositRequest> _depositValidator;
    private readonly IValidator<WithdrawalRequest> _withdrawalValidator;
    private readonly IValidator<UpdateAccountStatusRequest> _statusValidator;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AccountService> _logger;

    public AccountService(
        BankDbContext dbContext,
        ICurrentUser currentUser,
        IValidator<OpenAccountRequest> openAccountValidator,
        IValidator<DepositRequest> depositValidator,
        IValidator<WithdrawalRequest> withdrawalValidator,
        IValidator<UpdateAccountStatusRequest> statusValidator,
        TimeProvider timeProvider,
        ILogger<AccountService> logger)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _openAccountValidator = openAccountValidator;
        _depositValidator = depositValidator;
        _withdrawalValidator = withdrawalValidator;
        _statusValidator = statusValidator;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<AccountResponse> OpenAccountAsync(OpenAccountRequest request, CancellationToken cancellationToken)
    {
        await _openAccountValidator.ValidateAndThrowAsync(request, cancellationToken);
        _currentUser.EnsureCanAccessCustomer(request.CustomerId);

        var customerExists = await _dbContext.Customers
            .AsNoTracking()
            .AnyAsync(c => c.Id == request.CustomerId, cancellationToken);

        if (!customerExists)
        {
            throw DomainException.NotFound($"Customer '{request.CustomerId}' was not found.");
        }

        var generatedAccountNumber = await GenerateUniqueAccountNumberAsync(cancellationToken);
        var now = _timeProvider.GetUtcNow();

        var account = new Account
        {
            Id = Guid.NewGuid(),
            AccountNumber = generatedAccountNumber,
            CustomerId = request.CustomerId,
            Currency = MoneyHelper.NormalizeCurrency(request.Currency),
            Balance = 0.00m,
            Status = AccountStatus.ACTIVE,
            Version = 1,
            CreatedAt = now
        };

        _dbContext.Accounts.Add(account);
        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Opened account {AccountId} ({MaskedAccount}) in {Currency} for customer {CustomerId}",
            account.Id,
            SensitiveDataMasker.MaskAccountNumber(account.AccountNumber),
            account.Currency,
            account.CustomerId);

        return MapAccount(account);
    }

    public async Task<AccountResponse> GetByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken)
    {
        var account = await _dbContext.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, cancellationToken);

        if (account is null)
        {
            throw DomainException.NotFound("Account was not found.");
        }

        _currentUser.EnsureCanAccessAccount(account);
        return MapAccount(account);
    }

    public async Task<TransactionResponse> DepositAsync(
        string accountNumber,
        DepositRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken)
    {
        await _depositValidator.ValidateAndThrowAsync(request, cancellationToken);

        var effectiveIdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? $"dep:{Guid.NewGuid():N}"
            : idempotencyKey.Trim();

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var existing = await _dbContext.Transfers
                .AsNoTracking()
                .Include(t => t.TargetAccount)
                .FirstOrDefaultAsync(t => t.IdempotencyKey == effectiveIdempotencyKey, cancellationToken);

            if (existing is not null)
            {
                if (existing.TargetAccount is not null)
                {
                    _currentUser.EnsureCanAccessAccount(existing.TargetAccount);
                }

                return MapTransaction(existing, null, existing.TargetAccount?.AccountNumber);
            }
        }

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var account = await _dbContext.Accounts
            .FromSqlInterpolated($"SELECT * FROM accounts WHERE account_number = {accountNumber} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            throw DomainException.NotFound("Account was not found.");
        }

        _currentUser.EnsureCanAccessAccount(account);

        if (account.Status != AccountStatus.ACTIVE)
        {
            throw DomainException.Unprocessable(
                ErrorCodes.AccountNotActive,
                $"Account cannot accept deposits while in {account.Status} status.");
        }

        var normalizedAmount = MoneyHelper.Normalize(request.Amount);
        var now = _timeProvider.GetUtcNow();

        account.Balance = MoneyHelper.Normalize(account.Balance + normalizedAmount);
        account.Version++;

        var depositRecord = new Transfer
        {
            Id = Guid.NewGuid(),
            Reference = ReferenceGenerator.Generate("DEP", now),
            Type = TransferType.DEPOSIT,
            SourceAccountId = null,
            TargetAccountId = account.Id,
            Amount = normalizedAmount,
            Currency = account.Currency,
            Narration = string.IsNullOrWhiteSpace(request.Narration) ? "Cash deposit" : request.Narration.Trim(),
            Status = TransferStatus.COMPLETED,
            IdempotencyKey = effectiveIdempotencyKey,
            CorrelationId = correlationId,
            CreatedAt = now,
            ProcessedAt = now
        };

        _dbContext.Transfers.Add(depositRecord);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Deposit {TransferReference} of {Amount} {Currency} credited to {MaskedAccount}",
            depositRecord.Reference,
            depositRecord.Amount,
            depositRecord.Currency,
            SensitiveDataMasker.MaskAccountNumber(account.AccountNumber));

        return MapTransaction(depositRecord, null, account.AccountNumber);
    }

    public async Task<TransactionResponse> WithdrawAsync(
        string accountNumber,
        WithdrawalRequest request,
        string? idempotencyKey,
        string correlationId,
        CancellationToken cancellationToken)
    {
        await _withdrawalValidator.ValidateAndThrowAsync(request, cancellationToken);

        var effectiveIdempotencyKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? $"wdr:{Guid.NewGuid():N}"
            : idempotencyKey.Trim();

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var existing = await _dbContext.Transfers
                .AsNoTracking()
                .Include(t => t.SourceAccount)
                .FirstOrDefaultAsync(t => t.IdempotencyKey == effectiveIdempotencyKey, cancellationToken);

            if (existing is not null)
            {
                if (existing.SourceAccount is not null)
                {
                    _currentUser.EnsureCanAccessAccount(existing.SourceAccount);
                }

                return MapTransaction(existing, existing.SourceAccount?.AccountNumber, null);
            }
        }

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);

        var account = await _dbContext.Accounts
            .FromSqlInterpolated($"SELECT * FROM accounts WHERE account_number = {accountNumber} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
        {
            throw DomainException.NotFound("Account was not found.");
        }

        _currentUser.EnsureCanAccessAccount(account);

        if (account.Status != AccountStatus.ACTIVE)
        {
            throw DomainException.Unprocessable(
                ErrorCodes.AccountNotActive,
                $"Account cannot process withdrawals while in {account.Status} status.");
        }

        var normalizedAmount = MoneyHelper.Normalize(request.Amount);

        if (account.Balance < normalizedAmount)
        {
            throw DomainException.Unprocessable(
                ErrorCodes.InsufficientFunds,
                "Insufficient funds for withdrawal.");
        }

        var now = _timeProvider.GetUtcNow();
        var startOfDayUtc = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);

        var todaysOutgoing = await _dbContext.Transfers
            .AsNoTracking()
            .Where(t => t.SourceAccountId == account.Id
                && t.Status == TransferStatus.COMPLETED
                && t.ProcessedAt >= startOfDayUtc)
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0.00m;

        if (todaysOutgoing + normalizedAmount > MoneyHelper.DailyOutgoingLimit)
        {
            throw DomainException.Unprocessable(
                ErrorCodes.DailyLimitExceeded,
                $"Withdrawal exceeds the daily outgoing limit of {MoneyHelper.DailyOutgoingLimit:F2}.");
        }

        account.Balance = MoneyHelper.Normalize(account.Balance - normalizedAmount);
        account.Version++;

        var withdrawalRecord = new Transfer
        {
            Id = Guid.NewGuid(),
            Reference = ReferenceGenerator.Generate("WDR", now),
            Type = TransferType.WITHDRAWAL,
            SourceAccountId = account.Id,
            TargetAccountId = null,
            Amount = normalizedAmount,
            Currency = account.Currency,
            Narration = string.IsNullOrWhiteSpace(request.Narration) ? "Cash withdrawal" : request.Narration.Trim(),
            Status = TransferStatus.COMPLETED,
            IdempotencyKey = effectiveIdempotencyKey,
            CorrelationId = correlationId,
            CreatedAt = now,
            ProcessedAt = now
        };

        _dbContext.Transfers.Add(withdrawalRecord);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        _logger.LogInformation(
            "Withdrawal {TransferReference} of {Amount} {Currency} debited from {MaskedAccount}",
            withdrawalRecord.Reference,
            withdrawalRecord.Amount,
            withdrawalRecord.Currency,
            SensitiveDataMasker.MaskAccountNumber(account.AccountNumber));

        return MapTransaction(withdrawalRecord, account.AccountNumber, null);
    }

    public async Task<PagedResponse<TransactionResponse>> GetTransactionsAsync(
        string accountNumber,
        int page,
        int size,
        CancellationToken cancellationToken)
    {
        if (page < 0)
        {
            throw DomainException.BadRequest(ErrorCodes.ValidationError, "Page must be 0 or greater.");
        }

        if (size is < 1 or > 100)
        {
            throw DomainException.BadRequest(ErrorCodes.ValidationError, "Size must be between 1 and 100.");
        }

        var account = await _dbContext.Accounts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, cancellationToken);

        if (account is null)
        {
            throw DomainException.NotFound("Account was not found.");
        }

        _currentUser.EnsureCanAccessAccount(account);

        var query = _dbContext.Transfers
            .AsNoTracking()
            .Where(t => t.SourceAccountId == account.Id || t.TargetAccountId == account.Id);

        var totalElements = await query.LongCountAsync(cancellationToken);
        var totalPages = totalElements == 0 ? 0 : (int)Math.Ceiling(totalElements / (double)size);

        var items = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Skip(page * size)
            .Take(size)
            .Select(t => new TransactionResponse(
                t.Id,
                t.Reference,
                t.Type,
                t.SourceAccount != null ? t.SourceAccount.AccountNumber : null,
                t.TargetAccount != null ? t.TargetAccount.AccountNumber : null,
                t.Amount,
                t.Currency,
                t.Narration,
                t.Status,
                t.FailureCode,
                t.FailureReason,
                t.CreatedAt,
                t.ProcessedAt))
            .ToListAsync(cancellationToken);

        return new PagedResponse<TransactionResponse>(items, page, size, totalElements, totalPages);
    }

    public async Task<AccountResponse> UpdateStatusAsync(
        string accountNumber,
        UpdateAccountStatusRequest request,
        CancellationToken cancellationToken)
    {
        await _statusValidator.ValidateAndThrowAsync(request, cancellationToken);

        var account = await _dbContext.Accounts
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, cancellationToken);

        if (account is null)
        {
            throw DomainException.NotFound("Account was not found.");
        }

        if (account.Status == AccountStatus.CLOSED && request.Status != AccountStatus.CLOSED)
        {
            throw DomainException.Unprocessable(
                ErrorCodes.InvalidStatusTransition,
                "A CLOSED account cannot be reopened.");
        }

        var previousStatus = account.Status;
        account.Status = request.Status;
        account.Version++;

        await _dbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Updated account {AccountId} ({MaskedAccount}) status from {PreviousStatus} to {NewStatus}",
            account.Id,
            SensitiveDataMasker.MaskAccountNumber(account.AccountNumber),
            previousStatus,
            account.Status);

        return MapAccount(account);
    }

    private async Task<string> GenerateUniqueAccountNumberAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var suffix = RandomNumberGenerator.GetInt32(0, 100_000_000);
            var candidate = $"10{suffix:D8}";
            var exists = await _dbContext.Accounts
                .AsNoTracking()
                .AnyAsync(a => a.AccountNumber == candidate, cancellationToken);

            if (!exists)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Failed to generate a unique 10-digit account number.");
    }

    private static AccountResponse MapAccount(Account account) =>
        new(
            account.Id,
            account.AccountNumber,
            account.CustomerId,
            account.Currency,
            account.Balance,
            account.Status,
            account.CreatedAt);

    private static TransactionResponse MapTransaction(
        Transfer transfer,
        string? sourceAccount,
        string? targetAccount) =>
        new(
            transfer.Id,
            transfer.Reference,
            transfer.Type,
            sourceAccount,
            targetAccount,
            transfer.Amount,
            transfer.Currency,
            transfer.Narration,
            transfer.Status,
            transfer.FailureCode,
            transfer.FailureReason,
            transfer.CreatedAt,
            transfer.ProcessedAt);
}
