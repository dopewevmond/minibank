using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiniBank.Api.Messaging;

public static class MessageTypes
{
    public const string TransferRequested = "TransferRequested";
    public const string TransferCompleted = "TransferCompleted";
    public const string TransferFailed = "TransferFailed";
}

public static class MessagingJsonOptions
{
    public static readonly JsonSerializerOptions Default = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed record TransferRequestedMessage(
    Guid TransferId,
    string Reference,
    string CorrelationId);

public sealed record TransferCompletedMessage(
    Guid TransferId,
    string Reference,
    string SourceAccountMasked,
    string TargetAccountMasked,
    decimal Amount,
    string Currency,
    string CorrelationId,
    DateTimeOffset ProcessedAt);

public sealed record TransferFailedMessage(
    Guid TransferId,
    string Reference,
    string SourceAccountMasked,
    string TargetAccountMasked,
    decimal Amount,
    string Currency,
    string FailureCode,
    string FailureReason,
    string CorrelationId,
    DateTimeOffset ProcessedAt);
