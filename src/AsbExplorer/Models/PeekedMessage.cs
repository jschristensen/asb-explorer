namespace AsbExplorer.Models;

public record PeekedMessage(
    string MessageId,
    long SequenceNumber,
    DateTimeOffset EnqueuedTime,
    string? Subject,
    int DeliveryCount,
    string? ContentType,
    string? CorrelationId,
    string? SessionId,
    TimeSpan TimeToLive,
    DateTimeOffset? ScheduledEnqueueTime,
    IReadOnlyDictionary<string, object> ApplicationProperties,
    BinaryData Body
)
{
    /// <summary>The reason given when the message was dead-lettered, or null if none was supplied.</summary>
    public string? DeadLetterReason { get; init; }
    /// <summary>Optional failure details. These can contain sensitive data even when the body is omitted.</summary>
    public string? DeadLetterErrorDescription { get; init; }
    public Guid ConnectionGeneration { get; init; }
    public long BodySizeBytes => Body.ToMemory().Length;
}
