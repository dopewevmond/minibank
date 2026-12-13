using System.Text.Json;
using Apache.NMS;
using Microsoft.Extensions.Options;

namespace MiniBank.Api.Messaging;

public interface IMessagePublisher
{
    Task PublishTransferRequestedAsync(TransferRequestedMessage message, CancellationToken cancellationToken);

    void PublishTopicEvent(
        Apache.NMS.ISession transactedSession,
        string messageType,
        object payload,
        string correlationId);
}

public sealed class MessagePublisher : IMessagePublisher
{
    private readonly INmsConnectionManager _connectionManager;
    private readonly ArtemisOptions _options;
    private readonly ILogger<MessagePublisher> _logger;

    public MessagePublisher(
        INmsConnectionManager connectionManager,
        IOptions<ArtemisOptions> options,
        ILogger<MessagePublisher> logger)
    {
        _connectionManager = connectionManager;
        _options = options.Value;
        _logger = logger;
    }

    public async Task PublishTransferRequestedAsync(
        TransferRequestedMessage message,
        CancellationToken cancellationToken)
    {
        var connection = await _connectionManager.GetStartedConnectionAsync(cancellationToken);

        using var session = connection.CreateSession(AcknowledgementMode.Transactional);
        var queue = session.GetQueue(_options.TransferRequestedQueue);
        using var producer = session.CreateProducer(queue);
        producer.DeliveryMode = MsgDeliveryMode.Persistent;

        var json = JsonSerializer.Serialize(message, MessagingJsonOptions.Default);
        var textMessage = session.CreateTextMessage(json);
        textMessage.NMSType = MessageTypes.TransferRequested;
        textMessage.NMSCorrelationID = message.CorrelationId;
        textMessage.Properties["MessageType"] = MessageTypes.TransferRequested;
        textMessage.Properties[CorrelationIdContext.MessagePropertyName] = message.CorrelationId;

        producer.Send(textMessage);
        session.Commit();

        _logger.LogInformation(
            "Published {MessageType} for transfer {TransferReference} to queue {QueueName}",
            MessageTypes.TransferRequested,
            message.Reference,
            _options.TransferRequestedQueue);
    }

    public void PublishTopicEvent(
        Apache.NMS.ISession transactedSession,
        string messageType,
        object payload,
        string correlationId)
    {
        var topic = transactedSession.GetTopic(_options.TransferEventsTopic);
        using var producer = transactedSession.CreateProducer(topic);
        producer.DeliveryMode = MsgDeliveryMode.Persistent;

        var json = JsonSerializer.Serialize(payload, payload.GetType(), MessagingJsonOptions.Default);
        var textMessage = transactedSession.CreateTextMessage(json);
        textMessage.NMSType = messageType;
        textMessage.NMSCorrelationID = correlationId;
        textMessage.Properties["MessageType"] = messageType;
        textMessage.Properties[CorrelationIdContext.MessagePropertyName] = correlationId;

        producer.Send(textMessage);

        _logger.LogInformation(
            "Staged {MessageType} event on topic {TopicName} within transacted session",
            messageType,
            _options.TransferEventsTopic);
    }
}
