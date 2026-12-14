using Microsoft.Extensions.Diagnostics.HealthChecks;
using MiniBank.Api.Consumers;
using MiniBank.Api.Messaging;
using MiniBank.Api.Observability;
using NSubstitute;

namespace MiniBank.UnitTests;

public sealed class TopicSubscriptionsHealthCheckTests
{
    private static async Task<HealthCheckResult> CheckAsync(TopicSubscriptions subscriptions, bool artemisEnabled = true)
    {
        var connectionManager = Substitute.For<INmsConnectionManager>();
        connectionManager.IsEnabled.Returns(artemisEnabled);
        var check = new TopicSubscriptionsHealthCheck(connectionManager, subscriptions);
        return await check.CheckHealthAsync(new HealthCheckContext());
    }

    [Fact]
    public async Task Unhealthy_AndNamesBothSubscriptions_BeforeAnyConsumerHasSubscribed()
    {
        var result = await CheckAsync(new TopicSubscriptions());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains(AuditConsumer.SubscriptionName, result.Description);
        Assert.Contains(NotificationConsumer.SubscriptionName, result.Description);
    }

    [Fact]
    public async Task Unhealthy_AndNamesTheMissingSubscription_WhileOnlyOneConsumerHasSubscribed()
    {
        var subscriptions = new TopicSubscriptions();
        subscriptions.MarkRegistered(NotificationConsumer.SubscriptionName);

        var result = await CheckAsync(subscriptions);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains(AuditConsumer.SubscriptionName, result.Description);
        Assert.DoesNotContain(NotificationConsumer.SubscriptionName, result.Description);
    }

    [Fact]
    public async Task Healthy_OnceEveryConsumerHasSubscribed()
    {
        var subscriptions = new TopicSubscriptions();
        subscriptions.MarkRegistered(AuditConsumer.SubscriptionName);
        subscriptions.MarkRegistered(NotificationConsumer.SubscriptionName);

        var result = await CheckAsync(subscriptions);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task Healthy_WhenArtemisMessagingIsDisabled()
    {
        var result = await CheckAsync(new TopicSubscriptions(), artemisEnabled: false);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }
}
