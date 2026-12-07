using AsbExplorer.Services;
using Azure.Messaging.ServiceBus;

namespace AsbExplorer.Tests.Services;

public sealed class ConnectionClientsTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    public void Dispose() => _dir.Delete(true);

    private sealed class Client(string credential) : ServiceBusClient
    {
        public string Credential { get; } = credential;
        public int Disposals { get; private set; }
        public override ValueTask DisposeAsync() { Disposals++; return default; }
    }

    [Fact]
    public async Task Overlapping_connections_keep_distinct_clients_until_shutdown()
    {
        var profiles = new ConnectionStore(Path.Combine(_dir.FullName, "profiles.json"));
        await profiles.LoadAsync();
        await profiles.AddAsync(new("A", "first"));
        await profiles.AddAsync(new("B", "second"));
        var clients = new ConnectionClients(profiles, key => new Client(key), _ => throw new NotSupportedException());
        Client a, b;
        await using (var first = await clients.AcquireAsync("A"))
        await using (var second = await clients.AcquireAsync("B"))
        await using (var again = await clients.AcquireAsync("a"))
        {
            a = Assert.IsType<Client>(first!.Messaging);
            b = Assert.IsType<Client>(second!.Messaging);
            Assert.Same(a, again!.Messaging);
            Assert.Equal("first", a.Credential);
            Assert.Equal("second", b.Credential);
            Assert.Equal(0, a.Disposals);
        }
        await clients.DisposeAsync();
        Assert.Equal(1, a.Disposals);
        Assert.Equal(1, b.Disposals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rotation_replaces_credentials_without_interrupting_a_lease(bool environment)
    {
        var profiles = new ConnectionStore(Path.Combine(_dir.FullName, "profiles.json"));
        await profiles.LoadAsync();
        var variable = $"ASB_TEST_{Guid.NewGuid():N}";
        try
        {
            Environment.SetEnvironmentVariable(variable, "old");
            await profiles.AddAsync(new("A", environment ? $"env:{variable}" : "old"));
            await using var clients = new ConnectionClients(profiles, key => new Client(key), _ => throw new NotSupportedException());
            await using var first = await clients.AcquireAsync("A");
            var old = Assert.IsType<Client>(first!.Messaging);
            if (environment) Environment.SetEnvironmentVariable(variable, "new");
            else await profiles.AddAsync(new("A", "new"));
            await using var next = await clients.AcquireAsync("A");
            Assert.Equal("new", Assert.IsType<Client>(next!.Messaging).Credential);
            Assert.Equal(0, old.Disposals);
            await first.DisposeAsync();
            Assert.Equal(1, old.Disposals);
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public async Task Removing_and_restoring_the_same_profile_without_an_intervening_lease_retires_its_generation()
    {
        var profiles = new ConnectionStore(Path.Combine(_dir.FullName, "profiles.json"));
        await profiles.LoadAsync();
        var profile = new ServiceBusConnection("A", "offline");
        await profiles.AddAsync(profile);
        await using var pool = new ConnectionClients(profiles);
        await using var before = await pool.AcquireAsync("A");
        await profiles.RemoveAsync("A");
        await profiles.AddAsync(profile);
        await using var after = await pool.AcquireAsync("A");
        Assert.NotEqual(before!.GenerationId, after!.GenerationId);
    }

    [Fact]
    public async Task Broker_consumers_do_not_open_clients_for_a_removed_profile()
    {
        var profiles = new ConnectionStore(Path.Combine(_dir.FullName, "profiles.json"));
        await profiles.LoadAsync();
        await profiles.AddAsync(new("A", "credential"));
        await using var clients = new ConnectionClients(profiles, key => new Client(key), _ => throw new NotSupportedException());
        await using var original = await clients.AcquireAsync("A");
        var peek = new MessagePeekService(clients);
        var admin = new ServiceBusConnectionService(profiles, clients);
        await profiles.RemoveAsync("A");
        Assert.Empty(await peek.PeekMessagesAsync(new("A", "queue", null, false)));
        Assert.Equal(-1, await admin.GetQueueMessageCountAsync("A", "queue"));
    }
}
