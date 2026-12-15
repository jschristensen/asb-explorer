using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using AsbExplorer.Models;

namespace AsbExplorer;

internal static class PeekJson
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Serialize(BrokerAddress address, PeekedMessage message, bool includeBody)
    {
        var row = new JsonObject { ["connection"] = address.ConnectionName };
        if (address.TopicName is null)
            row["queue"] = address.EntityPath;
        else
        {
            row["topic"] = address.TopicName;
            row["subscription"] = address.EntityPath;
        }

        row["messageId"] = message.MessageId;
        row["sequenceNumber"] = message.SequenceNumber.ToString(CultureInfo.InvariantCulture);
        row["enqueuedTime"] = message.EnqueuedTime;
        row["subject"] = message.Subject;
        row["deliveryCount"] = message.DeliveryCount;
        row["contentType"] = message.ContentType;
        row["correlationId"] = message.CorrelationId;
        row["sessionId"] = message.SessionId;
        row["deadLetterReason"] = message.DeadLetterReason;
        row["deadLetterErrorDescription"] = message.DeadLetterErrorDescription;
        var properties = new JsonObject();
        foreach (var (key, value) in message.ApplicationProperties)
            properties[key] = PropertyValue(value);
        row["applicationProperties"] = properties;
        if (includeBody)
        {
            var bytes = message.Body.ToMemory().Span;
            try
            {
                row["body"] = StrictUtf8.GetString(bytes);
                row["bodyEncoding"] = "utf8";
            }
            catch (DecoderFallbackException)
            {
                row["body"] = Convert.ToBase64String(bytes);
                row["bodyEncoding"] = "base64";
            }
        }
        return row.ToJsonString();
    }

    // Map SDK scalar values explicitly; trimmed builds cannot reflect over object values.
    private static JsonNode? PropertyValue(object? value) => value switch
    {
        null => null,
        byte[] bytes => Convert.ToBase64String(bytes),
        ArraySegment<byte> bytes => Convert.ToBase64String(bytes.AsSpan()),
        BinaryData data => Convert.ToBase64String(data.ToMemory().Span),
        bool b => b,
        byte or sbyte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        ulong n => n,
        decimal n => n,
        float n when float.IsFinite(n) => n,
        double n when double.IsFinite(n) => n,
        DateTime time => time,
        DateTimeOffset time => time,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };
}
