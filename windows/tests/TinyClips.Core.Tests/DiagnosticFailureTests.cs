using System.Runtime.InteropServices;
using TinyClips.Core.Capture;
using TinyClips.Core.Reporting;

namespace TinyClips.Core.Tests;

public sealed class DiagnosticFailureTests
{
    [Fact]
    public void Tags_CarryOnlyFixedFieldsAndTheHResult()
    {
        var error = new IOException("C:\\Users\\someone\\Videos\\clip.mp4 is locked", unchecked((int)0x80070020));

        var tags = DiagnosticFailure.Tags(DiagnosticOperation.RecordingFinish, DiagnosticStage.Finalize, error);

        Assert.Equal(new Dictionary<string, string>
        {
            ["operation"] = "recording_finish",
            ["stage"] = "finalize",
            ["error_code"] = "0x80070020",
        }, tags);
        Assert.All(tags, tag => Assert.True(DiagnosticFailure.IsAllowedTag(tag.Key, tag.Value)));
    }

    [Theory]
    [InlineData("operation", "renamed")]
    [InlineData("stage", "C:\\Users\\someone")]
    [InlineData("error_code", "0x8007002")]
    [InlineData("server_name", "DESKTOP")]
    public void IsAllowedTag_RejectsAnythingElse(string key, string value) =>
        Assert.False(DiagnosticFailure.IsAllowedTag(key, value));

    [Fact]
    public void IsExpected_SkipsCancellationsAndLimitsTheUserIsToldAbout()
    {
        Assert.True(DiagnosticFailure.IsExpected(new OperationCanceledException()));
        Assert.True(DiagnosticFailure.IsExpected(new GifCapacityException("full")));
        Assert.True(DiagnosticFailure.IsExpected(new AggregateException(new TaskCanceledException())));
        Assert.False(DiagnosticFailure.IsExpected(new IOException("disk")));
    }

    [Fact]
    public void IsExpected_DistinguishesDevicePermissionDenialsFromUnexpectedFailures()
    {
        var accessDenied = new COMException("Permission denied", unchecked((int)0x80070005));

        Assert.True(DiagnosticFailure.IsExpected(accessDenied));
        Assert.True(DiagnosticFailure.IsExpected(new RecordingDeviceStartException("Camera", accessDenied)));
        Assert.True(DiagnosticFailure.IsExpected(new RecordingDeviceStartException("Microphone", new UnauthorizedAccessException())));
        Assert.False(DiagnosticFailure.IsExpected(new RecordingDeviceStartException("Camera", new COMException("Device failed"))));
        Assert.False(DiagnosticFailure.IsExpected(new RecordingDeviceStartException("Microphone")));
    }

    [Fact]
    public void ShouldReport_ThrottlesRepeatsForTenMinutes()
    {
        var key = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;

        Assert.True(DiagnosticFailure.ShouldReport(key, now));
        Assert.False(DiagnosticFailure.ShouldReport(key, now.AddMinutes(1)));
        Assert.True(DiagnosticFailure.ShouldReport(key, now.AddMinutes(11)));
    }
}
