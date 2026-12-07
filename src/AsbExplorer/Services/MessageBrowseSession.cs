using AsbExplorer.Models;

namespace AsbExplorer.Services;

// Driven on the UI context: only the current generation may publish rows, counts or errors.
public sealed class MessageBrowseSession(
    Func<BrokerAddress, int, Task<IReadOnlyList<PeekedMessage>>> peek,
    Func<BrokerAddress, Task<long>> count)
{
    private long _generation;
    private BrokerAddress? _source;
    private IReadOnlyList<PeekedMessage> _loaded = [];
    private HashSet<PeekedMessage> _rows = new(ReferenceEqualityComparer.Instance);
    public bool IsLoading { get; private set; }
    public event Action<IReadOnlyList<PeekedMessage>>? RowsLoaded;
    public event Action<long?>? CountChanged;

    public async Task LoadAsync(BrokerAddress? source, int limit)
    {
        var generation = ++_generation;
        _source = source;
        _loaded = [];
        _rows.Clear();
        CountChanged?.Invoke(null);
        IsLoading = source is not null;
        if (source is null) return;

        try
        {
            var rows = await peek(source, limit);
            if (generation != _generation) return;
            _rows = new(rows, ReferenceEqualityComparer.Instance);
            _loaded = Array.AsReadOnly(rows.ToArray());
            RowsLoaded?.Invoke(_loaded);

            long? total;
            try { total = await count(source); }
            catch { total = null; } // Administration permission is optional for browsing.
            if (generation == _generation) CountChanged?.Invoke(total >= 0 ? total : null);
        }
        catch when (generation != _generation) { } // Errors for a departed entity are irrelevant.
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    public ExportSnapshot? CaptureExport(IReadOnlyList<PeekedMessage> selected) =>
        _source is not null && _loaded.Count > 0 && selected.All(_rows.Contains)
            ? new ExportSnapshot(_source, _loaded, selected.ToArray()) : null;

    public BrowseSelection? Capture(IReadOnlyList<PeekedMessage> selected) =>
        _source is { IsDeadLetter: true } && selected.Count > 0 && selected.All(_rows.Contains)
            ? new BrowseSelection(_source, selected.ToArray()) : null;
}

public sealed record BrowseSelection(BrokerAddress Source, IReadOnlyList<PeekedMessage> Messages)
{
    public Task<BulkRequeueResult> DeleteAsync(IMessageRequeueService service, Action<int, int>? progress) =>
        service.DeleteMessagesAsync(Source.ConnectionName, Source.EntityPath, Source.TopicName, Messages, progress);

    public Task<IReadOnlyList<ReplayOutcome>> ReplayAsync(IMessageRequeueService service, bool remove,
        BinaryData? editedBody = null) => service.ReplayAsync(Source, editedBody is null
            ? Messages.Select(message => new ReplayMessage(message)).ToArray()
            : [new ReplayMessage(Messages.Single(), editedBody)], remove);
}
