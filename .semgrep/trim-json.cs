using System.Collections.Generic;

using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

class TrimJsonExamples
{
    async Task StoreAsync(AppSettings settings, string json, Stream stream, List<ServiceBusConnection> updated)
    {
        // ruleid: trim-json
        JsonSerializer.Serialize(settings);
        // ruleid: trim-json
        System.Text.Json.JsonSerializer.Serialize(settings);
        // ruleid: trim-json
        JsonSerializer.Deserialize<AppSettings>(json);
        // ruleid: trim-json
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);

        // ruleid: trim-json
        global::System.Text.Json.JsonSerializer.Serialize(settings);
        // ruleid: trim-json
        global::System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);

        // ok: trim-json
        JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
        // ok: trim-json
        JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
        // ok: trim-json
        JsonSerializer.Deserialize(json, AppJsonContext.Default.ListServiceBusConnection);
        // ok: trim-json
        await JsonSerializer.SerializeAsync(stream, updated, AppJsonContext.Default.ListServiceBusConnection);
    }
}
