using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Rendering;
using Windows.UI;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// One style of click highlight in the Pointer panel's picker: the style drawn from the same
/// primitives as the video (<see cref="StudioClickEffects"/>), partway through a click, in the
/// click color, over a dark picture, with the style's name under it. The item of the list around
/// it carries the name for a screen reader, so the tile itself says nothing.
/// </summary>
public sealed partial class StudioClickStyleTile : StackPanel
{
    private const double PictureHeight = 52;

    // A time the confetti of every tile is drawn for, so that its pieces do not change between draws.
    private const double ClickTime = 5;

    // A dark picture in either theme, as a recording mostly is under its clicks.
    private static readonly Color PictureTop = Color.FromArgb(0xFF, 0x4A, 0x55, 0x68);
    private static readonly Color PictureBottom = Color.FromArgb(0xFF, 0x1B, 0x1F, 0x27);

    // Grey and see-through, so the edge shows in either theme: the Studio window can have a theme
    // of its own, which the app's resources do not follow.
    private static readonly Color FrameEdge = Color.FromArgb(0x59, 0x80, 0x80, 0x80);

    private readonly StudioClickStyle _style;
    private readonly Border _frame;
    private Color _color = Color.FromArgb(0xFF, 0x0A, 0x84, 0xFF);
    private CanvasControl? _canvas;

    public StudioClickStyleTile(StudioClickStyle style)
    {
        _style = style;
        Spacing = 4;
        _frame = new Border
        {
            Height = PictureHeight,
            CornerRadius = new CornerRadius(4),
            BorderBrush = new SolidColorBrush(FrameEdge),
            BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetAccessibilityView(_frame, AccessibilityView.Raw);
        Children.Add(_frame);

        var name = new TextBlock
        {
            Text = GetName(style),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        AutomationProperties.SetAccessibilityView(name, AccessibilityView.Raw);
        Children.Add(name);

        // Win2D lets go of its device only when the canvas leaves the tree, so the canvas is made
        // for as long as the tile is loaded.
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>The color the highlight is drawn in: the click color of the project.</summary>
    public Color ClickColor
    {
        get => _color;
        set
        {
            if (value != _color)
            {
                _color = value;
                _canvas?.Invalidate();
            }
        }
    }

    public static string GetName(StudioClickStyle style) => style switch
    {
        StudioClickStyle.Ripple => AppText.Get("SavedStyleRipple"),
        StudioClickStyle.Pulse => AppText.Get("SavedStylePulse"),
        StudioClickStyle.Target => AppText.Get("SavedStyleTarget"),
        StudioClickStyle.Burst => AppText.Get("SavedStyleBurst"),
        StudioClickStyle.Confetti => AppText.Get("SavedStyleConfetti"),
        _ => AppText.Get("SavedStyleRing"),
    };

    public static string GetDescription(StudioClickStyle style) => style switch
    {
        StudioClickStyle.Ripple => AppText.Get("DetailVMRipple"),
        StudioClickStyle.Pulse => AppText.Get("DetailVMPulse"),
        StudioClickStyle.Target => AppText.Get("DetailVMTarget"),
        StudioClickStyle.Burst => AppText.Get("DetailVMBurst"),
        StudioClickStyle.Confetti => AppText.Get("DetailVMConfetti"),
        _ => AppText.Get("DetailVMRing"),
    };

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is null)
        {
            _canvas = new CanvasControl();
            _canvas.Draw += OnDraw;
            _frame.Child = _canvas;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_canvas is not null)
        {
            _canvas.Draw -= OnDraw;
            _canvas.RemoveFromVisualTree();
            _frame.Child = null;
            _canvas = null;
        }
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var session = args.DrawingSession;
        using (var picture = new CanvasLinearGradientBrush(sender, PictureTop, PictureBottom)
        {
            StartPoint = Vector2.Zero,
            EndPoint = new Vector2(0, height),
        })
        {
            session.FillRectangle(0, 0, width, height, picture);
        }

        var primitives = new List<StudioClickPrimitive>();
        var diameter = height * 0.5;
        StudioClickEffects.Append(
            primitives,
            _style,
            width / 2,
            height / 2,
            diameter,
            Math.Max(1.5, diameter * 0.08),
            1,
            StudioClickEffects.GetPreviewProgress(_style),
            ClickTime);
        StudioClickPrimitiveDrawing.Draw(session, primitives, _color);
    }
}
