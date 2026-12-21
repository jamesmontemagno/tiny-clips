using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using Windows.Foundation;

namespace TinyClips.App.Settings.Sections;

/// <summary>
/// A small preview of a saved screenshot style, drawn by the same code as the live sample in its
/// editor: the backdrop, padding, corners and shadow around a sample window with sample marks.
/// </summary>
public sealed partial class ScreenshotStyleThumbnail : UserControl
{
    private readonly ScreenshotLookStyle _style;
    private CanvasControl? _canvas;

    internal ScreenshotStyleThumbnail(ScreenshotLookStyle style)
    {
        _style = style;
        IsTabStop = false;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>The corner radius of the frame this preview sits in, so the backdrop never bleeds past it.</summary>
    public double FrameRadius { get; set; } = 7;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is not null)
        {
            return;
        }

        // Win2D lets go of its device only when the canvas leaves the tree.
        _canvas = new CanvasControl();
        _canvas.Draw += OnDraw;
        Content = _canvas;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is null)
        {
            return;
        }

        _canvas.Draw -= OnDraw;
        _canvas.RemoveFromVisualTree();
        Content = null;
        _canvas = null;
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var size = new Size(sender.ActualWidth, sender.ActualHeight);
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        var radius = (float)Math.Max(0, FrameRadius);
        using var frame = CanvasGeometry.CreateRoundedRectangle(args.DrawingSession, new Rect(0, 0, size.Width, size.Height), radius, radius);
        using var layer = args.DrawingSession.CreateLayer(1f, frame);
        EditorController.DrawStyleSample(args.DrawingSession, size, _style);
    }
}
