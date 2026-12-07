using AsbExplorer.Models;

namespace AsbExplorer.Tests.Models;

public class BrokerAddressTests
{
    [Theory]
    [InlineData(TreeNodeType.Queue, null, false, "orders", "orders")]
    [InlineData(TreeNodeType.QueueDeadLetter, null, true, "orders (DLQ)", "orders")]
    [InlineData(TreeNodeType.TopicSubscription, "events", false, "events/orders", "events/subscriptions/orders")]
    [InlineData(TreeNodeType.TopicSubscriptionDeadLetter, "events", true, "events/orders (DLQ)", "events/subscriptions/orders")]
    public void DirectAndFavoriteResolveToTheSameBrokerSource(TreeNodeType type, string? topic,
        bool deadLetter, string label, string settingsKey)
    {
        var direct = new TreeNodeModel("direct", "tree label", type, "prod", "orders", topic);
        var favorite = direct with { Id = "favorite", DisplayName = "starred", NodeType = TreeNodeType.Favorite, SourceEntityType = type };

        var address = BrokerAddress.Resolve(direct);
        Assert.NotNull(address);
        Assert.Equal(address, BrokerAddress.Resolve(favorite));
        Assert.Equal("prod", address.ConnectionName);
        Assert.Equal("orders", address.EntityPath);
        Assert.Equal(topic, address.TopicName);
        Assert.Equal(deadLetter, address.IsDeadLetter);
        Assert.Equal(label, address.DisplayName);
        Assert.Equal(settingsKey, address.ColumnSettingsPath);
    }

    [Theory]
    [InlineData(null, "prod", "orders", null)]
    [InlineData(TreeNodeType.Topic, "prod", "orders", null)]
    [InlineData(TreeNodeType.TopicSubscriptionDeadLetter, "prod", "orders", null)]
    [InlineData(TreeNodeType.TopicSubscriptionDeadLetter, "prod", "orders", " ")]
    [InlineData(TreeNodeType.QueueDeadLetter, "prod", "orders", "events")]
    [InlineData(TreeNodeType.QueueDeadLetter, "prod", "", null)]
    [InlineData(TreeNodeType.QueueDeadLetter, null, "orders", null)]
    public void IncompleteOrConflictingFavoriteHasNoBrokerAddress(TreeNodeType? source, string? connection,
        string? entity, string? topic)
    {
        var favorite = new TreeNodeModel("fav", "orders (DLQ)", TreeNodeType.Favorite,
            connection, entity, topic, SourceEntityType: source);
        Assert.Null(BrokerAddress.Resolve(favorite));
    }
}
