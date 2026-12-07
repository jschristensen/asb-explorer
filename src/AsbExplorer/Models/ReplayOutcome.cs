namespace AsbExplorer.Models;

public sealed record ReplayMessage(PeekedMessage Original, BinaryData? ModifiedBody = null);

public enum ReplaySend { NotAttempted, Acknowledged, Failed, Unknown }
public enum ReplayRemoval { NotAttempted, Confirmed, Unconfirmed }

public sealed record ReplayOutcome(long SequenceNumber, ReplaySend Send = ReplaySend.NotAttempted,
    string? SendError = null, ReplayRemoval Removal = ReplayRemoval.NotAttempted, string? RemovalError = null);
