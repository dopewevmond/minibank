using System.Text.Json;
using Apache.NMS;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MiniBank.Api.Data;
using MiniBank.Api.Messaging;
using Serilog.Context;

namespace MiniBank.Api.Consumers;

public sealed class AuditConsumer : BackgroundService
{
    public const string SubscriptionName = "audit";

    private readonly INmsConnectionManager _connectionManager;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ArtemisOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly TopicSubscriptions _subscriptions;
    private readonly ILogger<AuditConsumer> _logger;

    public AuditConsumer(
        INmsConnectionManager connectionManager,
        IServiceScopeFactory scopeFactory,
        IOptions<ArtemisOptions> options,
        TimeProvider timeProvider,
        TopicSubscriptions subscriptions,
        ILogger<AuditConsumer> logger)
    {
        _connectionManager = connectionManager;
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _timeProvider = timeProvider;
        _subscriptions = subscriptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("AuditConsumer skipped because Artemis messaging is disabled");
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
                    "AuditConsumer subscribed durably as {Subscription} on topic {TopicName}",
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

                    await HandleMessageAsync(session, message, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AuditConsumer loop encountered an error; reconnecting shortly");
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
            session.Commit();
            return;
        }

        var correlationId = textMessage.Properties.Contains(CorrelationIdContext.MessagePropertyName)
            ? textMessage.Properties.GetString(CorrelationIdContext.MessagePropertyName)
            : textMessage.NMSCorrelationID ?? Guid.NewGuid().ToString("D");

        var eventType = textMessage.Properties.Contains("MessageType")
            ? textMessage.Properties.GetString("MessageType")
            : textMessage.NMSType ?? "UnknownEvent";

        using var correlationScope = LogContext.PushProperty(CorrelationIdContext.MessagePropertyName, correlationId);

        try
        {
            Guid entityId;
            string? reference = null;

            using (var doc = JsonDocument.Parse(textMessage.Text))
            {
                if (!doc.RootElement.TryGetProperty("transferId", out var idElement) ||
                    !idElement.TryGetGuid(out entityId))
                {
                    _logger.LogWarning("AuditConsumer received event without valid transferId; committing to skip");
                    session.Commit();
                    return;
                }

                if (doc.RootElement.TryGetProperty("reference", out var refElement))
                {
                    reference = refElement.GetString();
                }
            }

            using var refScope = LogContext.PushProperty("TransferReference", reference ?? string.Empty);

            await using var scope = _scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<BankDbContext>();

            var alreadyRecorded = await dbContext.AuditEvents
                .AsNoTracking()
                .AnyAsync(e => e.EntityId == entityId && e.EventType == eventType, stoppingToken);

            if (!alreadyRecorded)
            {
                dbContext.AuditEvents.Add(new AuditEvent
                {
                    Id = Guid.NewGuid(),
                    EventType = eventType,
                    EntityId = entityId,
                    Payload = textMessage.Text,
                    CorrelationId = correlationId,
                    CreatedAt = _timeProvider.GetUtcNow()
                });

                await dbContext.SaveChangesAsync(stoppingToken);
                _logger.LogInformation(
                    "Recorded audit event {EventType} for entity {EntityId} (Ref: {TransferReference})",
                    eventType,
                    entityId,
                    reference);
            }

            session.Commit();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "AuditConsumer failed to persist audit event; rolling back session");
            session.Rollback();
        }
    }
}
