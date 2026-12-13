using MiniBank.Api.Features.Accounts;

namespace MiniBank.Api.Features.Transfers;

public enum TransferStatus
{
    PENDING,
    COMPLETED,
    FAILED
}

public enum TransferType
{
    TRANSFER,
    DEPOSIT,
    WITHDRAWAL
}

public sealed class Transfer
{
    public Guid Id { get; set; }

    public string Reference { get; set; } = string.Empty;

    public TransferType Type { get; set; } = TransferType.TRANSFER;

    public Guid? SourceAccountId { get; set; }

    public Account? SourceAccount { get; set; }

    public Guid? TargetAccountId { get; set; }

    public Account? TargetAccount { get; set; }

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public string? Narration { get; set; }

    public TransferStatus Status { get; set; } = TransferStatus.PENDING;

    public string? FailureCode { get; set; }

    public string? FailureReason { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }
}
