namespace MiniBank.Api.Common;

public static class ErrorCodes
{
    public const string InvalidAmount = "INVALID_AMOUNT";
    public const string AccountNotActive = "ACCOUNT_NOT_ACTIVE";
    public const string SameAccount = "SAME_ACCOUNT";
    public const string CurrencyMismatch = "CURRENCY_MISMATCH";
    public const string InsufficientFunds = "INSUFFICIENT_FUNDS";
    public const string DailyLimitExceeded = "DAILY_LIMIT_EXCEEDED";
    public const string NotFound = "NOT_FOUND";
    public const string DuplicateEmail = "DUPLICATE_EMAIL";
    public const string Forbidden = "FORBIDDEN";
    public const string ValidationError = "VALIDATION_ERROR";
    public const string ConcurrencyConflict = "CONCURRENCY_CONFLICT";
    public const string InvalidCredentials = "INVALID_CREDENTIALS";
    public const string MissingIdempotencyKey = "MISSING_IDEMPOTENCY_KEY";
    public const string InvalidStatusTransition = "INVALID_STATUS_TRANSITION";
    public const string InternalError = "INTERNAL_ERROR";
}
