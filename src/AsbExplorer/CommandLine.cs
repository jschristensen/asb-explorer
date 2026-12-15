using System.Text.Json;
using System.Text.Json.Serialization;
using AsbExplorer.Services;

namespace AsbExplorer;

public static class CommandLine
{
    public static async Task<int> RunAsync(string[] args, ConnectionStore profiles, TextWriter output, TextWriter error)
    {
        if (args is ["--help"])
        {
            await output.WriteLineAsync("Usage: asb-explorer [--help | connections list]");
            return 0;
        }

        if (args is not ["connections", "list"])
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

        foreach (var profile in profiles.Connections)
        {
            var line = JsonSerializer.Serialize(new ConnectionRow(profile.Name), CommandJsonContext.Default.ConnectionRow);
            await output.WriteLineAsync(line);
        }
        return 0;
    }
}

internal record ConnectionRow(string Name);

[JsonSerializable(typeof(ConnectionRow))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal partial class CommandJsonContext : JsonSerializerContext
{
}
