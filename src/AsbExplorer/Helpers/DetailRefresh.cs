using AsbExplorer.Models;

namespace AsbExplorer.Helpers;

public static class DetailRefresh
{
    public static (bool Properties, bool Body) Changes(PeekedMessage? previous, PeekedMessage next)
    {
        if (previous is null || previous.SequenceNumber != next.SequenceNumber || previous.MessageId != next.MessageId ||
            previous.ConnectionGeneration != next.ConnectionGeneration) return (true, true);

        // SDK peeks recreate BinaryData and property dictionaries even when their contents are unchanged.
        var body = previous.ContentType != next.ContentType || !previous.Body.ToMemory().Span.SequenceEqual(next.Body.ToMemory().Span);
        var properties = previous.BodySizeBytes != next.BodySizeBytes ||
            (previous with { Body = next.Body, ApplicationProperties = next.ApplicationProperties }) != next ||
            previous.ApplicationProperties.Count != next.ApplicationProperties.Count ||
            previous.ApplicationProperties.Any(p => !next.ApplicationProperties.TryGetValue(p.Key, out var value) ||
                !string.Equals(p.Value?.ToString(), value?.ToString(), StringComparison.Ordinal));
        return (properties, body);
    }
}
