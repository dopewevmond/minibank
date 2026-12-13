namespace MiniBank.Api.Messaging;

public sealed class ArtemisOptions
{
    public const string SectionName = "Artemis";

    public bool Enabled { get; set; } = true;

    public string BrokerUri { get; set; } = "amqp://localhost:5672";

    public string Username { get; set; } = "artemis";

    public string Password { get; set; } = string.Empty;

    public string ClientId { get; set; } = "minibank-api";

    public string TransferRequestedQueue { get; set; } = "bank.transfers.requested";

    public string TransferEventsTopic { get; set; } = "bank.transfers.events";

    public string DeadLetterQueue { get; set; } = "DLQ";

    public int ConsumerReceiveTimeoutMs { get; set; } = 1000;
}
