using AsbExplorer.Models;

namespace AsbExplorer.Services;

public class ServiceBusConnectionService(ConnectionStore connectionStore, ConnectionClients clients)
{
    public IEnumerable<TreeNodeModel> GetConnections()
    {
        return connectionStore.Connections.Select(c => new TreeNodeModel(
            Id: $"conn:{c.Name}",
            DisplayName: c.Name,
            NodeType: TreeNodeType.Namespace,
            ConnectionName: c.Name
        ));
    }

    public async IAsyncEnumerable<TreeNodeModel> GetQueuesAsync(string connectionName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) yield break;

        var adminClient = lease.Administration;

        await foreach (var queue in adminClient.GetQueuesAsync())
        {
            yield return new TreeNodeModel(
                Id: $"conn:{connectionName}:queue:{queue.Name}",
                DisplayName: queue.Name,
                NodeType: TreeNodeType.Queue,
                ConnectionName: connectionName,
                EntityPath: queue.Name
            );
        }
    }

    public async IAsyncEnumerable<(BrokerAddress Address, long Count)> GetDeadLetterCountsAsync(string connectionName)
    {
        await using var lease = await clients.AcquireAsync(connectionName)
            ?? throw new InvalidOperationException("Unknown connection profile.");
        var admin = lease.Administration;
        await foreach (var queue in admin.GetQueuesRuntimePropertiesAsync())
            yield return (new(connectionName, queue.Name, null, true), queue.DeadLetterMessageCount);

        await foreach (var topic in admin.GetTopicsAsync())
        {
            await foreach (var sub in admin.GetSubscriptionsRuntimePropertiesAsync(topic.Name))
                yield return (new(connectionName, sub.SubscriptionName, topic.Name, true), sub.DeadLetterMessageCount);
        }
    }

    public Task<long> GetMessageCountAsync(BrokerAddress address)
    {
        var (connection, entity, topic, deadLetter) = address;
        return (topic, deadLetter) switch
        {
            (null, false) => GetQueueMessageCountAsync(connection, entity),
            (null, true) => GetQueueDlqMessageCountAsync(connection, entity),
            (_, false) => GetSubscriptionMessageCountAsync(connection, topic, entity),
            (_, true) => GetSubscriptionDlqMessageCountAsync(connection, topic, entity)
        };
    }

    public async Task<long> GetQueueMessageCountAsync(string connectionName, string queueName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) return -1;

        var adminClient = lease.Administration;
        var props = await adminClient.GetQueueRuntimePropertiesAsync(queueName);
        return props.Value.ActiveMessageCount;
    }

    public async Task<long> GetSubscriptionMessageCountAsync(string connectionName, string topicName, string subscriptionName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) return -1;

        var adminClient = lease.Administration;
        var props = await adminClient.GetSubscriptionRuntimePropertiesAsync(topicName, subscriptionName);
        return props.Value.ActiveMessageCount;
    }

    public async Task<long> GetQueueDlqMessageCountAsync(string connectionName, string queueName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) return -1;

        var adminClient = lease.Administration;
        var props = await adminClient.GetQueueRuntimePropertiesAsync(queueName);
        return props.Value.DeadLetterMessageCount;
    }

    public async Task<long> GetSubscriptionDlqMessageCountAsync(string connectionName, string topicName, string subscriptionName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) return -1;

        var adminClient = lease.Administration;
        var props = await adminClient.GetSubscriptionRuntimePropertiesAsync(topicName, subscriptionName);
        return props.Value.DeadLetterMessageCount;
    }

    public async IAsyncEnumerable<TreeNodeModel> GetTopicsAsync(string connectionName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) yield break;

        var adminClient = lease.Administration;

        await foreach (var topic in adminClient.GetTopicsAsync())
        {
            yield return new TreeNodeModel(
                Id: $"conn:{connectionName}:topic:{topic.Name}",
                DisplayName: topic.Name,
                NodeType: TreeNodeType.Topic,
                ConnectionName: connectionName,
                EntityPath: topic.Name
            );
        }
    }

    public async IAsyncEnumerable<TreeNodeModel> GetSubscriptionsAsync(string connectionName, string topicName)
    {
        await using var lease = await clients.AcquireAsync(connectionName);
        if (lease is null) yield break;

        var adminClient = lease.Administration;

        await foreach (var sub in adminClient.GetSubscriptionsAsync(topicName))
        {
            yield return new TreeNodeModel(
                Id: $"conn:{connectionName}:topic:{topicName}:sub:{sub.SubscriptionName}",
                DisplayName: sub.SubscriptionName,
                NodeType: TreeNodeType.TopicSubscription,
                ConnectionName: connectionName,
                EntityPath: sub.SubscriptionName,
                ParentEntityPath: topicName
            );
        }
    }
}
