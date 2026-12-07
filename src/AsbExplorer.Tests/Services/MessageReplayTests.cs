using AsbExplorer.Helpers;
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
    public async Task Single_edited_selection_preserves_id_and_reports_unconfirmed_removal_after_acknowledged_send()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var profiles = new ConnectionStore(Path.Combine(directory.FullName, "profiles.json"));
            await profiles.LoadAsync();
            await profiles.AddAsync(new("test", "offline"));
            var sender = new Sender(capacity: 1);
            var client = new Client(sender);
            await using var pool = new ConnectionClients(profiles, _ => client, _ => throw new NotSupportedException());
            IMessageRequeueService service = new MessageRequeueService(pool);
            await using var lease = await pool.AcquireAsync("test");
            var selection = new BrowseSelection(new("test", "sub", "topic", true),
                [Message(1) with { ConnectionGeneration = lease!.GenerationId }]);
            var result = await selection.ReplayAsync(service, true, BinaryData.FromString("edited"));

            Assert.Equal("topic", client.PublishDestination);
            Assert.Equal(("topic", "sub", SubQueue.DeadLetter), client.RemovalSource);
            Assert.Equal([ReplaySend.Acknowledged], result.Select(o => o.Send));
            Assert.Equal([ReplayRemoval.Unconfirmed], result.Select(o => o.Removal));
            Assert.Contains("not currently receivable", result[0].RemovalError);
            Assert.Equal("id-1", sender.Sends[0][0].MessageId);
            Assert.Equal("edited", sender.Sends[0][0].Body.ToString());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Late_queue_refresh_then_favorite_replay_reports_the_actual_topic_transfer_and_subscription_removal()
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
            var peek = new MessagePeekService(pool);
            var browse = new MessageBrowseSession((a, n) => peek.PeekMessagesAsync(a, n),
                _ => Task.FromResult(3L));
            IReadOnlyList<PeekedMessage> visible = [];
            browse.RowsLoaded += rows => visible = rows;
            var queue = new BrokerAddress("test", "orders", null, true);
            await browse.LoadAsync(queue, 3);
            var oldRows = visible;
            client.DelayedQueue = new();
            var refresh = browse.LoadAsync(queue, 3);
            Assert.False(refresh.IsCompleted);
            var favorite = new Favorite("test", "orders", TreeNodeType.TopicSubscriptionDeadLetter, "sales").ToTreeNode();
            await browse.LoadAsync(BrokerAddress.Resolve(favorite), 3);
            client.DelayedQueue.SetResult(Client.Rows("queue"));
            await refresh;
            Assert.Null(browse.Capture(oldRows));
            Assert.Equal("sales-1", visible[0].MessageId);
            var selection = Assert.IsType<BrowseSelection>(browse.Capture(visible));

            var results = await selection.ReplayAsync(new MessageRequeueService(pool), true);
            Assert.Equal("sales", client.PublishDestination);
            Assert.Equal(["sales-1", "sales-2"], sender.Sends.SelectMany(b => b).Select(m => m.MessageId));
            Assert.Equal(("sales", "orders", SubQueue.DeadLetter), client.RemovalSource);
            var text = ReplayPresentation.Results(results, true);
            Assert.Contains("Sends acknowledged: 1 of 3", text);
            Assert.Contains("Removals confirmed: 0 of 3", text);
            Assert.Contains("Seq 1: send acknowledged; removal unconfirmed", text);
            Assert.Contains("Seq 2: send unknown (ack lost); removal not attempted", text);
            Assert.Contains("Seq 3: send not attempted; removal not attempted", text);
            Assert.Contains("Investigate before retrying", text);
        }
        finally { directory.Delete(true); }
    }

    private sealed class Client(Sender sender) : ServiceBusClient
    {
        public TaskCompletionSource<IReadOnlyList<ServiceBusReceivedMessage>>? DelayedQueue;
        public static IReadOnlyList<ServiceBusReceivedMessage> Rows(string prefix) => Enumerable.Range(1, 3)
            .Select(i => ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: $"{prefix}-{i}", sequenceNumber: i,
                body: BinaryData.FromString("original"), timeToLive: TimeSpan.FromDays(1))).ToArray();
        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options)
        {
            Assert.Equal(("orders", SubQueue.DeadLetter), (queueName, options.SubQueue));
            return new Receiver(DelayedQueue?.Task ?? Task.FromResult(Rows("queue")), () => throw new InvalidOperationException("Queue removal!"));
        }
        public string? PublishDestination;
        public (string, string, SubQueue) RemovalSource;
        public override ServiceBusSender CreateSender(string queueOrTopicName)
        {
            PublishDestination = queueOrTopicName;
            return sender;
        }
        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            var sourceRows = (topicName, subscriptionName, options.SubQueue) == ("sales", "orders", SubQueue.DeadLetter)
                ? Rows(topicName) : [];
            return new Receiver(Task.FromResult(sourceRows), () => RemovalSource = (topicName, subscriptionName, options.SubQueue));
        }
        public override ValueTask DisposeAsync() => default;
    }

    private sealed class Receiver(Task<IReadOnlyList<ServiceBusReceivedMessage>> peek, Action receiving) : ServiceBusReceiver
    {
        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages,
            long? fromSequenceNumber, CancellationToken cancellationToken) => peek;
        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(int maxMessages,
            TimeSpan? maxWaitTime, CancellationToken cancellationToken)
        {
            receiving();
            return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([]);
        }
        public override ValueTask DisposeAsync() => default;
    }

    private static PeekedMessage Message(int i) => new($"id-{i}", i, DateTimeOffset.UtcNow, null, 0,
        null, null, null, TimeSpan.FromDays(1), null, new Dictionary<string, object>(), BinaryData.FromString("original"));

    internal sealed class Sender(int capacity, int failBatch = 0, Exception? failure = null) : ServiceBusSender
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
