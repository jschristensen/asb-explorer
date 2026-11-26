using AsbExplorer.Models;
using AsbExplorer.Services;
using Azure.Messaging.ServiceBus;

namespace AsbExplorer.Tests.Services;

public class DlqDeleteScanTests
{
    [Theory]
    [InlineData(3, "not currently receivable")]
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

    private static Task<BulkRequeueResult> Delete(Receiver receiver, long seq) =>
        new Service(new Client(receiver)).DeleteMessagesAsync("test", "queue", null,
            [new PeekedMessage("id", seq, default, null, 0, null, null, null, default, null, new Dictionary<string, object>(), BinaryData.FromString("{}"))]);

    private sealed class Service(Client client) : MessageRequeueService(null!)
    {
        protected override Task<ServiceBusClient?> GetOrCreateClientAsync(string connectionName) => Task.FromResult<ServiceBusClient?>(client);
    }

    private sealed class Client(Receiver receiver) : ServiceBusClient
    {
        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options) => receiver;
    }

    private sealed class Receiver(int count) : ServiceBusReceiver
    {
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
            return Task.FromResult<IReadOnlyList<ServiceBusReceivedMessage>>(batch);
        }

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken) => Task.CompletedTask;

        public override async Task AbandonMessageAsync(ServiceBusReceivedMessage message, IDictionary<string, object>? propertiesToModify, CancellationToken cancellationToken)
        {
            Abandoning.TrySetResult();
            if (Gate != null) await Gate.Task;
            Interlocked.Increment(ref Abandoned);
        }

        public override ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
