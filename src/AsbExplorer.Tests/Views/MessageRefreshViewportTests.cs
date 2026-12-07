using AsbExplorer.Models;
using AsbExplorer.Services;
using AsbExplorer.Views;
using Terminal.Gui;

namespace AsbExplorer.Tests.Views;

public class MessageRefreshViewportTests
{
    [Fact]
    public void RefreshingMessagesKeepsScrolledBodyVisible()
    {
        var settings = new SettingsStore(Path.GetTempPath());
        using var top = new Toplevel { Width = 80, Height = 25 };
        var list = new MessageListView(settings, new(), new()) { Width = Dim.Fill(), Height = 8 };
        var details = new MessageDetailView(new(), settings) { Y = 8, Width = Dim.Fill(), Height = Dim.Fill() };
        top.Add(list, details);
        top.BeginInit();
        top.EndInit();

        void Refresh()
        {
            list.SetMessages([Peek()]);
            details.SetMessage(list.HighlightedMessage!);
        }

        Refresh();
        top.Layout();
        var tabs = details.Subviews.OfType<TabView>().Single();
        var body = tabs.SelectedTab!.View!.Subviews.OfType<TextView>().Single();
        // Mouse-wheel scrolling uses ScrollTo without moving the caret.
        body.ScrollTo(20);
        body.ScrollTo(10, isRow: false);
        top.Layout();
        Assert.Equal((20, 10), (body.TopRow, body.LeftColumn));

        Refresh();
        Assert.Equal((20, 10), (body.TopRow, body.LeftColumn));
        top.Layout();
        Assert.Equal((20, 10), (body.TopRow, body.LeftColumn));

        list.SetMessages([Peek() with { SequenceNumber = 43, Body = BinaryData.FromString("replacement") }]);
        details.SetMessage(list.HighlightedMessage!);
        top.Layout();
        Assert.Equal((0, 0), (body.TopRow, body.LeftColumn));
        Assert.Equal("replacement", body.Text);
    }

    private static PeekedMessage Peek() => new("id", 42, default, null, 1, "text/plain", null, null,
        default, null, new Dictionary<string, object>(),
        BinaryData.FromString(string.Join('\n', Enumerable.Repeat(new string('x', 100), 100))));
}
