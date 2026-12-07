using AsbExplorer.Models;
using AsbExplorer.Services;

namespace AsbExplorer.Tests.Services;

public class MessageBrowseSessionTests
{
    private static readonly BrokerAddress Queue = new("prod", "orders", null, true);
    private static readonly BrokerAddress Subscription = Queue with { TopicName = "sales" };
    private static PeekedMessage Row(string id) => new(id, 42, default, null, 0, null, null, null,
        default, null, new Dictionary<string, object>(), BinaryData.FromString("{}"));

    [Fact]
    public async Task LateQueueRefreshCannotReplaceFavoriteOrRedirectItsCapturedDelete()
    {
        var broker = new Broker();
        var queueRow = Row("queue");
        var subRow = Row("subscription");
        broker.Rows[Queue] = [queueRow];
        broker.Rows[Subscription] = [subRow];
        var delayed = new TaskCompletionSource<IReadOnlyList<PeekedMessage>>();
        var pauseQueue = false;
        var session = new MessageBrowseSession((a, _) => pauseQueue && a == Queue ? delayed.Task :
            Task.FromResult<IReadOnlyList<PeekedMessage>>(broker.Rows[a].ToArray()), _ => Task.FromResult(1L));
        IReadOnlyList<PeekedMessage>? visible = null;
        session.RowsLoaded += rows => visible = rows;
        await session.LoadAsync(Queue, 10);
        pauseQueue = true;
        var refresh = session.LoadAsync(Queue, 10);
        Assert.Null(session.Capture([queueRow]));
        var favorite = new Favorite("prod", "orders", TreeNodeType.TopicSubscriptionDeadLetter, "sales").ToTreeNode();
        Assert.NotEqual(new Favorite("prod", "orders", TreeNodeType.QueueDeadLetter).ToTreeNode(), favorite);
        Assert.NotEqual(favorite, new Favorite("prod", "orders", TreeNodeType.TopicSubscriptionDeadLetter, "other").ToTreeNode());
        await session.LoadAsync(BrokerAddress.Resolve(favorite), 10);
        delayed.SetResult([queueRow]);
        await refresh;
        Assert.Same(subRow, Assert.Single(visible!));
        Assert.Null(session.Capture([queueRow]));
        var selected = Assert.IsType<BrowseSelection>(session.Capture([subRow]));
        pauseQueue = false;
        await session.LoadAsync(Queue, 10);
        await selected.DeleteAsync(broker, null);
        Assert.Empty(broker.Rows[Subscription]);
        Assert.Single(broker.Rows[Queue]);
    }

    [Fact]
    public async Task FailedCountCannotHideRowsOrDisplayPreviousTotal()
    {
        var row = Row("new");
        var unavailable = new TaskCompletionSource<long>();
        var session = new MessageBrowseSession((_, _) => Task.FromResult<IReadOnlyList<PeekedMessage>>([row]),
            a => a == Queue ? Task.FromResult(100L) : unavailable.Task);
        IReadOnlyList<PeekedMessage>? visible = null;
        long? total = null;
        session.RowsLoaded += rows => visible = rows;
        session.CountChanged += value => total = value;
        await session.LoadAsync(Queue, 10);
        Assert.Equal(100L, total);
        visible = null;
        var loading = session.LoadAsync(Subscription, 10);
        Assert.Same(row, Assert.Single(visible!));
        Assert.Null(total);
        unavailable.SetException(new IOException());
        await loading;
        Assert.NotNull(session.Capture([row]));
        Assert.Null(total);
    }

    [Fact]
    public async Task MissingEntityCountIsUnknownAndLateCountCannotReplaceIt()
    {
        var delayed = new TaskCompletionSource<long>();
        var session = new MessageBrowseSession((_, _) => Task.FromResult<IReadOnlyList<PeekedMessage>>([]),
            a => a == Queue ? delayed.Task : Task.FromResult(-1L));
        long? total = null;
        session.CountChanged += value => total = value;
        var old = session.LoadAsync(Queue, 10);
        await session.LoadAsync(Subscription, 10);
        delayed.SetResult(100);
        await old;
        Assert.Null(total);
    }

    private sealed class Broker : IMessageRequeueService
    {
        public Task<IReadOnlyList<ReplayOutcome>> ReplayAsync(BrokerAddress source, IReadOnlyList<ReplayMessage> messages, bool removeOriginals) => throw new NotSupportedException();
        public Dictionary<BrokerAddress, List<PeekedMessage>> Rows { get; } = [];
        public Task<BulkRequeueResult> DeleteMessagesAsync(string connectionName, string entityPath, string? topicName,
            IReadOnlyList<PeekedMessage> messages, Action<int, int>? onProgress = null, CancellationToken cancellationToken = default)
        {
            var target = Rows[new(connectionName, entityPath, topicName, true)];
            var removed = target.RemoveAll(row => messages.Any(m => m.SequenceNumber == row.SequenceNumber));
            return Task.FromResult(new BulkRequeueResult(removed, 0, []));
        }
        public Task<RequeueResult> SendToQueueAsync(string c, string q, PeekedMessage m, BinaryData? body = null) => throw new NotSupportedException();
        public Task<RequeueResult> SendToTopicAsync(string c, string t, PeekedMessage m, BinaryData? body = null) => throw new NotSupportedException();
        public Task<RequeueResult> CompleteFromQueueDlqAsync(string c, string q, long seq) => throw new NotSupportedException();
        public Task<RequeueResult> CompleteFromSubscriptionDlqAsync(string c, string t, string s, long seq) => throw new NotSupportedException();
        public Task<BulkRequeueResult> RequeueMessagesAsync(string c, string e, string? t, IReadOnlyList<PeekedMessage> m, bool remove, Action<int, int>? progress = null) => throw new NotSupportedException();
    }
}
