namespace AsbExplorer.Models;

public record Favorite(
    string ConnectionName,
    string EntityPath,
    TreeNodeType EntityType,
    string? ParentEntityPath = null
)
{
    public TreeNodeModel ToTreeNode() => new(
        Id: $"fav:{EntityType}/{Uri.EscapeDataString(ConnectionName ?? "")}/{Uri.EscapeDataString(ParentEntityPath ?? "")}/{Uri.EscapeDataString(EntityPath ?? "")}",
        DisplayName: DisplayName, NodeType: TreeNodeType.Favorite, ConnectionName: ConnectionName,
        EntityPath: EntityPath, ParentEntityPath: ParentEntityPath, SourceEntityType: EntityType);

    public bool IsDlq => EntityType is TreeNodeType.QueueDeadLetter or TreeNodeType.TopicSubscriptionDeadLetter;

    public string DisplayName
    {
        get
        {
            var baseName = ParentEntityPath is null
                ? $"{ConnectionName}/{EntityPath}"
                : $"{ConnectionName}/{ParentEntityPath}/{EntityPath}";

            return IsDlq ? $"{baseName}/DLQ" : baseName;
        }
    }
}
