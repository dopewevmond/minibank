using Apache.NMS;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MiniBank.Api.Messaging;

namespace MiniBank.Api.Observability;

public sealed class ArtemisHealthCheck : IHealthCheck
{
    private readonly INmsConnectionManager _connectionManager;

    public ArtemisHealthCheck(INmsConnectionManager connectionManager)
    {
        _connectionManager = connectionManager;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (!_connectionManager.IsEnabled)
        {
            return HealthCheckResult.Healthy("Artemis messaging is disabled.");
        }

        try
        {
            var connection = await _connectionManager.GetStartedConnectionAsync(cancellationToken);
            using var session = connection.CreateSession(AcknowledgementMode.AutoAcknowledge);
            return HealthCheckResult.Healthy("ActiveMQ Artemis broker is reachable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("ActiveMQ Artemis broker is unreachable.", ex);
        }
    }
}
