using System.Text.Json;
using System.Text.Json.Serialization;

namespace AsbExplorer.Services;

public record ServiceBusConnection(string Name, [property: JsonPropertyName("ConnectionString")] string ProfileInput)
{
    private const string ReferencePrefix = "env:";
    private bool IsReference => ProfileInput.StartsWith(ReferencePrefix, StringComparison.Ordinal);

    [JsonIgnore]
    public string ConnectionString
    {
        get
        {
            if (!IsReference) return ProfileInput;
            if (!IsValidInput(ProfileInput)) throw new InvalidOperationException("Invalid environment variable reference. Use env:VARIABLE_NAME.");
            var name = ProfileInput[ReferencePrefix.Length..];
            var value = Environment.GetEnvironmentVariable(name);
            return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidOperationException(
                $"Set environment variable '{name}' to the Service Bus connection string before connecting.");
        }
    }

    public static bool IsValidInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return false;
        if (!input.StartsWith(ReferencePrefix, StringComparison.Ordinal)) return true;
        var name = input[ReferencePrefix.Length..];
        return name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    public override string ToString() => Name;

    [JsonIgnore]
    public string? NamespaceName
    {
        get
        {
            // Connection string format: Endpoint=sb://namespace.servicebus.windows.net/;SharedAccessKeyName=...
            if (IsReference) return null;
            var endpoint = ProfileInput
                .Split(';')
                .FirstOrDefault(p => p.StartsWith("Endpoint=", StringComparison.OrdinalIgnoreCase));

            if (endpoint is null) return null;

            var uri = endpoint.Replace("Endpoint=", "", StringComparison.OrdinalIgnoreCase);
            if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            {
                return parsed.Host.Split('.')[0];
            }
            return null;
        }
    }
}

public class ConnectionStore
{
    private readonly string _filePath;
    private volatile List<ServiceBusConnection> _connections = [];
    private readonly SemaphoreSlim _fileGate = new(1);
    private bool _canSave;

    public ConnectionStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".config", "asb-explorer", "connections.json")) { }

    public ConnectionStore(string filePath) => _filePath = Path.GetFullPath(filePath);

    public IReadOnlyList<ServiceBusConnection> Connections => _connections.AsReadOnly();

    public async Task LoadAsync()
    {
        await _fileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _canSave = false;
            var json = await File.ReadAllTextAsync(_filePath).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.ListServiceBusConnection);
            if (loaded is null || loaded.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name) || !ServiceBusConnection.IsValidInput(c.ProfileInput)))
                throw new JsonException();
            _connections = loaded;
            _canSave = true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _connections = [];
            _canSave = true;
        }
        catch (JsonException)
        {
            throw new InvalidDataException($"Invalid connection profiles in '{_filePath}'. Back up and repair the file before restarting.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Cannot read connection profiles from '{_filePath}'. Check the file and its permissions.", ex);
        }
        finally { _fileGate.Release(); }
    }

    public Task AddAsync(ServiceBusConnection connection) => SaveAsync(connection.Name, connection);
    public Task ReplaceAsync(string originalName, ServiceBusConnection replacement) => SaveAsync(originalName, replacement, requireExisting: true);
    public Task RemoveAsync(string name) => SaveAsync(name, null);

    public ServiceBusConnection? GetByName(string name)
    {
        return _connections.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private async Task SaveAsync(string name, ServiceBusConnection? replacement, bool requireExisting = false)
    {
        await _fileGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_canSave) throw new InvalidOperationException($"Load '{_filePath}' successfully before saving profiles.");
            var updated = _connections.Where(c => !c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (requireExisting && updated.Count == _connections.Count)
                throw new InvalidOperationException($"Connection profile '{name}' no longer exists.");
            if (replacement is not null)
            {
                if (string.IsNullOrWhiteSpace(replacement.Name) || !ServiceBusConnection.IsValidInput(replacement.ProfileInput))
                    throw new ArgumentException("Enter a profile name and a connection string or valid environment reference.");
                if (updated.Any(c => c.Name.Equals(replacement.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"A connection profile named '{replacement.Name}' already exists.");
                // Each published profile instance identifies one revision, even when re-adding the same input.
                updated.Add(replacement with { });
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = $"{_filePath}.{Guid.NewGuid():N}.tmp";
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                await using (var stream = new FileStream(temp, options))
                    await JsonSerializer.SerializeAsync(stream, updated, AppJsonContext.Default.ListServiceBusConnection).ConfigureAwait(false);
                File.Move(temp, _filePath, overwrite: true);
                _connections = updated;
            }
            finally { File.Delete(temp); }
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException($"Cannot save connection profiles to '{_filePath}'. Check the file and its permissions.", ex);
        }
        finally { _fileGate.Release(); }
    }
}
