using AsbExplorer.Models;
using AsbExplorer.Services;
using Azure;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace AsbExplorer.Tests.Services;

public sealed class BrokerRoutingTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    public void Dispose() => _dir.Delete(true);

    [Theory]
    [InlineData(null, false, 1)]
    [InlineData(null, true, 2)]
    [InlineData("sales", false, 3)]
    [InlineData("sales", true, 4)]
    public async Task Peek_and_count_route_to_the_same_entity_and_subqueue(string? topic, bool dlq, int count)
    {
        var profiles = new ConnectionStore(Path.Combine(_dir.FullName, "profiles.json"));
        await profiles.LoadAsync();
        await profiles.AddAsync(new("test", "offline"));
        var client = new Client();
        await using var pool = new ConnectionClients(profiles, _ => client, _ => new Admin());
        var source = new BrokerAddress("test", "orders", topic, dlq);
        await new MessagePeekService(pool).PeekMessagesAsync(source);
        Assert.Equal((topic, "orders", dlq ? SubQueue.DeadLetter : SubQueue.None), client.Route);
        Assert.Equal(count, await new ServiceBusConnectionService(profiles, pool).GetMessageCountAsync(source));
    }

    private sealed class Client : ServiceBusClient
    {
        public (string?, string, SubQueue) Route;
        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options)
        {
            Route = (null, queueName, options.SubQueue);
            return new Receiver();
        }
        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Route = (topicName, subscriptionName, options.SubQueue);
            return new Receiver();
        }
        public override ValueTask DisposeAsync() => default;
    }

    private sealed class Receiver : ServiceBusReceiver
    {
        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages,
            long? fromSequenceNumber, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([]);
        public override ValueTask DisposeAsync() => default;
    }

    private sealed class Admin : ServiceBusAdministrationClient
    {
        public override Task<Response<QueueRuntimeProperties>> GetQueueRuntimePropertiesAsync(string name, CancellationToken cancellationToken)
        {
            Assert.Equal("orders", name);
            return Task.FromResult(Response.FromValue(ServiceBusModelFactory.QueueRuntimeProperties(name,
                activeMessageCount: 1, deadLetterMessageCount: 2), null!));
        }
        public override Task<Response<SubscriptionRuntimeProperties>> GetSubscriptionRuntimePropertiesAsync(
            string topicName, string subscriptionName, CancellationToken cancellationToken)
        {
            Assert.Equal(("sales", "orders"), (topicName, subscriptionName));
            return Task.FromResult(Response.FromValue(ServiceBusModelFactory.SubscriptionRuntimeProperties(topicName, subscriptionName,
                activeMessageCount: 3, deadLetterMessageCount: 4), null!));
        }
    }
}
