using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;
using AsbExplorer.Models;

namespace AsbExplorer.Services;

public class MessageRequeueService(ConnectionClients clients) : IMessageRequeueService
{

    public Task<RequeueResult> SendToQueueAsync(
        string connectionName,
        string queueName,
        PeekedMessage originalMessage,
        BinaryData? modifiedBody = null)
    {
        return SendToEntityAsync(connectionName, queueName, originalMessage, modifiedBody);
    }

    public Task<RequeueResult> SendToTopicAsync(
        string connectionName,
        string topicName,
        PeekedMessage originalMessage,
        BinaryData? modifiedBody = null)
    {
        return SendToEntityAsync(connectionName, topicName, originalMessage, modifiedBody);
    }

    public Task<RequeueResult> CompleteFromQueueDlqAsync(
        string connectionName,
        string queueName,
        long sequenceNumber)
    {
        return CompleteFromDlqAsync(connectionName, queueName, null, sequenceNumber);
    }

    public Task<RequeueResult> CompleteFromSubscriptionDlqAsync(
        string connectionName,
        string topicName,
        string subscriptionName,
        long sequenceNumber)
    {
        return CompleteFromDlqAsync(connectionName, subscriptionName, topicName, sequenceNumber);
    }

    private const string RefreshRequired = "Connection profile changed or is unavailable; refresh the message list before retrying.";
    private const int MaxConcurrency = 10;

    public async Task<BulkRequeueResult> RequeueMessagesAsync(
        string connectionName,
        string entityPath,
        string? topicName,
        IReadOnlyList<PeekedMessage> messages,
        bool removeOriginals,
        Action<int, int>? onProgress = null)
    {
        onProgress?.Invoke(0, messages.Count);
        var results = await ReplayAsync(new(connectionName, entityPath, topicName, true),
            messages.Select(m => new ReplayMessage(m)).ToArray(), removeOriginals);
        onProgress?.Invoke(messages.Count, messages.Count);
        var failures = results.Where(o => o.Send != ReplaySend.Acknowledged || o.Removal == ReplayRemoval.Unconfirmed)
            .Select(o => (o.SequenceNumber, o.RemovalError != null
                ? $"Send acknowledged; removal not confirmed: {o.RemovalError}"
                : $"Send {o.Send}: {o.SendError}")).ToArray();
        return new BulkRequeueResult(results.Count - failures.Length, failures.Length, failures);
    }

    public async Task<IReadOnlyList<ReplayOutcome>> ReplayAsync(BrokerAddress source,
        IReadOnlyList<ReplayMessage> messages, bool removeOriginals)
    {
        if (messages.Count == 0) return [];
        IReadOnlyList<ReplayOutcome>? results = null;
        try
        {
            if (removeOriginals && !source.IsDeadLetter)
                throw new InvalidOperationException("Removal requires a dead-letter source.");
            await using var lease = await clients.AcquireForRowsAsync(source.ConnectionName, messages.Select(m => m.Original));
            if (lease is null) throw new InvalidOperationException(RefreshRequired);
            var client = lease.Messaging;
            await using var sender = client.CreateSender(source.TopicName ?? source.EntityPath);
            results = await MessageReplay.RunAsync(sender, messages, removeOriginals
                ? ids => RemoveFromDlqAsync(client, source, ids)
                : null);
        }
        catch (Exception ex)
        {
            // A close failure after the operation cannot undo the recorded broker acknowledgements.
            if (results is null)
                return messages.Select(m => new ReplayOutcome(m.Original.SequenceNumber, SendError: ex.Message)).ToArray();
        }
        return results;
    }

    public async Task<BulkRequeueResult> DeleteMessagesAsync(
        BrokerAddress source,
        IReadOnlyList<PeekedMessage> messages,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (messages.Count == 0)
            return new BulkRequeueResult(0, 0, []);

        var sequenceNumbers = messages.Select(m => m.SequenceNumber).ToHashSet();

        if (!source.IsDeadLetter) throw new InvalidOperationException("Removal requires a dead-letter source.");
        var lease = await clients.AcquireForRowsAsync(source.ConnectionName, messages);
        if (lease is null) return new(0, sequenceNumbers.Count, sequenceNumbers.Select(seq => (seq, RefreshRequired)).ToArray());
        return await RemoveAndCloseAsync(lease, () => RemoveFromDlqAsync(lease.Messaging, source,
            sequenceNumbers, onProgress, cancellationToken));
    }

    private async Task<BulkRequeueResult> RemoveWithLeaseAsync(string connectionName, string entityPath,
        string? topicName, HashSet<long> sequenceNumbers, Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var lease = await clients.AcquireAsync(connectionName);
        return await RemoveAndCloseAsync(lease, () => RemoveFromDlqAsync(lease?.Messaging,
            new(connectionName, entityPath, topicName, true), sequenceNumbers, onProgress, cancellationToken));
    }

    private static async Task<BulkRequeueResult> RemoveAndCloseAsync(IAsyncDisposable? resource, Func<Task<BulkRequeueResult>> remove)
    {
        BulkRequeueResult? result = null;
        try
        {
            await using var owned = resource;
            result = await remove();
        }
        catch when (result != null) { /* SDK close cannot undo a recorded settlement. */ }
        return result;
    }

    private static async Task<BulkRequeueResult> RemoveFromDlqAsync(
        ServiceBusClient? client,
        BrokerAddress source,
        HashSet<long> sequenceNumbers,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (client is null)
        {
            var connectionFailures = sequenceNumbers.Select(s => (s, "Connection not found")).ToList();
            return new BulkRequeueResult(0, sequenceNumbers.Count, connectionFailures);
        }

        var receiver = source.TopicName is { } topic
            ? client.CreateReceiver(topic, source.EntityPath, DlqReceiverOptions)
            : client.CreateReceiver(source.EntityPath, DlqReceiverOptions);

        return await RemoveAndCloseAsync(receiver, () => SettleSelectedAsync(receiver, sequenceNumbers, onProgress, cancellationToken));
    }

    private static async Task<BulkRequeueResult> SettleSelectedAsync(ServiceBusReceiver receiver,
        HashSet<long> sequenceNumbers, Action<int, int>? onProgress, CancellationToken cancellationToken)
    {
        var selected = new Dictionary<long, ServiceBusReceivedMessage>();
        var received = new List<ServiceBusReceivedMessage>();
        var confirmed = new ConcurrentBag<ServiceBusReceivedMessage>();

        // Receive all messages and categorize
        const int batchSize = 100;
        const int maxTotal = 1000;

        var completed = 0;
        var failures = new ConcurrentBag<(long SequenceNumber, string Error)>();

        try
        {
            while (received.Count < maxTotal && selected.Count < sequenceNumbers.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var batch = await receiver.ReceiveMessagesAsync(Math.Min(batchSize, maxTotal - received.Count), TimeSpan.FromSeconds(2), cancellationToken);
                if (batch.Count == 0)
                    break;

                received.AddRange(batch);
                foreach (var msg in batch)
                {
                    if (sequenceNumbers.Contains(msg.SequenceNumber))
                        selected[msg.SequenceNumber] = msg;
                }
            }

            // Complete matching messages concurrently
            await Parallel.ForEachAsync(
                selected.Values,
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = cancellationToken },
                async (msg, ct) =>
                {
                    try
                    {
                        await receiver.CompleteMessageAsync(msg, ct);
                        confirmed.Add(msg);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failures.Add((msg.SequenceNumber, $"DLQ completion not confirmed: {ex.Message}"));
                    }

                    var current = Interlocked.Increment(ref completed);
                    onProgress?.Invoke(current, sequenceNumbers.Count);
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !confirmed.IsEmpty)
        {
            // Workers have joined. Keep both acknowledged and failed completions; only the rest are unresolved.
            var unresolved = selected.Keys.Except(confirmed.Select(m => m.SequenceNumber))
                .Except(failures.Select(f => f.SequenceNumber)).ToArray();
            foreach (var seq in unresolved)
                failures.Add((seq, "DLQ completion not confirmed: operation cancelled."));
        }
        finally
        {
            // Keep the receiver alive until all release attempts finish, even on cancellation.
            await Parallel.ForEachAsync(
                received.Except(confirmed),
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrency, CancellationToken = CancellationToken.None },
                async (msg, _) =>
                {
                    try { await receiver.AbandonMessageAsync(msg); }
                    catch { /* Best effort: a remaining lock will expire. */ }
                });
        }

        var missReason = received.Count >= maxTotal
            ? $"DLQ scan limit reached ({maxTotal} messages); selected message was not received."
            : "Message not currently receivable from DLQ; refresh and retry.";
        foreach (var seq in sequenceNumbers.Except(selected.Keys))
        {
            failures.Add((seq, missReason));
        }

        onProgress?.Invoke(sequenceNumbers.Count, sequenceNumbers.Count);
        return new BulkRequeueResult(confirmed.Count, failures.Count, failures.ToList());
    }

    private static ServiceBusReceiverOptions DlqReceiverOptions { get; } = new()
    {
        SubQueue = SubQueue.DeadLetter,
        ReceiveMode = ServiceBusReceiveMode.PeekLock
    };

    private async Task<RequeueResult> SendToEntityAsync(
        string connectionName,
        string entityName,
        PeekedMessage originalMessage,
        BinaryData? modifiedBody = null)
    {
        var outcomes = await ReplayAsync(new(connectionName, entityName, null, false),
            [new(originalMessage, modifiedBody)], false);
        var sent = outcomes[0];
        return new RequeueResult(sent.Send == ReplaySend.Acknowledged, sent.SendError);
    }

    private async Task<RequeueResult> CompleteFromDlqAsync(
        string connectionName,
        string entityPath,
        string? topicName,
        long sequenceNumber)
    {
        try
        {
            var result = await RemoveWithLeaseAsync(connectionName, entityPath, topicName, [sequenceNumber]);
            return result.SuccessCount == 1
                ? new RequeueResult(true, null)
                : new RequeueResult(false, result.Failures.Single().Error);
        }
        catch (Exception ex)
        {
            return new RequeueResult(false, ex.Message);
        }
    }

}
