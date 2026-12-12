using TinyClips.App.Infrastructure;

namespace TinyClips.Core.Tests;

public class RecordingElapsedTimeTests
{
    [Theory]
    [InlineData(-1, "00:00")]
    [InlineData(0, "00:00")]
    [InlineData(599, "09:59")]
    [InlineData(600, "10:00")]
    [InlineData(1200, "20:00")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3723, "1:02:03")]
    [InlineData(6000, "1:40:00")]
    [InlineData(35999, "9:59:59")]
    [InlineData(36000, "10:00:00")]
    [InlineData(90061, "25:01:01")]
    public void Format_ShowsMinutesAndSecondsThenHours(int seconds, string expected)
    {
        Assert.Equal(expected, RecordingElapsedTime.Format(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Format_AcceptsMaximumTimeSpan()
    {
        Assert.Equal("256204778:48:05", RecordingElapsedTime.Format(TimeSpan.MaxValue));
    }
}
