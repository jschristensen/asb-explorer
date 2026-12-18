using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using AsbExplorer.Models;
using AsbExplorer.Services;

namespace AsbExplorer;

/// <summary>Runs read-only commands without starting the terminal UI.</summary>
public static class CommandLine
{
    /// <summary>
    /// Runs one command. Pass the arguments after the executable name and use clients
    /// backed by the same profile store. The caller owns the clients and writers.
    /// </summary>
    /// <remarks>
    /// Data commands write one JSON object per line to <paramref name="output"/>.
    /// An empty result writes nothing. Keep <paramref name="error"/> separate from the data.
    /// If the command fails, earlier lines may be valid but the result is incomplete.
    /// </remarks>
    /// <returns>0 on success, 1 for a profile or Service Bus failure, or 2 for invalid arguments.</returns>
    public static async Task<int> RunAsync(string[] args, ConnectionStore profiles, ConnectionClients clients,
        TextWriter output, TextWriter error)
    {
        if (args is ["--help"])
        {
            await output.WriteLineAsync("""
                Usage: asb-explorer --help
                       asb-explorer connections list
                       asb-explorer dlq list --connection NAME
                       asb-explorer dlq peek --connection NAME (--queue QUEUE | --topic TOPIC --subscription SUB)
                           [--limit N] [--from-sequence N] [--include-body]
                """);
            return 0;
        }

        var peek = args is ["dlq", "peek", ..] ? PeekOptions.ParseOrNull(args) : null;
        var connection = args is ["dlq", "list", "--connection", var name] ? name : peek?.Connection;
        if (args is not ["connections", "list"] && (string.IsNullOrWhiteSpace(connection)
            || connection.StartsWith("--", StringComparison.Ordinal)
            || connection.Contains("Endpoint=", StringComparison.OrdinalIgnoreCase)))
        {
            await error.WriteLineAsync("Invalid command or arguments. See asb-explorer --help.");
            return 2;
        }

        try
        {
            await profiles.LoadAsync();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            await error.WriteLineAsync("Cannot load connection profiles. Check the file format and permissions.");
            return 1;
        }

        if (connection != null)
        {
            var selected = profiles.GetByName(connection);
            if (selected is null)
            {
                await error.WriteLineAsync("Unknown connection profile.");
                return 1;
            }

            try
            {
                if (peek != null)
                {
                    var address = new BrokerAddress(selected.Name, peek.EntityName, peek.TopicName, IsDeadLetter: true);
                    var messages = await new MessagePeekService(clients)
                        .PeekMessagesAsync(address, peek.Limit, peek.FromSequenceNumber);
                    foreach (var message in messages)
                        await output.WriteLineAsync(PeekJson.Serialize(address, message, peek.IncludeBody));
                    return 0;
                }

                var service = new ServiceBusConnectionService(profiles, clients);
                await foreach (var (address, count) in service.GetDeadLetterCountsAsync(selected.Name))
                {
                    var row = address.TopicName is null
                        ? new DlqRow(selected.Name, address.EntityPath, null, null, count)
                        : new DlqRow(selected.Name, null, address.TopicName, address.EntityPath, count);
                    await output.WriteLineAsync(JsonSerializer.Serialize(row, CommandJsonContext.Default.DlqRow));
                }
            }
            catch (Exception)
            {
                await error.WriteLineAsync(peek != null
                    ? "Cannot peek DLQ. Check the connection profile, target and listen access."
                    : "Cannot list DLQs. Check the connection profile and administration access.");
                return 1;
            }
            return 0;
        }

        foreach (var profile in profiles.Connections)
        {
            var line = JsonSerializer.Serialize(new ConnectionRow(profile.Name), CommandJsonContext.Default.ConnectionRow);
            await output.WriteLineAsync(line);
        }
        return 0;
    }
}

internal record PeekOptions(string Connection, string EntityName, string? TopicName, int Limit, long? FromSequenceNumber, bool IncludeBody)
{
    public static PeekOptions? ParseOrNull(string[] args)
    {
        string? connection = null, queue = null, topic = null, subscription = null;
        int limit = 50;
        long? from = null;
        var seen = new HashSet<string>();
        for (int i = 2; i < args.Length; i++)
        {
            var option = args[i];
            if (!seen.Add(option)) return null;
            if (option == "--include-body") continue;
            if (++i == args.Length) return null;
            var value = args[i];
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal)
                || value.Contains("Endpoint=", StringComparison.OrdinalIgnoreCase)) return null;
            switch (option)
            {
                case "--connection": connection = value; break;
                case "--queue": queue = value; break;
                case "--topic": topic = value; break;
                case "--subscription": subscription = value; break;
                case "--limit":
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit < 1)
                        return null;
                    break;
                case "--from-sequence":
                    if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long sequence))
                        return null;
                    from = sequence;
                    break;
                default: return null;
            }
        }

        if (connection is null) return null;
        var includeBody = seen.Contains("--include-body");
        return (queue, topic, subscription) switch
        {
            (not null, null, null) => new(connection, queue, null, limit, from, includeBody),
            (null, not null, not null) => new(connection, subscription, topic, limit, from, includeBody),
            _ => null
        };
    }
}

internal record ConnectionRow(string Name);

internal record DlqRow(string Connection, string? Queue, string? Topic, string? Subscription, long DeadLetterMessageCount);

[JsonSerializable(typeof(ConnectionRow))]
[JsonSerializable(typeof(DlqRow))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class CommandJsonContext : JsonSerializerContext
{
}
