using TinyClips.Core.Capture;

namespace TinyClips.Core.Tests;

public sealed class RecordingControlPlacementTests
{
    private static readonly MonitorInfo Laptop = Monitor(@"\\.\DISPLAY1", 0, 0, 1920, 1080, taskbar: 40, dpi: 96);
    private static readonly MonitorInfo External = Monitor(@"\\.\DISPLAY2", 1920, 0, 2560, 1440, taskbar: 0, dpi: 96);

    [Fact]
    public void Place_RestoresTheExactSpotWhenNothingChanged()
    {
        var dragged = RecordingControlPlacement.CaptureDrag(new PixelRect(2100, 50, 520, 64), [Laptop, External])!;

        var monitor = RecordingControlPlacement.FindMonitor(dragged, [Laptop, External]);

        Assert.Same(External, monitor);
        Assert.Equal(new PixelRect(2100, 50, 520, 64), RecordingControlPlacement.Place(dragged, monitor!, 520, 64));
    }

    [Fact]
    public void Place_KeepsEdgeAndCenterAfterResolutionAndScaleChange()
    {
        var rescaled = Monitor(@"\\.\DISPLAY1", 0, 0, 2560, 1440, taskbar: 40, dpi: 144);
        var atRightEdge = new DraggedPanelPosition(Laptop.DeviceName, new PixelRect(0, 0, 1920, 1040), new PixelRect(1400, 24, 520, 64));
        var centered = atRightEdge with { Panel = new PixelRect(700, 24, 520, 64) };

        Assert.Equal(new PixelRect(1780, 32, 780, 96), RecordingControlPlacement.Place(atRightEdge, rescaled, 780, 96));
        Assert.Equal(new PixelRect(890, 32, 780, 96), RecordingControlPlacement.Place(centered, rescaled, 780, 96));
    }

    [Fact]
    public void Place_FitsTheTallerCameraTakePanelInASmallerWorkArea()
    {
        var saved = new DraggedPanelPosition(Laptop.DeviceName, new PixelRect(0, 0, 1920, 1040), new PixelRect(100, 766, 640, 274));
        var smaller = Monitor(@"\\.\DISPLAY1", 0, 0, 1366, 768, taskbar: 40, dpi: 96);
        var tiny = Monitor(@"\\.\DISPLAY1", 0, 0, 800, 240, taskbar: 40, dpi: 96);

        Assert.Equal(new PixelRect(57, 454, 640, 274), RecordingControlPlacement.Place(saved, smaller, 640, 274));
        Assert.Equal(new PixelRect(13, 0, 640, 200), RecordingControlPlacement.Place(saved, tiny, 640, 274));
    }

    [Fact]
    public void Place_FollowsItsDisplayWhenDisplaysAreRearranged()
    {
        var dragged = RecordingControlPlacement.CaptureDrag(new PixelRect(2100, 50, 520, 64), [Laptop, External])!;
        var movedLeft = External with { X = -2560, WorkAreaX = -2560 };

        var monitor = RecordingControlPlacement.FindMonitor(dragged, [Laptop, movedLeft]);

        Assert.Same(movedLeft, monitor);
        Assert.Equal(new PixelRect(-2380, 50, 520, 64), RecordingControlPlacement.Place(dragged, monitor!, 520, 64));
    }

    [Fact]
    public void FindMonitor_IsNullWhenTheDisplayIsGoneSoTheDefaultPlaceIsUsed()
    {
        var dragged = RecordingControlPlacement.CaptureDrag(new PixelRect(2100, 50, 520, 64), [Laptop, External])!;
        var renamed = External with { DeviceName = @"\\.\DISPLAY5" };

        Assert.Null(RecordingControlPlacement.FindMonitor(dragged, [Laptop]));
        Assert.Same(renamed, RecordingControlPlacement.FindMonitor(dragged, [Laptop, renamed]));
    }

    [Fact]
    public void CaptureDrag_UsesTheDisplayThePanelMostlyCoversOrTheNearest()
    {
        var straddling = RecordingControlPlacement.CaptureDrag(new PixelRect(1800, 10, 520, 64), [Laptop, External]);
        var offScreen = RecordingControlPlacement.CaptureDrag(new PixelRect(-900, 300, 520, 64), [Laptop, External]);

        Assert.Equal(External.DeviceName, straddling?.MonitorDeviceName);
        Assert.Equal(new PixelRect(1920, 0, 2560, 1440), straddling?.MonitorWorkArea);
        Assert.Equal(Laptop.DeviceName, offScreen?.MonitorDeviceName);
        Assert.Null(RecordingControlPlacement.CaptureDrag(new PixelRect(0, 0, 10, 10), []));
    }

    [Fact]
    public void SameLayout_IgnoresHandlesButNoticesScaleAndWorkAreaChanges()
    {
        Assert.True(RecordingControlPlacement.SameLayout([Laptop, External], [Laptop with { HMonitor = 42 }, External]));
        Assert.False(RecordingControlPlacement.SameLayout([Laptop, External], [Laptop with { DpiX = 120, DpiY = 120 }, External]));
        Assert.False(RecordingControlPlacement.SameLayout([Laptop, External], [Laptop with { WorkAreaHeight = 1000 }, External]));
        Assert.False(RecordingControlPlacement.SameLayout([Laptop, External], [Laptop]));
    }

    private static MonitorInfo Monitor(string deviceName, int x, int y, int width, int height, int taskbar, int dpi) =>
        new()
        {
            DeviceName = deviceName,
            X = x,
            Y = y,
            Width = width,
            Height = height,
            WorkAreaX = x,
            WorkAreaY = y,
            WorkAreaWidth = width,
            WorkAreaHeight = height - taskbar,
            DpiX = dpi,
            DpiY = dpi,
            IsPrimary = x == 0 && y == 0,
            HMonitor = nint.Zero,
        };
}
