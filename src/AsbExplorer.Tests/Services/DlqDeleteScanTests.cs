using System.Collections.Concurrent;
using AsbExplorer.Models;
using AsbExplorer.Services;
using Azure.Messaging.ServiceBus;

namespace AsbExplorer.Tests.Services;

public class DlqDeleteScanTests : IAsyncLifetime
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private ConnectionStore _profiles = null!;
    private readonly List<ConnectionClients> _pools = [];

    public async Task InitializeAsync()
    {
        _profiles = new ConnectionStore(Path.Combine(_dir.FullName, "profiles.json"));
        await _profiles.LoadAsync();
        await _profiles.AddAsync(new("test", "first"));
    }

    public async Task DisposeAsync()
    {
        foreach (var pool in _pools) await pool.DisposeAsync();
        _dir.Delete(true);
    }

    [Fact]
    public async Task Rotated_profile_handles_new_recovery_while_original_finishes_lock_cleanup()
    {
        var held = new Receiver(2) { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var original = new Client(held) { FailDispose = true };
        var replacement = new Receiver(1);
        await using var pool = new ConnectionClients(_profiles,
            key => key == "first" ? original : new Client(replacement), _ => throw new NotSupportedException());
        var recovery = new MessageRequeueService(pool);
        var removing = recovery.DeleteMessagesAsync("test", "queue", null, [Message(2), Message(3)]);
        try
        {
            await held.Abandoning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await _profiles.AddAsync(new("test", "second"));
            Assert.True((await recovery.CompleteFromQueueDlqAsync("test", "queue", 1)).Success);
            Assert.Equal([1L], replacement.Completions);
            Assert.False(original.Disposed);
        }
        finally { held.Gate.SetResult(); }
        var result = await removing;
        Assert.Equal((1, 1), (result.SuccessCount, result.FailureCount));
        Assert.Equal(3, Assert.Single(result.Failures).SequenceNumber);
        Assert.True(original.Disposed);
    }

    [Theory]
    [InlineData(0, "not currently receivable")]
    [InlineData(1001, "scan limit")]
    public async Task Unreceived_selection_is_a_failure_with_the_scan_stop_reason(int available, string reason)
    {
        var receiver = new Receiver(available);
        var result = await Delete(receiver, 2000);

        Assert.Equal(0, result.SuccessCount);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(2000, failure.SequenceNumber);
        Assert.Contains(reason, failure.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Math.Min(available, 1000), receiver.Abandoned);

        var single = await Service(new Receiver(available)).CompleteFromQueueDlqAsync("test", "queue", 2000);
        Assert.False(single.Success);
        Assert.Equal(failure.Error, single.ErrorMessage);
    }

    [Fact]
    public async Task Delete_waits_for_nonselected_locks_before_disposing_receiver()
    {
        var receiver = new Receiver(2) { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var deleting = Delete(receiver, 2);
        try
        {
            await receiver.Abandoning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(deleting.IsCompleted);
            Assert.False(receiver.Disposed);
        }
        finally { receiver.Gate.SetResult(); }
        Assert.Equal(1, (await deleting).SuccessCount);
        Assert.Equal(1, receiver.Abandoned);
        Assert.True(receiver.Disposed);
    }

    [Fact]
    public async Task Single_subscription_scan_finds_selected_message_beyond_500()
    {
        var receiver = new Receiver(700);
        var result = await Service(receiver).CompleteFromSubscriptionDlqAsync("test", "topic", "sub", 600);

        Assert.True(result.Success);
        Assert.Equal([600L], receiver.Completions);
        Assert.Equal(599, receiver.Abandoned);
    }

    [Fact]
    public async Task Failed_completion_is_not_reported_as_removed_or_missing()
    {
        var receiver = new Receiver(3) { FailCompletion = 2 };
        var result = await Delete(receiver, 1, 2);

        Assert.Equal(1, result.SuccessCount);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(2, failure.SequenceNumber);
        Assert.Contains("completion not confirmed", failure.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("lock lost", failure.Error);
        Assert.Equal([1L, 2L], receiver.Completions.Order());
        Assert.Equal(2, receiver.Abandoned);

        var single = await Service(new Receiver(3) { FailCompletion = 2 })
            .CompleteFromQueueDlqAsync("test", "queue", 2);
        Assert.Equal(failure.Error, single.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receiver_close_failure_preserves_settlements(bool replay)
    {
        var service = Service(new Receiver(2) { FailCompletion = 2, FailDispose = true });
        var selection = new BrowseSelection(new("test", "queue", null, true), [Message(1), Message(2)]);
        if (replay)
        {
            var outcomes = await selection.ReplayAsync(service, true);
            Assert.All(outcomes, o => Assert.Equal(ReplaySend.Acknowledged, o.Send));
            Assert.Equal([(1L, ReplayRemoval.Confirmed), (2L, ReplayRemoval.Unconfirmed)],
                outcomes.Select(o => (o.SequenceNumber, o.Removal)));
            Assert.Contains("lock lost", outcomes[1].RemovalError);
        }
        else
        {
            var result = await selection.DeleteAsync(service, null);
            Assert.Equal((1, 1), (result.SuccessCount, result.FailureCount));
            var failure = Assert.Single(result.Failures);
            Assert.Equal(2, failure.SequenceNumber);
            Assert.Contains("lock lost", failure.Error);
        }
    }

    [Fact]
    public async Task Cancellation_after_confirmation_identifies_only_unconfirmed_removals()
    {
        using var cts = new CancellationTokenSource();
        var receiver = new Receiver(3) { WaitForCancellation = 2 };
        var result = await Service(receiver).DeleteMessagesAsync("test", "queue", null,
            [Message(1), Message(2), Message(4)], (_, _) => cts.Cancel(), cts.Token);

        Assert.Equal((1, 2), (result.SuccessCount, result.FailureCount));
        var failures = result.Failures.ToDictionary(f => f.SequenceNumber, f => f.Error);
        Assert.Contains("cancel", failures[2], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not currently receivable", failures[4]);
        Assert.Equal(2, receiver.Abandoned);
        Assert.True(receiver.Disposed);
    }

    [Fact]
    public async Task Cancellation_releases_all_outstanding_locks_before_disposal()
    {
        using var cts = new CancellationTokenSource();
        var receiver = new Receiver(2) { AfterReceive = cts.Cancel };
        var deleting = Service(receiver).DeleteMessagesAsync("test", "queue", null,
            [Message(1), Message(3)], cancellationToken: cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deleting);
        Assert.Empty(receiver.Completions);
        Assert.Equal(2, receiver.Abandoned);
        Assert.True(receiver.Disposed);
    }

    [Fact]
    public async Task Delete_empty_selection_does_not_open_a_receiver()
    {
        var receiver = new Receiver(2);
        var result = await Delete(receiver);
        Assert.Empty(result.Failures);
        Assert.Equal(0, result.SuccessCount);
        Assert.False(receiver.Disposed);
    }

    [Fact]
    public async Task Delete_finishes_progress_for_the_whole_selection_including_misses()
    {
        var progress = new ConcurrentQueue<(int, int)>();
        var result = await Service(new Receiver(3)).DeleteMessagesAsync("test", "queue", null,
            [Message(1), Message(3), Message(4)], (current, total) => progress.Enqueue((current, total)));

        Assert.Equal(2, result.SuccessCount);
        Assert.Equal(4, Assert.Single(result.Failures).SequenceNumber);
        Assert.Equal((3, 3), progress.Last());
    }

    private static PeekedMessage Message(long seq) => new("id", seq, default, null, 0, null, null, null, TimeSpan.FromDays(1), null,
        new Dictionary<string, object>(), BinaryData.FromString("{}"));

    private Task<BulkRequeueResult> Delete(Receiver receiver, params long[] selected) =>
        Service(receiver).DeleteMessagesAsync("test", "queue", null, selected.Select(Message).ToArray());

    private MessageRequeueService Service(Receiver receiver)
    {
        var pool = new ConnectionClients(_profiles, _ => new Client(receiver), _ => throw new NotSupportedException());
        _pools.Add(pool);
        return new MessageRequeueService(pool);
    }

    private sealed class Client(Receiver receiver) : ServiceBusClient
    {
        public bool Disposed;
        public bool FailDispose;
        public override ValueTask DisposeAsync() { Disposed = true; return FailDispose ? ValueTask.FromException(new IOException("client close")) : default; }
        public override ServiceBusSender CreateSender(string queueOrTopicName) => new MessageReplayTests.Sender(2);

        public override ServiceBusReceiver CreateReceiver(string topicName, string subscriptionName, ServiceBusReceiverOptions options)
        {
            Assert.Equal(("topic", "sub", SubQueue.DeadLetter), (topicName, subscriptionName, options.SubQueue));
            return receiver;
        }

        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options) => receiver;
    }

    private sealed class Receiver(int count) : ServiceBusReceiver
    {
        public long? FailCompletion;
        public bool FailDispose;
        public long? WaitForCancellation;
        public Action? AfterReceive;
        public ConcurrentBag<long> Completions = [];
        private int received;
        public int Abandoned;
        public bool Disposed;
        public TaskCompletionSource? Gate;
        public TaskCompletionSource Abandoning = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveMessagesAsync(int maxMessages, TimeSpan? maxWaitTime, CancellationToken cancellationToken)
        {
            var batch = Enumerable.Range(received + 1, Math.Min(maxMessages, count - received))
                .Select(i => ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: i)).ToArray();
            received += batch.Length;
            AfterReceive?.Invoke();
            return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(batch);
        }

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken)
        {
            Completions.Add(message.SequenceNumber);
            if (message.SequenceNumber == WaitForCancellation) return Task.Delay(Timeout.Infinite, cancellationToken);
            return message.SequenceNumber == FailCompletion ? Task.FromException(new InvalidOperationException("lock lost")) : Task.CompletedTask;
        }

        public override async Task AbandonMessageAsync(ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify, CancellationToken cancellationToken)
        {
            Abandoning.TrySetResult();
            if (Gate != null) await Gate.Task;
            Interlocked.Increment(ref Abandoned);
        }

        public override ValueTask DisposeAsync() { Disposed = true; return FailDispose ? ValueTask.FromException(new IOException("receiver close")) : default; }
    }
}
