namespace MiniBank.Api.Data;

public sealed class AuditEvent
{
    public Guid Id { get; set; }

    public string EventType { get; set; } = string.Empty;

    public Guid EntityId { get; set; }

    public string Payload { get; set; } = "{}";

    public string CorrelationId { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
