using AsbExplorer.Models;
using Azure.Messaging.ServiceBus;

namespace AsbExplorer.Services;

public static class MessageReplay
{
    public static async Task<IReadOnlyList<ReplayOutcome>> RunAsync(ServiceBusSender sender,
        IReadOnlyList<ReplayMessage> messages, Func<HashSet<long>, Task<BulkRequeueResult>>? remove = null)
    {
        var outcomes = messages.Select(m => new ReplayOutcome(m.Original.SequenceNumber)).ToArray();
        int next = 0;
        while (next < messages.Count)
        {
            var first = next;
            try
            {
                using var batch = await sender.CreateMessageBatchAsync();
                while (next < messages.Count && batch.TryAddMessage(Outgoing(messages[next])))
                    next++;
                if (first == next)
                    throw new InvalidOperationException("Message exceeds maximum batch size");

                try
                {
                    await sender.SendMessagesAsync(batch);
                }
                catch (Exception ex)
                {
                    // The broker may have accepted the transfer before its acknowledgement was lost.
                    var status = ex is ServiceBusException { Reason: ServiceBusFailureReason.MessageSizeExceeded
                        or ServiceBusFailureReason.MessagingEntityNotFound or ServiceBusFailureReason.MessagingEntityDisabled }
                        or UnauthorizedAccessException ? ReplaySend.Failed : ReplaySend.Unknown;
                    for (int i = first; i < next; i++)
                        outcomes[i] = outcomes[i] with { Send = status, SendError = ex.Message };
                    break;
                }
                for (int i = first; i < next; i++)
                    outcomes[i] = outcomes[i] with { Send = ReplaySend.Acknowledged };
            }
            catch (Exception ex) when (next < messages.Count)
            {
                outcomes[next] = outcomes[next] with { Send = ReplaySend.Failed, SendError = ex.Message };
                break;
            }
        }

        var confirmed = outcomes.Where(o => o.Send == ReplaySend.Acknowledged).Select(o => o.SequenceNumber).ToHashSet();
        if (remove != null && confirmed.Count > 0)
        {
            Dictionary<long, string> failures;
            try { failures = (await remove(confirmed)).Failures.ToDictionary(f => f.SequenceNumber, f => f.Error); }
            catch (Exception ex) { failures = confirmed.ToDictionary(n => n, _ => ex.Message); }
            for (int i = 0; i < outcomes.Length; i++)
            {
                if (outcomes[i].Send != ReplaySend.Acknowledged) continue;
                outcomes[i] = failures.TryGetValue(outcomes[i].SequenceNumber, out var error)
                    ? outcomes[i] with { Removal = ReplayRemoval.Unconfirmed, RemovalError = error }
                    : outcomes[i] with { Removal = ReplayRemoval.Confirmed };
            }
        }
        return outcomes;
    }

    private static ServiceBusMessage Outgoing(ReplayMessage request)
    {
        var original = request.Original;
        var message = new ServiceBusMessage(request.ModifiedBody ?? original.Body)
        {
            MessageId = original.MessageId, ContentType = original.ContentType, Subject = original.Subject,
            CorrelationId = original.CorrelationId, SessionId = original.SessionId, TimeToLive = original.TimeToLive
        };
        foreach (var prop in original.ApplicationProperties)
            message.ApplicationProperties[prop.Key] = prop.Value;
        message.ApplicationProperties["OriginalDlqSequenceNumber"] = original.SequenceNumber;
        return message;
    }
}
