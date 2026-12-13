using MiniBank.Api.Common;
using MiniBank.Api.Features.Accounts;

namespace MiniBank.Api.Features.Transfers;

public sealed record TransferRuleEvaluation(
    bool IsValid,
    string? ErrorCode = null,
    string? FailureReason = null)
{
    public static TransferRuleEvaluation Valid() => new(true);

    public static TransferRuleEvaluation Invalid(string errorCode, string reason) =>
        new(false, errorCode, reason);
}

public static class TransferRuleValidator
{
    public static TransferRuleEvaluation Evaluate(
        Account sourceAccount,
        Account targetAccount,
        decimal amount,
        string currency,
        decimal todaysCompletedOutgoing)
    {
        if (!MoneyHelper.IsValidPositiveAmount(amount))
        {
            return TransferRuleEvaluation.Invalid(
                ErrorCodes.InvalidAmount,
                "Transfer amount must be greater than 0 with at most 2 decimal places.");
        }

        if (sourceAccount.Id == targetAccount.Id ||
            string.Equals(sourceAccount.AccountNumber, targetAccount.AccountNumber, StringComparison.Ordinal))
        {
            return TransferRuleEvaluation.Invalid(
                ErrorCodes.SameAccount,
                "Source and target accounts must be different.");
        }

        if (sourceAccount.Status != AccountStatus.ACTIVE || targetAccount.Status != AccountStatus.ACTIVE)
        {
            return TransferRuleEvaluation.Invalid(
                ErrorCodes.AccountNotActive,
                "Both source and target accounts must be ACTIVE.");
        }

        var normalizedCurrency = MoneyHelper.NormalizeCurrency(currency);
        if (!string.Equals(sourceAccount.Currency, targetAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(sourceAccount.Currency, normalizedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return TransferRuleEvaluation.Invalid(
                ErrorCodes.CurrencyMismatch,
                "Source account, target account, and transfer currency must match.");
        }

        var normalizedAmount = MoneyHelper.Normalize(amount);
        if (sourceAccount.Balance - normalizedAmount < 0m)
        {
            return TransferRuleEvaluation.Invalid(
                ErrorCodes.InsufficientFunds,
                "Insufficient funds in source account.");
        }

        if (todaysCompletedOutgoing + normalizedAmount > MoneyHelper.DailyOutgoingLimit)
        {
            return TransferRuleEvaluation.Invalid(
                ErrorCodes.DailyLimitExceeded,
                $"Transfer exceeds the daily outgoing limit of {MoneyHelper.DailyOutgoingLimit:F2}.");
        }

        return TransferRuleEvaluation.Valid();
    }
}
