using System.Text.Json;
using System.Text.Json.Serialization;
using AsbExplorer.Services;

namespace AsbExplorer;

public static class CommandLine
{
    public static async Task<int> RunAsync(string[] args, ConnectionStore profiles, ConnectionClients clients,
        TextWriter output, TextWriter error)
    {
        if (args is ["--help"])
        {
            await output.WriteLineAsync("Usage: asb-explorer [--help | connections list | dlq list --connection NAME]");
            return 0;
        }

        var connection = args is ["dlq", "list", "--connection", var name] ? name : null;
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
                await error.WriteLineAsync("Cannot list DLQs. Check the connection profile and administration access.");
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

internal record ConnectionRow(string Name);

internal record DlqRow(string Connection, string? Queue, string? Topic, string? Subscription, long DeadLetterMessageCount);

[JsonSerializable(typeof(ConnectionRow))]
[JsonSerializable(typeof(DlqRow))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal partial class CommandJsonContext : JsonSerializerContext
{
}
