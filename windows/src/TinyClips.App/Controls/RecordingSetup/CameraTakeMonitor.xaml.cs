using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;

namespace TinyClips.App.RecordingSetup;

/// <summary>The live camera preview for a camera-only take, so the person can see themselves.</summary>
public sealed partial class CameraTakeMonitor : UserControl
{
    public CameraTakeMonitor()
    {
        InitializeComponent();
        Preview.ConfigureShape(WebcamShape.Rectangle, null);
        Preview.FitEntireFrame();
    }

    public void ShowPreview(IWebcamFrameSource source)
    {
        PreviewStatus.Visibility = Visibility.Collapsed;
        Preview.Visibility = Visibility.Visible;
        Preview.Attach(source);
    }

    public void HidePreview(string message)
    {
        Preview.Detach();
        Preview.Visibility = Visibility.Collapsed;
        PreviewStatus.Text = message;
        PreviewStatus.Visibility = Visibility.Visible;
    }

    public void ShowCountdown(int remainingSeconds)
    {
        CountdownText.Text = remainingSeconds.ToString();
        AutomationProperties.SetName(
            CountdownText,
            remainingSeconds == 1 ? "Recording in 1 second" : $"Recording in {remainingSeconds} seconds");
        CountdownOverlay.Visibility = Visibility.Visible;
        var peer = FrameworkElementAutomationPeer.FromElement(CountdownText)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(CountdownText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    public void HideCountdown() => CountdownOverlay.Visibility = Visibility.Collapsed;

    public void Disconnect() => Preview.Detach();
}
