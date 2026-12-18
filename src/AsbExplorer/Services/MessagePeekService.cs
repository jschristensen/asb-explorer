using Azure.Messaging.ServiceBus;
using AsbExplorer.Models;

namespace AsbExplorer.Services;

public class MessagePeekService(ConnectionClients clients)
{
    /// <summary>
    /// Reads up to <paramref name="maxMessages"/> messages without locking or removing them.
    /// Set <c>address.IsDeadLetter</c> to read the dead-letter queue instead of active messages.
    /// </summary>
    /// <param name="address">The saved connection and queue or topic subscription to read.</param>
    /// <param name="maxMessages">The page size. The full page, including bodies, is held in memory.</param>
    /// <param name="fromSequenceNumber">
    /// Start at or after this sequence number. Omit it to start at the beginning.
    /// Sequence numbers can have gaps. Resume at the last returned sequence number plus one.
    /// Stop on an empty page or at <see cref="long.MaxValue"/>.
    /// </param>
    /// <returns>The messages in sequence order, or an empty list if no messages match or the profile is missing.</returns>
    public async Task<IReadOnlyList<PeekedMessage>> PeekMessagesAsync(
        BrokerAddress address,
        int maxMessages = 50,
        long? fromSequenceNumber = null)
    {
        await using var lease = await clients.AcquireAsync(address.ConnectionName);
        if (lease is null) return [];

        var options = new ServiceBusReceiverOptions { SubQueue = address.IsDeadLetter ? SubQueue.DeadLetter : SubQueue.None };
        await using var receiver = address.TopicName is { } topic
            ? lease.Messaging.CreateReceiver(topic, address.EntityPath, options)
            : lease.Messaging.CreateReceiver(address.EntityPath, options);

        // A short batch does not mean the queue is empty.
        const int batchSize = 250;
        var allMessages = new List<ServiceBusReceivedMessage>();
        long? currentFromSequence = fromSequenceNumber;

        while (allMessages.Count < maxMessages)
        {
            var remaining = maxMessages - allMessages.Count;
            var toFetch = Math.Min(remaining, batchSize);

            var batch = currentFromSequence.HasValue
                ? await receiver.PeekMessagesAsync(toFetch, currentFromSequence.Value)
                : await receiver.PeekMessagesAsync(toFetch);

            if (batch.Count == 0)
                break;

            allMessages.AddRange(batch);

            // Next batch starts after the last message's sequence number
            if (batch[^1].SequenceNumber == long.MaxValue) break;
            currentFromSequence = batch[^1].SequenceNumber + 1;
        }

        return allMessages.Select(m => new PeekedMessage(
            MessageId: m.MessageId,
            SequenceNumber: m.SequenceNumber,
            EnqueuedTime: m.EnqueuedTime,
            Subject: m.Subject,
            DeliveryCount: m.DeliveryCount,
            ContentType: m.ContentType,
            CorrelationId: m.CorrelationId,
            SessionId: m.SessionId,
            TimeToLive: m.TimeToLive,
            ScheduledEnqueueTime: m.ScheduledEnqueueTime == default
                ? null
                : m.ScheduledEnqueueTime,
            ApplicationProperties: m.ApplicationProperties,
            Body: m.Body
        )
        {
            DeadLetterReason = m.DeadLetterReason,
            DeadLetterErrorDescription = m.DeadLetterErrorDescription,
            ConnectionGeneration = lease.GenerationId
        }).ToList();
    }
}
