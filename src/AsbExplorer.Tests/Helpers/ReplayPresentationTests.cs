using AsbExplorer.Helpers;
using AsbExplorer.Models;

namespace AsbExplorer.Tests.Helpers;

public class ReplayPresentationTests
{
    [Theory]
    [InlineData("sales", "prod / topic sales / subscription orders / DLQ", "prod / topic sales")]
    [InlineData(null, "prod / queue orders / DLQ", "prod / queue orders")]
    public void ConfirmationIdentifiesBothAddressesAndConsequences(string? topic, string source, string destination)
    {
        var text = ReplayPresentation.Confirmation(new("prod", "orders", topic, true), 3);
        Assert.Contains($"Source: {source}\n", text);
        Assert.Contains($"Publish to: {destination}\n", text);
        Assert.Equal(topic != null, text.Contains("other matching subscriptions"));
        Assert.Contains("Duplicate detection", text);
        Assert.Contains("preserved MessageId", text);
        Assert.Contains("keep", text);
        Assert.Contains("remove", text);
    }

    [Fact]
    public void SummaryKeepsAcknowledgementsSeparateFromRemovalAndDelivery()
    {
        var outcomes = Enumerable.Range(1, 10).Select(i => new ReplayOutcome(i, ReplaySend.Acknowledged,
            Removal: i <= 8 ? ReplayRemoval.Confirmed : ReplayRemoval.Unconfirmed,
            RemovalError: i <= 8 ? null : "lock expired")).ToArray();
        var text = ReplayPresentation.Results(outcomes, true);
        Assert.Contains("Sends acknowledged: 10", text);
        Assert.Contains("Removals confirmed: 8", text);
        Assert.Contains("not proof of delivery", text);
        Assert.Contains("Do not resend", text);
        Assert.Contains("Seq 10: send acknowledged; removal unconfirmed (lock expired)", text);
    }

    [Fact]
    public void CopyOnlyShowsNoRemovalRequestedAndIdentifiesRejectedSend()
    {
        var text = ReplayPresentation.Results([new(1, ReplaySend.Failed, "too large")], false);
        Assert.Contains("Seq 1: send failed (too large); removal not requested", text);
    }
}
