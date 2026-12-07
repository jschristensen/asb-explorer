namespace AsbExplorer.Models;

public sealed record ExportSnapshot(
    BrokerAddress Source,
    IReadOnlyList<PeekedMessage> Loaded,
    IReadOnlyList<PeekedMessage> Selected);
