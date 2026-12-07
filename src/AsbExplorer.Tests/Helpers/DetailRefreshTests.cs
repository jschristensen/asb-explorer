using AsbExplorer.Helpers;
using AsbExplorer.Models;

namespace AsbExplorer.Tests.Helpers;

public class DetailRefreshTests
{
    private static PeekedMessage Peek() => new("id", 42, default, null, 1, "text/plain", null, null,
        default, null, new Dictionary<string, object> { ["owner"] = "ops" }, BinaryData.FromString("unchanged"));

    [Fact]
    public void RepeekedMessageDoesNotReplaceEitherTab()
    {
        Assert.Equal((false, false), DetailRefresh.Changes(Peek(), Peek()));
    }

    [Fact]
    public void MetadataOnlyChangePreservesBodyViewport()
    {
        Assert.Equal((true, false), DetailRefresh.Changes(Peek(), Peek() with { DeliveryCount = 2 }));
    }

    [Fact]
    public void NewSelectionOrChangedBodyReplacesBody()
    {
        Assert.Equal((true, true), DetailRefresh.Changes(Peek(), Peek() with { SequenceNumber = 43 }));
        Assert.True(DetailRefresh.Changes(Peek(), Peek() with { Body = BinaryData.FromString("different") }).Body);
    }
}
