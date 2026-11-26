using AsbExplorer.Helpers;

namespace AsbExplorer.Tests.Helpers;

public class DisplayHelpersTests
{
    [Theory]
    [InlineData(0, "Processed 0 of 3")]
    [InlineData(1, "Processed 1 of 3")]
    [InlineData(3, "Processed 3 of 3")]
    public void FormatProgress_UsesCompletedCount(int completed, string expected)
    {
        Assert.Equal(expected, DisplayHelpers.FormatProgress(completed, 3));
    }

    public class TruncateIdTests
    {
        [Fact]
        public void TruncateId_ShortId_ReturnsUnchanged()
        {
            var result = DisplayHelpers.TruncateId("short", 12);
            Assert.Equal("short", result);
        }

        [Fact]
        public void TruncateId_LongId_TruncatesWithEllipsis()
        {
            var result = DisplayHelpers.TruncateId("this-is-a-very-long-id", 12);
            Assert.Equal("this-is-a-ve...", result);
        }

        [Fact]
        public void TruncateId_ExactLength_ReturnsUnchanged()
        {
            var result = DisplayHelpers.TruncateId("exactly12chr", 12);
            Assert.Equal("exactly12chr", result);
        }
    }

    public class FormatRelativeTimeTests
    {
        [Fact]
        public void FormatRelativeTime_JustNow_ReturnsJustNow()
        {
            var time = DateTimeOffset.UtcNow.AddSeconds(-30);
            var result = DisplayHelpers.FormatRelativeTime(time);
            Assert.Equal("just now", result);
        }

        [Fact]
        public void FormatRelativeTime_MinutesAgo_ReturnsMinutes()
        {
            var time = DateTimeOffset.UtcNow.AddMinutes(-5);
            var result = DisplayHelpers.FormatRelativeTime(time);
            Assert.Equal("5m ago", result);
        }

        [Fact]
        public void FormatRelativeTime_HoursAgo_ReturnsHours()
        {
            var time = DateTimeOffset.UtcNow.AddHours(-3);
            var result = DisplayHelpers.FormatRelativeTime(time);
            Assert.Equal("3h ago", result);
        }

        [Fact]
        public void FormatRelativeTime_DaysAgo_ReturnsDays()
        {
            var time = DateTimeOffset.UtcNow.AddDays(-2);
            var result = DisplayHelpers.FormatRelativeTime(time);
            Assert.Equal("2d ago", result);
        }
    }

    public class FormatSizeTests
    {
        [Fact]
        public void FormatSize_Bytes_ReturnsBytes()
        {
            var result = DisplayHelpers.FormatSize(500);
            Assert.Equal("500B", result);
        }

        [Fact]
        public void FormatSize_Kilobytes_ReturnsKB()
        {
            var result = DisplayHelpers.FormatSize(2048);
            Assert.Equal("2.0KB", result);
        }

        [Fact]
        public void FormatSize_Megabytes_ReturnsMB()
        {
            var result = DisplayHelpers.FormatSize(2 * 1024 * 1024);
            Assert.Equal("2.0MB", result);
        }
    }

    public class CalculatePropertyColumnWidthTests
    {
        [Fact]
        public void CalculatePropertyColumnWidth_EmptyList_ReturnsMinimumWidth()
        {
            var result = DisplayHelpers.CalculatePropertyColumnWidth([]);
            Assert.Equal(10, result); // Minimum sensible width
        }

        [Fact]
        public void CalculatePropertyColumnWidth_SingleProperty_ReturnsLengthPlusPadding()
        {
            var result = DisplayHelpers.CalculatePropertyColumnWidth(["MessageId"]);
            Assert.Equal(11, result); // 9 + 2 padding
        }

        [Fact]
        public void CalculatePropertyColumnWidth_MultipleProperties_ReturnsMaxLengthPlusPadding()
        {
            var result = DisplayHelpers.CalculatePropertyColumnWidth([
                "MessageId",           // 9
                "ScheduledEnqueueTime", // 20
                "BodySize"             // 8
            ]);
            Assert.Equal(22, result); // 20 + 2 padding
        }

        [Fact]
        public void CalculatePropertyColumnWidth_WithNulls_IgnoresNulls()
        {
            var result = DisplayHelpers.CalculatePropertyColumnWidth([
                "MessageId",
                null!,
                "BodySize"
            ]);
            Assert.Equal(11, result); // 9 + 2 padding
        }

        [Fact]
        public void CalculatePropertyColumnWidth_WithAppProperties_IncludesPrefix()
        {
            var result = DisplayHelpers.CalculatePropertyColumnWidth([
                "MessageId",
                "[App] SomeLongPropertyName" // 26
            ]);
            Assert.Equal(28, result); // 26 + 2 padding
        }
    }

    public class FormatTimeSpanTests
    {
        [Theory]
        [InlineData(30, "30s")]
        [InlineData(90, "1m 30s")]
        [InlineData(3600, "1h")]
        [InlineData(3661, "1h 1m")]
        [InlineData(86400, "1d")]
        [InlineData(90061, "1d 1h")]
        public void FormatTimeSpan_FormatsCorrectly(int totalSeconds, string expected)
        {
            var ts = TimeSpan.FromSeconds(totalSeconds);
            Assert.Equal(expected, DisplayHelpers.FormatTimeSpan(ts));
        }
    }

    public class FormatScheduledTimeTests
    {
        [Fact]
        public void FormatScheduledTime_Null_ReturnsDash()
        {
            Assert.Equal("-", DisplayHelpers.FormatScheduledTime(null));
        }

        [Fact]
        public void FormatScheduledTime_Future_ReturnsRelative()
        {
            var future = DateTimeOffset.UtcNow.AddMinutes(5);
            var result = DisplayHelpers.FormatScheduledTime(future);
            Assert.Contains("in", result);
        }

        [Fact]
        public void FormatScheduledTime_Past_ReturnsRelative()
        {
            var past = DateTimeOffset.UtcNow.AddMinutes(-5);
            var result = DisplayHelpers.FormatScheduledTime(past);
            Assert.Contains("ago", result);
        }
    }
}
