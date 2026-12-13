using FluentValidation;
using MiniBank.Api.Common;
using MiniBank.Api.Features.Transfers;

namespace MiniBank.Api.Features.Accounts;

public sealed record OpenAccountRequest(
    Guid CustomerId,
    string Currency);

public sealed record DepositRequest(
    decimal Amount,
    string? Narration);

public sealed record WithdrawalRequest(
    decimal Amount,
    string? Narration);

public sealed record UpdateAccountStatusRequest(
    AccountStatus Status);

public sealed record AccountResponse(
    Guid Id,
    string AccountNumber,
    Guid CustomerId,
    string Currency,
    decimal Balance,
    AccountStatus Status,
    DateTimeOffset CreatedAt);

public sealed record TransactionResponse(
    Guid Id,
    string Reference,
    TransferType Type,
    string? SourceAccount,
    string? TargetAccount,
    decimal Amount,
    string Currency,
    string? Narration,
    TransferStatus Status,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ProcessedAt);

public sealed class OpenAccountRequestValidator : AbstractValidator<OpenAccountRequest>
{
    public OpenAccountRequestValidator()
    {
        RuleFor(x => x.CustomerId)
            .NotEmpty();

        RuleFor(x => x.Currency)
            .NotEmpty()
            .Must(MoneyHelper.IsSupportedCurrency)
            .WithMessage("Currency must be a supported 3-letter ISO currency code (GHS, NGN, XOF, USD, EUR, GBP).");
    }
}

public sealed class DepositRequestValidator : AbstractValidator<DepositRequest>
{
    public DepositRequestValidator()
    {
        RuleFor(x => x.Amount)
            .Must(MoneyHelper.IsValidPositiveAmount)
            .WithErrorCode(ErrorCodes.InvalidAmount)
            .WithMessage("Amount must be greater than 0 with at most 2 decimal places.");

        RuleFor(x => x.Narration)
            .MaximumLength(250);
    }
}

public sealed class WithdrawalRequestValidator : AbstractValidator<WithdrawalRequest>
{
    public WithdrawalRequestValidator()
    {
        RuleFor(x => x.Amount)
            .Must(MoneyHelper.IsValidPositiveAmount)
            .WithErrorCode(ErrorCodes.InvalidAmount)
            .WithMessage("Amount must be greater than 0 with at most 2 decimal places.");

        RuleFor(x => x.Narration)
            .MaximumLength(250);
    }
}

public sealed class UpdateAccountStatusRequestValidator : AbstractValidator<UpdateAccountStatusRequest>
{
    public UpdateAccountStatusRequestValidator()
    {
        RuleFor(x => x.Status)
            .IsInEnum();
    }
}
