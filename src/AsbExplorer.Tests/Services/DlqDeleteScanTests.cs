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

    [Theory]
    [InlineData("edit", false)]
    [InlineData("environment", true)]
    [InlineData("edit with failing close", false)]
    [InlineData("remove", false)]
    [InlineData("missing environment", true)]
    public async Task Captured_rows_cannot_cross_connection_generations(string mutation, bool replay)
    {
        var variable = $"ASB_TEST_{Guid.NewGuid():N}";
        try
        {
            var environment = mutation.Contains("environment");
            Environment.SetEnvironmentVariable(variable, "first");
            if (environment) await _profiles.ReplaceAsync("test", new("test", $"env:{variable}"));
            var first = new Receiver(1);
            var second = new Receiver(1);
            var original = new Client(first) { FailDispose = mutation == "edit with failing close" };
            var replacement = new Client(second);
            await using var pool = new ConnectionClients(_profiles,
                key => key == "first" ? original : replacement, _ => throw new NotSupportedException());
            var peek = new MessagePeekService(pool);
            var recovery = new MessageRequeueService(pool);
            var address = new BrokerAddress("test", "queue", null, true);
            var browse = new MessageBrowseSession((a, n) => peek.PeekMessagesAsync(a, n), _ => Task.FromResult(1L));
            IReadOnlyList<PeekedMessage> visible = [];
            browse.RowsLoaded += rows => visible = rows;
            await browse.LoadAsync(address, 1);
            var stale = Assert.IsType<BrowseSelection>(browse.Capture(visible));
            Assert.True(first.Disposed); // No receiver survives the browse.
            if (environment) Environment.SetEnvironmentVariable(variable, mutation == "environment" ? "second" : null);
            else if (mutation == "remove") await _profiles.RemoveAsync("test");
            else await _profiles.ReplaceAsync("test", new("test", "second"));

            if (replay)
            {
                var outcome = Assert.Single(await stale.ReplayAsync(recovery, true, BinaryData.FromString("edited")));
                Assert.Equal(ReplaySend.NotAttempted, outcome.Send);
                Assert.Contains("refresh", outcome.SendError, StringComparison.OrdinalIgnoreCase);
            }
            else Assert.Contains("refresh", Assert.Single((await stale.DeleteAsync(recovery, null)).Failures).Error,
                StringComparison.OrdinalIgnoreCase);
            Assert.Empty(replacement.Sender.Sends);
            Assert.Empty(second.Completions);
            Assert.False(second.Disposed);
            Assert.Empty(first.Completions);
            Assert.Empty(original.Sender.Sends);

            if (mutation == "missing environment") Environment.SetEnvironmentVariable(variable, "second");
            if (mutation == "remove") await _profiles.AddAsync(new("test", "second"));
            await browse.LoadAsync(address, 1);
            var fresh = Assert.IsType<BrowseSelection>(browse.Capture(visible));
            if (replay) Assert.Equal(ReplayRemoval.Confirmed, Assert.Single(await fresh.ReplayAsync(recovery, true)).Removal);
            else Assert.Equal(1, (await fresh.DeleteAsync(recovery, null)).SuccessCount);
            Assert.Equal([1L], second.Completions);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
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
        var removing = recovery.DeleteMessagesAsync(new("test", "queue", null, true), await Rows(pool, 2, 3));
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
        var pool = Pool(new Receiver(2) { FailCompletion = 2, FailDispose = true });
        var service = new MessageRequeueService(pool);
        var selection = new BrowseSelection(new("test", "queue", null, true), await Rows(pool, 1, 2));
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
        var result = await Delete(receiver, [1, 2, 4], (_, _) => cts.Cancel(), cts.Token);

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
        var deleting = Delete(receiver, [1, 3], null, cancellationToken: cts.Token);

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
        var result = await Delete(new Receiver(3), [1, 3, 4], (current, total) => progress.Enqueue((current, total)));

        Assert.Equal(2, result.SuccessCount);
        Assert.Equal(4, Assert.Single(result.Failures).SequenceNumber);
        Assert.Equal((3, 3), progress.Last());
    }

    private static async Task<PeekedMessage[]> Rows(ConnectionClients pool, params long[] selected)
    {
        await using var lease = await pool.AcquireAsync("test");
        return selected.Select(seq => new PeekedMessage("id", seq, default, null, 0, null, null, null,
            TimeSpan.FromDays(1), null, new Dictionary<string, object>(), BinaryData.FromString("{}"))
            { ConnectionGeneration = lease!.GenerationId }).ToArray();
    }

    private Task<BulkRequeueResult> Delete(Receiver receiver, params long[] selected) => Delete(receiver, selected, null);

    private async Task<BulkRequeueResult> Delete(Receiver receiver, long[] selected, Action<int, int>? progress,
        CancellationToken cancellationToken = default)
    {
        var pool = Pool(receiver);
        return await new MessageRequeueService(pool).DeleteMessagesAsync(new("test", "queue", null, true),
            await Rows(pool, selected), progress, cancellationToken);
    }

    private MessageRequeueService Service(Receiver receiver) => new(Pool(receiver));

    private ConnectionClients Pool(Receiver receiver)
    {
        var pool = new ConnectionClients(_profiles, _ => new Client(receiver), _ => throw new NotSupportedException());
        _pools.Add(pool);
        return pool;
    }

    private sealed class Client(Receiver receiver) : ServiceBusClient
    {
        public bool Disposed;
        public bool FailDispose;
        public override ValueTask DisposeAsync() { Disposed = true; return FailDispose ? ValueTask.FromException(new IOException("client close")) : default; }
        public MessageReplayTests.Sender Sender { get; } = new(2);
        public override ServiceBusSender CreateSender(string queueOrTopicName) => Sender;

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

        public override Task<IReadOnlyList<ServiceBusReceivedMessage>> PeekMessagesAsync(int maxMessages, long? fromSequenceNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>([ServiceBusModelFactory.ServiceBusReceivedMessage(sequenceNumber: 1, messageId: "same-id", timeToLive: TimeSpan.FromDays(1), body: BinaryData.FromString("{}"))]);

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
