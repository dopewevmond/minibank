using System.Text.Json;
using Apache.NMS;
using Microsoft.Extensions.Options;
using MiniBank.Api.Messaging;
using Serilog.Context;

namespace MiniBank.Api.Consumers;

public sealed class NotificationConsumer : BackgroundService
{
    public const string SubscriptionName = "notification";

    private readonly INmsConnectionManager _connectionManager;
    private readonly ArtemisOptions _options;
    private readonly TopicSubscriptions _subscriptions;
    private readonly ILogger<NotificationConsumer> _logger;

    public NotificationConsumer(
        INmsConnectionManager connectionManager,
        IOptions<ArtemisOptions> options,
        TopicSubscriptions subscriptions,
        ILogger<NotificationConsumer> logger)
    {
        _connectionManager = connectionManager;
        _options = options.Value;
        _subscriptions = subscriptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("NotificationConsumer skipped because Artemis messaging is disabled");
            return;
        }

        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connection = await _connectionManager.GetStartedConnectionAsync(stoppingToken);
                using var session = connection.CreateSession(AcknowledgementMode.Transactional);
                var topic = session.GetTopic(_options.TransferEventsTopic);
                using var consumer = session.CreateDurableConsumer(topic, SubscriptionName, null, false);
                _subscriptions.MarkRegistered(SubscriptionName);

                _logger.LogInformation(
                    "NotificationConsumer subscribed durably as {Subscription} on topic {TopicName}",
                    SubscriptionName,
                    _options.TransferEventsTopic);

                var receiveTimeout = TimeSpan.FromMilliseconds(_options.ConsumerReceiveTimeoutMs);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var message = await Task.Run(() => consumer.Receive(receiveTimeout), stoppingToken);
                    if (message is null)
                    {
                        continue;
                    }

                    HandleMessage(session, message);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "NotificationConsumer loop encountered an error; reconnecting shortly");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void HandleMessage(Apache.NMS.ISession session, IMessage message)
    {
        if (message is not ITextMessage textMessage)
        {
            session.Commit();
            return;
        }

        var correlationId = textMessage.Properties.Contains(CorrelationIdContext.MessagePropertyName)
            ? textMessage.Properties.GetString(CorrelationIdContext.MessagePropertyName)
            : textMessage.NMSCorrelationID ?? Guid.NewGuid().ToString("D");

        var messageType = textMessage.Properties.Contains("MessageType")
            ? textMessage.Properties.GetString("MessageType")
            : textMessage.NMSType;

        using var correlationScope = LogContext.PushProperty(CorrelationIdContext.MessagePropertyName, correlationId);

        try
        {
            if (string.Equals(messageType, MessageTypes.TransferCompleted, StringComparison.Ordinal))
            {
                var evt = JsonSerializer.Deserialize<TransferCompletedMessage>(
                    textMessage.Text,
                    MessagingJsonOptions.Default);

                if (evt is not null)
                {
                    using var refScope = LogContext.PushProperty("TransferReference", evt.Reference);
                    _logger.LogInformation(
                        "Notification [SMS/Email]: {Currency} {Amount:F2} sent from {SourceMasked} to {TargetMasked} (Ref: {TransferReference})",
                        evt.Currency,
                        evt.Amount,
                        evt.SourceAccountMasked,
                        evt.TargetAccountMasked,
                        evt.Reference);
                }
            }
            else if (string.Equals(messageType, MessageTypes.TransferFailed, StringComparison.Ordinal))
            {
                var evt = JsonSerializer.Deserialize<TransferFailedMessage>(
                    textMessage.Text,
                    MessagingJsonOptions.Default);

                if (evt is not null)
                {
                    using var refScope = LogContext.PushProperty("TransferReference", evt.Reference);
                    _logger.LogInformation(
                        "Notification [SMS/Email]: Transfer {TransferReference} of {Currency} {Amount:F2} from {SourceMasked} to {TargetMasked} failed ({FailureCode})",
                        evt.Reference,
                        evt.Currency,
                        evt.Amount,
                        evt.SourceAccountMasked,
                        evt.TargetAccountMasked,
                        evt.FailureCode);
                }
            }
            else
            {
                _logger.LogWarning("NotificationConsumer ignored unknown message type {MessageType}", messageType);
            }

            session.Commit();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "NotificationConsumer failed to process event; rolling back session");
            session.Rollback();
        }
    }
}
