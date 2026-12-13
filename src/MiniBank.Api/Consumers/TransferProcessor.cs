using System.Text.Json;
using Apache.NMS;
using Microsoft.Extensions.Options;
using MiniBank.Api.Features.Transfers;
using MiniBank.Api.Messaging;
using Serilog.Context;

namespace MiniBank.Api.Consumers;

public sealed class TransferProcessor : BackgroundService
{
    private readonly INmsConnectionManager _connectionManager;
    private readonly IMessagePublisher _messagePublisher;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ArtemisOptions _options;
    private readonly ILogger<TransferProcessor> _logger;

    public TransferProcessor(
        INmsConnectionManager connectionManager,
        IMessagePublisher messagePublisher,
        IServiceScopeFactory scopeFactory,
        IOptions<ArtemisOptions> options,
        ILogger<TransferProcessor> logger)
    {
        _connectionManager = connectionManager;
        _messagePublisher = messagePublisher;
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("TransferProcessor skipped because Artemis messaging is disabled");
            return;
        }

        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connection = await _connectionManager.GetStartedConnectionAsync(stoppingToken);
                using var session = connection.CreateSession(AcknowledgementMode.Transactional);
                var queue = session.GetQueue(_options.TransferRequestedQueue);
                using var consumer = session.CreateConsumer(queue);

                _logger.LogInformation(
                    "TransferProcessor listening on queue {QueueName}",
                    _options.TransferRequestedQueue);

                var receiveTimeout = TimeSpan.FromMilliseconds(_options.ConsumerReceiveTimeoutMs);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var message = await Task.Run(() => consumer.Receive(receiveTimeout), stoppingToken);
                    if (message is null)
                    {
                        continue;
                    }

                    await HandleMessageAsync(session, message, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "TransferProcessor loop encountered an error; reconnecting shortly");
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

    private async Task HandleMessageAsync(
        Apache.NMS.ISession session,
        IMessage message,
        CancellationToken stoppingToken)
    {
        if (message is not ITextMessage textMessage)
        {
            _logger.LogWarning("Received non-text message on transfer queue; committing to discard");
            session.Commit();
            return;
        }

        var correlationId = textMessage.Properties.Contains(CorrelationIdContext.MessagePropertyName)
            ? textMessage.Properties.GetString(CorrelationIdContext.MessagePropertyName)
            : textMessage.NMSCorrelationID ?? Guid.NewGuid().ToString("D");

        using var correlationScope = LogContext.PushProperty(CorrelationIdContext.MessagePropertyName, correlationId);

        TransferRequestedMessage? payload;
        try
        {
            payload = JsonSerializer.Deserialize<TransferRequestedMessage>(
                textMessage.Text,
                MessagingJsonOptions.Default);
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to deserialize TransferRequestedMessage; rolling back for DLQ routing");
            session.Rollback();
            return;
        }

        if (payload is null)
        {
            _logger.LogWarning("Deserialized null TransferRequestedMessage; committing to discard");
            session.Commit();
            return;
        }

        using var referenceScope = LogContext.PushProperty("TransferReference", payload.Reference);

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var executionService = scope.ServiceProvider.GetRequiredService<ITransferExecutionService>();
            var outcome = await executionService.ProcessTransferAsync(payload.TransferId, stoppingToken);

            switch (outcome.Kind)
            {
                case TransferExecutionOutcomeKind.Completed when outcome.CompletedEvent is not null:
                    _messagePublisher.PublishTopicEvent(
                        session,
                        MessageTypes.TransferCompleted,
                        outcome.CompletedEvent,
                        correlationId);
                    break;

                case TransferExecutionOutcomeKind.Failed when outcome.FailedEvent is not null:
                    _messagePublisher.PublishTopicEvent(
                        session,
                        MessageTypes.TransferFailed,
                        outcome.FailedEvent,
                        correlationId);
                    break;

                case TransferExecutionOutcomeKind.AlreadyHandled:
                    break;
            }

            session.Commit();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(
                ex,
                "Technical failure while processing transfer {TransferReference}; rolling back session for redelivery",
                payload.Reference);
            session.Rollback();
        }
    }
}
