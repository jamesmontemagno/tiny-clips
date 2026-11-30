using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TinyClips.Core.Capture;
using TinyClips.Core.Models;
using TinyClips.Core.Services;

namespace TinyClips.App.RecordingSetup;

public sealed partial class CameraTakeMonitor : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly double _scrollSpeed;
    private bool _recordingPaused;
    private double _fractionalOffset;

    public CameraTakeMonitor(ICaptureSettings settings, string? transcript, bool recording)
    {
        InitializeComponent();
        Preview.ConfigureShape(WebcamShape.Rectangle, null);
        Preview.FitEntireFrame();
        _scrollSpeed = settings.TeleprompterScrollSpeed;
        if (transcript is not null)
        {
            ScriptText.Text = transcript;
            ScriptText.FontSize = settings.TeleprompterFontSize.FontSize();
            ScriptColumn.Width = new GridLength(1, GridUnitType.Star);
            ScriptPane.Visibility = Visibility.Visible;
            if (recording && _scrollSpeed > 0)
            {
                AutoScroll.Visibility = Visibility.Visible;
                AutoScroll.IsChecked = true;
            }
        }

        _timer.Tick += (_, _) =>
        {
            _fractionalOffset += _scrollSpeed * _timer.Interval.TotalSeconds;
            var step = Math.Floor(_fractionalOffset);
            _fractionalOffset -= step;
            var next = Math.Min(Reader.ScrollableHeight, Reader.VerticalOffset + step);
            if (next > Reader.VerticalOffset)
            {
                Reader.ChangeView(null, next, null, disableAnimation: true);
            }
        };
        Loaded += (_, _) => UpdateScrolling();
        Unloaded += (_, _) => _timer.Stop();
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

    public void PauseScrolling(bool paused)
    {
        _recordingPaused = paused;
        UpdateScrolling();
    }

    public void Disconnect()
    {
        _timer.Stop();
        Preview.Detach();
    }

    // Let the reader handle touch/scrollbar gestures without dragging the floating window.
    private void OnReaderPointerPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private void OnAutoScrollClick(object sender, RoutedEventArgs e) => UpdateScrolling();

    private void UpdateScrolling()
    {
        if (IsLoaded && !_recordingPaused && AutoScroll.IsChecked == true)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }
}
