using TinyClips.Core.Capture;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Tests;

public sealed class StudioSegmentIntentResolverTests
{
    private static readonly StudioDisplayCandidate Laptop = new(["Built-in Display", "Display 1"], 2880, 1800);
    private static readonly StudioDisplayCandidate Dell = new(["DELL U2723QE", "Display 2"], 3840, 2160);
    private static readonly StudioDisplayCandidate OtherDell = new(["DELL U2723QE", "Display 3"], 3840, 2160);

    [Fact]
    public void HintPrefersOneExactNameOverSubstrings()
    {
        string[] names = ["Studio Mic Pro", "Studio Mic", "Headset"];

        var exact = StudioSegmentIntentResolver.MatchHint("studio mic", names, name => [name]);
        var substring = StudioSegmentIntentResolver.MatchHint("head", names, name => [name]);
        var ambiguous = StudioSegmentIntentResolver.MatchHint("mic", names, name => [name]);
        var none = StudioSegmentIntentResolver.MatchHint("webcam", names, name => [name]);

        Assert.Equal(new StudioHintMatch(StudioHintMatchKind.Matched, 1, 1), exact);
        Assert.Equal(new StudioHintMatch(StudioHintMatchKind.Matched, 2, 1), substring);
        Assert.Equal(new StudioHintMatch(StudioHintMatchKind.Ambiguous, -1, 2), ambiguous);
        Assert.Equal(StudioHintMatchKind.None, none.Kind);
        Assert.Equal(StudioHintMatch.Unspecified, StudioSegmentIntentResolver.MatchHint("  ", names, name => [name]));
    }

    [Fact]
    public void TwoExactNamesAreAmbiguousEvenWhenASubstringIsUnique()
    {
        string[] names = ["Camera", "Camera", "Camera Hub"];

        var match = StudioSegmentIntentResolver.MatchHint("camera", names, name => [name]);

        Assert.Equal(new StudioHintMatch(StudioHintMatchKind.Ambiguous, -1, 2), match);
    }

    [Fact]
    public void DisplayIsMatchedByNameThenByIndex()
    {
        var byName = Resolve(Screen(new StudioPlanDisplay { Name = "dell u2723qe", Index = 0 }), Laptop, Dell);
        var byIndex = Resolve(Screen(new StudioPlanDisplay { Name = "Studio Display", Index = 1 }), Laptop, Dell);
        var byLabel = Resolve(Screen(new StudioPlanDisplay { Name = "Built-in Display" }), Laptop, Dell);

        Assert.Equal(1, byName.DisplayIndex);
        Assert.Equal(1, byIndex.DisplayIndex);
        Assert.Equal(0, byLabel.DisplayIndex);
        Assert.All(new[] { byName, byIndex, byLabel }, resolution =>
        {
            Assert.True(resolution.IsTargetResolved);
            Assert.Empty(resolution.Notices);
        });
    }

    [Fact]
    public void MissingOrAmbiguousDisplayAsksTheUserInsteadOfSubstituting()
    {
        var missing = Resolve(Screen(new StudioPlanDisplay { Name = "Studio Display" }), Laptop, Dell);
        var gone = Resolve(Screen(new StudioPlanDisplay { Index = 2 }), Laptop, Dell);
        var ambiguous = Resolve(Screen(new StudioPlanDisplay { Name = "DELL U2723QE" }), Laptop, Dell, OtherDell);

        Assert.Equal("The display “Studio Display” isn't connected. Choose a display.", Assert.Single(missing.Notices));
        Assert.Equal("Display 3 isn't connected. Choose a display.", Assert.Single(gone.Notices));
        Assert.Equal("2 displays match “DELL U2723QE”. Choose a display.", Assert.Single(ambiguous.Notices));
        Assert.All(new[] { missing, gone, ambiguous }, resolution =>
        {
            Assert.Null(resolution.DisplayIndex);
            Assert.True(resolution.TargetUnavailable);
            Assert.False(resolution.IsTargetResolved);
        });
    }

    [Fact]
    public void UnnamedDisplayIsOnlyChosenWhenThereIsOne()
    {
        var single = Resolve(Screen(null), Laptop);
        var several = Resolve(Screen(null), Laptop, Dell);
        var ask = Resolve(new StudioPlanCapture { Mode = StudioCaptureMode.Ask }, Laptop);

        Assert.Equal(0, single.DisplayIndex);
        Assert.Null(several.DisplayIndex);
        Assert.False(several.TargetUnavailable);
        Assert.Empty(several.Notices);
        Assert.Equal(StudioCaptureMode.Ask, ask.Mode);
        Assert.False(ask.IsTargetResolved);
    }

    [Fact]
    public void WindowNeedsExactlyOneMatch()
    {
        StudioWindowCandidate[] windows =
        [
            new("README.md - Visual Studio Code", "Visual Studio Code"),
            new("App.xaml.cs - Visual Studio Code", "Visual Studio Code"),
            new("TinyClips - Microsoft Visual Studio", "Microsoft Visual Studio 2026"),
        ];

        var unique = ResolveWindow(new StudioPlanWindow { AppName = "visual studio code", TitleContains = "readme" }, windows);
        var bySubstring = ResolveWindow(new StudioPlanWindow { AppName = "Visual Studio 2026" }, windows);
        var ambiguous = ResolveWindow(new StudioPlanWindow { AppName = "Visual Studio Code" }, windows);
        var none = ResolveWindow(new StudioPlanWindow { AppName = "Edge", TitleContains = "Docs" }, windows);
        var unnamed = ResolveWindow(new StudioPlanWindow(), windows);

        Assert.Equal(0, unique.WindowIndex);
        Assert.Equal(2, bySubstring.WindowIndex);
        Assert.Equal("2 windows match “Visual Studio Code”. Choose a window.", Assert.Single(ambiguous.Notices));
        Assert.Equal("No open window matches “Edge” with “Docs” in its title. Choose a window.", Assert.Single(none.Notices));
        Assert.Null(unnamed.WindowIndex);
        Assert.False(unnamed.TargetUnavailable);
        Assert.Empty(unnamed.Notices);
    }

    [Fact]
    public void RegionBecomesPixelsOnItsDisplay()
    {
        var capture = new StudioPlanCapture
        {
            Mode = StudioCaptureMode.Region,
            Display = new StudioPlanDisplay { Index = 1 },
            Region = new StudioPlanRegion { X = 0.25, Y = 0.5, Width = 0.5, Height = 0.25 },
        };

        var resolution = Resolve(capture, Laptop, Dell);

        Assert.Equal(1, resolution.DisplayIndex);
        Assert.Equal(new PixelRect(960, 1080, 1920, 540), resolution.Region);
        Assert.True(resolution.IsTargetResolved);
    }

    [Fact]
    public void RegionPixelsStayOnTheDisplay()
    {
        var edge = new StudioPlanRegion { X = 0.9999, Y = 0, Width = 0.0001, Height = 1 };

        Assert.Equal(new PixelRect(99, 0, 1, 100), StudioSegmentIntentResolver.ToPixels(edge, 100, 100));
        Assert.Null(StudioSegmentIntentResolver.ToPixels(new StudioPlanRegion { X = 0.5, Y = 0.5, Width = 0.001, Height = 0.5 }, 100, 100));
        Assert.Null(StudioSegmentIntentResolver.ToPixels(new StudioPlanRegion { X = 0, Y = 0, Width = 0, Height = 1 }, 100, 100));
    }

    [Fact]
    public void DevicesAreMatchedByNameAndUnmatchedOnesAreSaid()
    {
        var segment = new StudioPlanSegment
        {
            Id = "s1",
            Capture = new StudioPlanCapture
            {
                Mode = StudioCaptureMode.Screen,
                Display = new StudioPlanDisplay { Name = "Studio Display" },
            },
            Recording = new StudioPlanRecording
            {
                Microphone = true,
                MicrophoneDevice = "Shure",
                SystemAudio = false,
                Camera = true,
                CameraDevice = "Camera",
            },
        };
        var environment = new StudioSegmentEnvironment(
            [Laptop],
            [],
            [new("", "System default (Shure MV7)"), new("mic-1", "Shure MV7"), new("mic-2", "Realtek Array")],
            [new("cam-1", "Integrated Camera"), new("cam-2", "Logitech Camera")]);

        var resolution = StudioSegmentIntentResolver.Resolve(segment, environment);

        Assert.True(resolution.RecordMicrophone);
        Assert.False(resolution.RecordSystemAudio);
        Assert.True(resolution.WebcamEnabled);
        Assert.Equal("mic-1", resolution.MicrophoneDeviceId);
        Assert.Null(resolution.WebcamDeviceId);
        Assert.True(resolution.TargetUnavailable);
        Assert.Equal("The display “Studio Display” isn't connected. Choose a display.", resolution.TargetNotice);
        Assert.Equal("2 cameras match “Camera”. Choose one before recording.", Assert.Single(resolution.DeviceNotices));
        Assert.Equal(2, resolution.Notices.Count);
    }

    [Fact]
    public void CameraCaptureNeverResolvesATarget_ButStillResolvesTheDevices()
    {
        var segment = new StudioPlanSegment
        {
            Id = "s1",
            Capture = new StudioPlanCapture
            {
                Mode = StudioCaptureMode.Camera,
                Display = new StudioPlanDisplay { Name = "Studio Display" },
            },
            Recording = new StudioPlanRecording { Microphone = true, MicrophoneDevice = "Shure", Camera = true, CameraDevice = "Logitech" },
        };
        var environment = new StudioSegmentEnvironment(
            [Laptop],
            [],
            [new("mic-1", "Shure MV7")],
            [new("cam-1", "Integrated Camera"), new("cam-2", "Logitech Camera")]);

        var resolution = StudioSegmentIntentResolver.Resolve(segment, environment);

        Assert.Equal(StudioCaptureMode.Camera, resolution.Mode);
        Assert.False(resolution.IsTargetResolved);
        Assert.False(resolution.TargetUnavailable);
        Assert.Null(resolution.DisplayIndex);
        Assert.Null(resolution.TargetNotice);
        Assert.Equal("mic-1", resolution.MicrophoneDeviceId);
        Assert.Equal("cam-2", resolution.WebcamDeviceId);
        Assert.Empty(resolution.Notices);
    }

    [Fact]
    public void CueNamesTheSegmentAndItsPlace()
    {
        var named = new StudioSegmentRecordingRequest(new StudioPlanSegment { Id = "s2", Title = " Demo ", Script = "Hello" }, 2, 5);
        var untitled = new StudioSegmentRecordingRequest(new StudioPlanSegment { Id = "s3", Script = "  " }, 3, 5);

        Assert.Equal("Segment 2 of 5 — Demo", named.Cue);
        Assert.Equal("Hello", named.Script);
        Assert.Equal("Segment 3 of 5 — Untitled segment", untitled.Cue);
        Assert.Null(untitled.Script);
    }

    [Fact]
    public void DisplayNamesFallBackToBuiltInAndNumber()
    {
        Assert.Equal("DELL U2723QE", DisplayNames.Label(1, new DisplayFriendlyName(" DELL U2723QE ", false)));
        Assert.Equal("Built-in Display", DisplayNames.Label(0, new DisplayFriendlyName(null, true)));
        Assert.Equal("Display 3", DisplayNames.Label(2, null));
        Assert.Equal(new[] { "Sharp LQ", "Built-in Display", "Display 1" }, DisplayNames.CandidateNames(0, new DisplayFriendlyName("Sharp LQ", true)));
    }

    private static StudioPlanCapture Screen(StudioPlanDisplay? display) =>
        new() { Mode = StudioCaptureMode.Screen, Display = display };

    private static StudioSegmentResolution Resolve(StudioPlanCapture capture, params StudioDisplayCandidate[] displays) =>
        StudioSegmentIntentResolver.Resolve(
            new StudioPlanSegment { Id = "s1", Capture = capture },
            new StudioSegmentEnvironment(displays, [], [], []));

    private static StudioSegmentResolution ResolveWindow(StudioPlanWindow window, StudioWindowCandidate[] windows) =>
        StudioSegmentIntentResolver.Resolve(
            new StudioPlanSegment { Id = "s1", Capture = new StudioPlanCapture { Mode = StudioCaptureMode.Window, Window = window } },
            new StudioSegmentEnvironment([Laptop], windows, [], []));
}
