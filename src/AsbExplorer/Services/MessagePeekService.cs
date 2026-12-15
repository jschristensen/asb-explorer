using Azure.Messaging.ServiceBus;
using AsbExplorer.Models;

namespace AsbExplorer.Services;

public class MessagePeekService(ConnectionClients clients)
{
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

        // Azure Service Bus SDK limits PeekMessagesAsync to 250 messages per call.
        // To retrieve more, we need to paginate using fromSequenceNumber.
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
