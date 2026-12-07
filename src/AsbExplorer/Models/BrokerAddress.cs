namespace AsbExplorer.Models;

public sealed record BrokerAddress(string ConnectionName, string EntityPath, string? TopicName, bool IsDeadLetter)
{
    public string DisplayName => (TopicName is null ? EntityPath : $"{TopicName}/{EntityPath}")
        + (IsDeadLetter ? " (DLQ)" : "");

    public string ColumnSettingsPath => TopicName is null ? EntityPath : $"{TopicName}/subscriptions/{EntityPath}";

    public static BrokerAddress? Resolve(TreeNodeModel node)
    {
        if (string.IsNullOrWhiteSpace(node.ConnectionName) || string.IsNullOrWhiteSpace(node.EntityPath))
        {
            return null;
        }

        var type = node.NodeType == TreeNodeType.Favorite ? node.SourceEntityType : node.NodeType;
        return type switch
        {
            TreeNodeType.Queue or TreeNodeType.QueueDeadLetter when node.ParentEntityPath is null =>
                new(node.ConnectionName, node.EntityPath, null, type == TreeNodeType.QueueDeadLetter),
            TreeNodeType.TopicSubscription or TreeNodeType.TopicSubscriptionDeadLetter when !string.IsNullOrWhiteSpace(node.ParentEntityPath) =>
                new(node.ConnectionName, node.EntityPath, node.ParentEntityPath, type == TreeNodeType.TopicSubscriptionDeadLetter),
            _ => null
        };
    }
}
