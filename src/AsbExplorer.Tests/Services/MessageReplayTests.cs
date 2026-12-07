using AsbExplorer.Models;
using AsbExplorer.Services;
using Azure.Messaging.ServiceBus;

namespace AsbExplorer.Tests.Services;

public class MessageReplayTests
{
    [Fact]
    public async Task Ambiguous_middle_batch_preserves_first_batch_and_only_removes_confirmed_sends()
    {
        var sender = new Sender(capacity: 2, failBatch: 2);
        var requests = Enumerable.Range(1, 6).Select(i => new ReplayMessage(Message(i),
            i == 1 ? BinaryData.FromString("edited") : null)).ToArray();
        List<long> removals = [];
        var result = await MessageReplay.RunAsync(sender, requests, ids =>
        {
            removals.AddRange(ids);
            return Task.FromResult(new BulkRequeueResult(1, 1, [(2, "not currently receivable")]));
        });

        Assert.Equal([ReplaySend.Acknowledged, ReplaySend.Acknowledged, ReplaySend.Unknown,
            ReplaySend.Unknown, ReplaySend.NotAttempted, ReplaySend.NotAttempted], result.Select(r => r.Send));
        Assert.Equal([ReplayRemoval.Confirmed, ReplayRemoval.Unconfirmed, ReplayRemoval.NotAttempted,
            ReplayRemoval.NotAttempted, ReplayRemoval.NotAttempted, ReplayRemoval.NotAttempted], result.Select(r => r.Removal));
        Assert.Equal("not currently receivable", result[1].RemovalError);
        Assert.Equal([1L, 2L], removals);
        Assert.Equal(["id-1", "id-2", "id-3", "id-4"], sender.Sends.SelectMany(b => b).Select(m => m.MessageId));
        Assert.Equal("edited", sender.Sends[0][0].Body.ToString());
        Assert.Equal("original", sender.Sends[0][1].Body.ToString());
    }

    [Fact]
    public async Task Broker_size_rejection_is_a_known_failure_not_an_unknown_send()
    {
        var sender = new Sender(capacity: 1, failBatch: 1,
            failure: new ServiceBusException("too large", ServiceBusFailureReason.MessageSizeExceeded));
        var result = await MessageReplay.RunAsync(sender, [new(Message(1)), new(Message(2))]);
        Assert.Equal([ReplaySend.Failed, ReplaySend.NotAttempted], result.Select(r => r.Send));
        Assert.Contains("too large", result[0].SendError);
        Assert.Single(sender.Sends);
    }

    [Fact]
    public async Task Service_reports_partial_transfer_and_settlement_to_the_caller_at_the_subscription_source()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profiles = new ConnectionStore(Path.Combine(directory.FullName, "profiles.json"));
            await profiles.LoadAsync();
            await profiles.AddAsync(new("test", "offline"));
            var sender = new Sender(capacity: 1, failBatch: 2);
            var client = new Client(sender);
            await using var pool = new ConnectionClients(profiles, _ => client, _ => throw new NotSupportedException());
            IMessageRequeueService service = new MessageRequeueService(pool);
            var result = await service.ReplayAsync(new("test", "sub", "topic", true),
                [new(Message(1), BinaryData.FromString("edited")), new(Message(2)), new(Message(3))], true);

            Assert.Equal("topic", client.PublishDestination);
            Assert.Equal(("topic", "sub", SubQueue.DeadLetter), client.RemovalSource);
            Assert.Equal([ReplaySend.Acknowledged, ReplaySend.Unknown, ReplaySend.NotAttempted], result.Select(o => o.Send));
            Assert.Equal([ReplayRemoval.Unconfirmed, ReplayRemoval.NotAttempted, ReplayRemoval.NotAttempted], result.Select(o => o.Removal));
            Assert.Contains("not currently receivable", result[0].RemovalError);
            Assert.Equal("edited", sender.Sends[0][0].Body.ToString());
        }
        finally { directory.Delete(true); }
    }

    private sealed class Client(Sender sender) : ServiceBusClient
    {
        public string? PublishDestination;
        public (string, string, SubQueue) RemovalSource;
        public override ServiceBusSender CreateSender(string queueOrTopicName)
        {
            PublishDestination = queueOrTopicName;
            return sender;
        }
        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            RemovalSource = (topicName, subscriptionName, options.SubQueue);
            return new EmptyReceiver();
        }
        public override ValueTask DisposeAsync() => default;
    }

    private sealed class EmptyReceiver : ServiceBusReceiver
    {
        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(int maxMessages,
            TimeSpan? maxWaitTime, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([]);
        public override ValueTask DisposeAsync() => default;
    }

    private static PeekedMessage Message(int i) => new($"id-{i}", i, DateTimeOffset.UtcNow, null, 0,
        null, null, null, TimeSpan.FromDays(1), null, new Dictionary<string, object>(), BinaryData.FromString("original"));

    private sealed class Sender(int capacity, int failBatch = 0, Exception? failure = null) : ServiceBusSender
    {
        private readonly Dictionary<ServiceBusMessageBatch, List<ServiceBusMessage>> _batches = [];
        public List<List<ServiceBusMessage>> Sends { get; } = [];

        public override ValueTask DisposeAsync() => default;

        public override ValueTask<ServiceBusMessageBatch> CreateMessageBatchAsync(CancellationToken cancellationToken = default)
        {
            List<ServiceBusMessage> messages = [];
            var batch = ServiceBusModelFactory.ServiceBusMessageBatch(100, messages, new(), _ => messages.Count < capacity);
            _batches.Add(batch, messages);
            return ValueTask.FromResult(batch);
        }

        public override Task SendMessagesAsync(ServiceBusMessageBatch batch, CancellationToken cancellationToken = default)
        {
            Sends.Add(_batches[batch]);
            return Sends.Count == failBatch ? Task.FromException(failure ?? new TimeoutException("ack lost")) : Task.CompletedTask;
        }
    }
}
