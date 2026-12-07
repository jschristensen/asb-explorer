using System.Text;
using AsbExplorer.Models;

namespace AsbExplorer.Helpers;

public static class ReplayPresentation
{
    public static string Confirmation(BrokerAddress source, int count)
    {
        var destination = source.TopicName is null ? $"{source.ConnectionName} / queue {source.EntityPath}"
            : $"{source.ConnectionName} / topic {source.TopicName}";
        var entity = source.TopicName is null ? destination : $"{destination} / subscription {source.EntityPath}";
        var fanout = source.TopicName is null ? "" : "Publishing to the topic means other matching subscriptions may receive the copy.\n";
        return $"Replay {count} message(s)?\nSource: {entity} / DLQ\nPublish to: {destination}\n\n" + fanout
            + "Duplicate detection may suppress a copy with the preserved MessageId.\n\n"
            + "Publish + keep leaves the originals in the DLQ. Publish + remove requests removal only after send acknowledgement.";
    }

    public static string Results(IReadOnlyList<ReplayOutcome> outcomes, bool remove)
    {
        var text = new StringBuilder();
        text.AppendLine($"Sends acknowledged: {outcomes.Count(o => o.Send == ReplaySend.Acknowledged)} of {outcomes.Count} (not proof of delivery).");
        text.AppendLine(remove ? $"Removals confirmed: {outcomes.Count(o => o.Removal == ReplayRemoval.Confirmed)} of {outcomes.Count} requested."
            : "Removal not requested.");
        if (outcomes.Any(o => o.Removal == ReplayRemoval.Unconfirmed))
            text.AppendLine("Do not resend acknowledged messages. Refresh the DLQ and investigate removal separately.");
        if (outcomes.Any(o => o.Send == ReplaySend.Unknown))
            text.AppendLine("An unknown send may have been accepted. Investigate before retrying.");
        text.AppendLine();
        foreach (var outcome in outcomes)
        {
            var send = outcome.Send == ReplaySend.NotAttempted ? "not attempted" : outcome.Send.ToString().ToLowerInvariant();
            var removal = !remove ? "not requested" : outcome.Removal == ReplayRemoval.NotAttempted
                ? "not attempted" : outcome.Removal.ToString().ToLowerInvariant();
            text.AppendLine($"Seq {outcome.SequenceNumber}: send {send}{Reason(outcome.SendError)}; removal {removal}{Reason(outcome.RemovalError)}");
        }
        return text.ToString();
    }

    private static string Reason(string? error) => string.IsNullOrEmpty(error) ? "" : $" ({error})";
}
