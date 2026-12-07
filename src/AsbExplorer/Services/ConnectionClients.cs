using AsbExplorer.Models;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;

namespace AsbExplorer.Services;

// One cache reference plus one reference per operation. SDK senders/receivers
// must be closed before their operation releases its lease.
public sealed class ConnectionClients : IAsyncDisposable
{
    private readonly ConnectionStore _profiles;
    private readonly Func<string, ServiceBusClient> _messaging;
    private readonly Func<string, ServiceBusAdministrationClient> _administration;
    private readonly Dictionary<string, Generation> _current = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private bool _closed;

    public ConnectionClients(ConnectionStore profiles) : this(profiles, key => new(key), key => new(key)) { }

    public ConnectionClients(ConnectionStore profiles, Func<string, ServiceBusClient> messaging,
        Func<string, ServiceBusAdministrationClient> administration)
        => (_profiles, _messaging, _administration) = (profiles, messaging, administration);

    public ValueTask<Lease?> AcquireAsync(string name) => AcquireAsync(name, expectedGeneration: null);

    internal ValueTask<Lease?> AcquireForRowsAsync(string name, IEnumerable<PeekedMessage> rows)
    {
        using var items = rows.GetEnumerator();
        if (!items.MoveNext()) return default;
        var expected = items.Current.ConnectionGeneration;
        while (items.MoveNext())
            if (items.Current.ConnectionGeneration != expected) return default;
        return AcquireAsync(name, expected);
    }

    private async ValueTask<Lease?> AcquireAsync(string name, Guid? expectedGeneration)
    {
        Generation? retired = null;
        Lease? lease = null;
        InvalidOperationException? unresolved = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var profile = _profiles.GetByName(name);
            string? key = null;
            try { key = profile?.ConnectionString; }
            catch (InvalidOperationException ex) { unresolved = ex; }
            _current.TryGetValue(name, out var current);
            if (current != null && !current.Matches(profile, key))
            {
                _current.Remove(name);
                retired = current;
                current = null;
            }
            if (key != null)
            {
                current ??= _current[name] = new(profile!, key, _messaging, _administration);
                if (expectedGeneration == null || current.Id == expectedGeneration)
                    lease = new Lease(current);
            }
        }
        try
        {
            if (retired != null) await retired.ReleaseAsync().ConfigureAwait(false);
            if (unresolved != null && expectedGeneration == null) throw unresolved;
            return lease;
        }
        catch when (expectedGeneration != null && lease == null)
        {
            // Retiring the old client failed, but the captured generation is still stale.
            return null;
        }
        catch
        {
            if (lease != null) await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Generation[] entries;
        lock (_gate)
        {
            _closed = true;
            entries = _current.Values.ToArray();
            _current.Clear();
        }
        await Task.WhenAll(entries.Select(e => e.ReleaseAsync().AsTask())).ConfigureAwait(false);
    }

    internal sealed class Generation(ServiceBusConnection profile, string key, Func<string, ServiceBusClient> messaging,
        Func<string, ServiceBusAdministrationClient> administration)
    {
        internal readonly Lazy<ServiceBusClient> Messaging = new(() => messaging(key));
        internal readonly Lazy<ServiceBusAdministrationClient> Administration = new(() => administration(key));
        internal Guid Id { get; } = Guid.NewGuid();
        internal bool Matches(ServiceBusConnection? current, string? resolved) => ReferenceEquals(current, profile) && key == resolved;
        private int _references = 1;
        internal void Retain() => Interlocked.Increment(ref _references);
        internal ValueTask ReleaseAsync() => Interlocked.Decrement(ref _references) == 0 && Messaging.IsValueCreated
            ? Messaging.Value.DisposeAsync() : default;
    }

    public sealed class Lease : IAsyncDisposable
    {
        private Generation? _entry;
        internal Lease(Generation entry) { entry.Retain(); _entry = entry; }
        public Guid GenerationId => Entry.Id;
        public ServiceBusClient Messaging => Entry.Messaging.Value;
        public ServiceBusAdministrationClient Administration => Entry.Administration.Value;
        private Generation Entry => _entry ?? throw new ObjectDisposedException(nameof(Lease));
        public ValueTask DisposeAsync() => Interlocked.Exchange(ref _entry, null)?.ReleaseAsync() ?? default;
    }
}
