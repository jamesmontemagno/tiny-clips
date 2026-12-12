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
    [InlineData(5999, "99:59")]
    [InlineData(6000, "100:00")]
    [InlineData(60001, "1000:01")]
    public void Format_ShowsTotalMinutesAndSeconds(int seconds, string expected)
    {
        Assert.Equal(expected, RecordingElapsedTime.Format(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Format_AcceptsMaximumTimeSpan()
    {
        Assert.Equal("15372286728:05", RecordingElapsedTime.Format(TimeSpan.MaxValue));
    }
}
