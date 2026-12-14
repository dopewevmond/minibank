using Microsoft.Extensions.Diagnostics.HealthChecks;
using MiniBank.Api.Consumers;
using MiniBank.Api.Messaging;

namespace MiniBank.Api.Observability;

/// <summary>
/// Ready only once the audit and notification consumers have registered their durable topic
/// subscriptions; before that, transfer events published to the topic would never reach them.
/// </summary>
public sealed class TopicSubscriptionsHealthCheck : IHealthCheck
{
    private readonly INmsConnectionManager _connectionManager;
    private readonly TopicSubscriptions _subscriptions;

    public TopicSubscriptionsHealthCheck(INmsConnectionManager connectionManager, TopicSubscriptions subscriptions)
    {
        _connectionManager = connectionManager;
        _subscriptions = subscriptions;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (!_connectionManager.IsEnabled)
        {
            return Task.FromResult(HealthCheckResult.Healthy("Artemis messaging is disabled."));
        }

        var missing = _subscriptions.Missing;
        return Task.FromResult(missing.Count == 0
            ? HealthCheckResult.Healthy("All durable topic subscriptions are registered.")
            : HealthCheckResult.Unhealthy($"Waiting for durable topic subscriptions: {string.Join(", ", missing)}."));
    }
}
