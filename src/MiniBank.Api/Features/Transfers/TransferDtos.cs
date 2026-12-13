using FluentValidation;
using MiniBank.Api.Common;

namespace MiniBank.Api.Features.Transfers;

public sealed record CreateTransferRequest(
    string SourceAccount,
    string TargetAccount,
    decimal Amount,
    string Currency,
    string? Narration);

public sealed record CreateTransferResponse(
    string Reference,
    TransferStatus Status);

public sealed record TransferStatusResponse(
    Guid Id,
    string Reference,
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

public sealed class CreateTransferRequestValidator : AbstractValidator<CreateTransferRequest>
{
    public CreateTransferRequestValidator()
    {
        RuleFor(x => x.SourceAccount)
            .NotEmpty()
            .Matches(@"^\d{10}$")
            .WithMessage("SourceAccount must be a 10-digit account number.");

        RuleFor(x => x.TargetAccount)
            .NotEmpty()
            .Matches(@"^\d{10}$")
            .WithMessage("TargetAccount must be a 10-digit account number.");

        RuleFor(x => x.Amount)
            .Must(MoneyHelper.IsValidPositiveAmount)
            .WithErrorCode(ErrorCodes.InvalidAmount)
            .WithMessage("Amount must be greater than 0 with at most 2 decimal places.");

        RuleFor(x => x.Currency)
            .NotEmpty()
            .Must(MoneyHelper.IsSupportedCurrency)
            .WithMessage("Currency must be a supported 3-letter ISO currency code (GHS, NGN, XOF, USD, EUR, GBP).");

        RuleFor(x => x.Narration)
            .MaximumLength(250);
    }
}
