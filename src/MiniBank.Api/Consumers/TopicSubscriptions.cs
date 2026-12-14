using System.Collections.Concurrent;

namespace MiniBank.Api.Consumers;

/// <summary>
/// Records which durable subscriptions on the transfer events topic this instance has registered
/// with the broker. A topic delivers a message only to subscriptions that exist when it is
/// published, so until every consumer has subscribed, events published by the transfer processor
/// can be lost to it. <see cref="Observability.TopicSubscriptionsHealthCheck"/> keeps the instance
/// out of /health/ready until then. Once registered, a durable subscription keeps collecting
/// messages on the broker even while its consumer reconnects, so a name is never unmarked.
/// </summary>
public sealed class TopicSubscriptions
{
    public static readonly IReadOnlyList<string> Required =
    [
        AuditConsumer.SubscriptionName,
        NotificationConsumer.SubscriptionName,
    ];

    private readonly ConcurrentDictionary<string, bool> _registered = new(StringComparer.Ordinal);

    public void MarkRegistered(string subscriptionName) => _registered[subscriptionName] = true;

    public IReadOnlyList<string> Missing => Required.Where(name => !_registered.ContainsKey(name)).ToList();
}
