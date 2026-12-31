using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.App.Settings.Sections;

public sealed partial class ScreenshotStyleEditor : UserControl
{
    private static readonly ScreenshotLookStyle Starter = new(
        new(LookBackdrop.Gradient, Color.FromArgb(255, 168, 219, 255), Color.FromArgb(255, 155, 131, 237), 35, 52, 22, 14, LookFrame.Default),
        ScreenshotLookTools.Default.WithPaint(new(Color.FromArgb(255, 31, 81, 198), 7, Color.FromArgb(32, 31, 81, 198),
            Colors.White, 2, Colors.White, null, null, null)));

    private readonly ScreenshotLookCatalog _catalog;
    private readonly ScreenshotLook? _original;
    private readonly Action<Guid?> _finished;
    private readonly EditorController _draft;
    private CanvasControl? _sample;

    internal ScreenshotStyleEditor(ScreenshotLookCatalog catalog, ScreenshotLook? original, Action<Guid?> finished)
    {
        _catalog = catalog;
        _original = original;
        _finished = finished;
        InitializeComponent();
        StyleName.Text = original?.Name ?? "";
        _draft = EditorController.CreateStyleDraft(DispatcherQueue, original?.Style ?? Starter);
        Inspector.Attach(_draft);
        // Match the toolbar. Shape and Text use the very same variant pickers as the editor.
        AddTool(EditTool.Background, AppText.Get("StudioCanvas"), "\uE7F4");
        AddTool(EditTool.Shape, AppText.Get("InspectorShapeLabel.Text"), null);
        AddTool(EditTool.Arrow, AppText.Get("EditorArrow"), "\uE72A");
        AddTool(EditTool.Line, AppText.Get("EditorLine"), "\uE738");
        AddTool(EditTool.Pen, AppText.Get("EditorDraw"), "\uE70F");
        AddTool(EditTool.Text, AppText.Get("EditorText"), "\uE8D2");
        AddTool(EditTool.Counter, AppText.Get("SavedStyleNumber"), null);
        AddTool(EditTool.Emoji, AppText.Get("EditorEmoji"), "\uE76E");
        AddTool(EditTool.Image, AppText.Get("ShotImageTool"), "\uEB9F");
        AddTool(EditTool.Pointer, AppText.Get("EditorPointer"), "\uE7C9");
        AddTool(EditTool.Magnify, AppText.Get("EditorMagnify"), "\uE721");
        AddTool(EditTool.Redact, AppText.Get("EditorRedact"), "\uED1A");
        ToolChoice.SelectedIndex = 0;
        _draft.ToolChanged += (_, _) => UpdateSampleHint();
        _draft.LookDefaultsChanged += (_, _) => _sample?.Invalidate();
        _draft.TextDefaultsChanged += (_, _) => _sample?.Invalidate();
        _draft.BackgroundChanged += (_, _) => UpdateSampleHint();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void AddTool(EditTool tool, string label, string? glyph)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        content.Children.Add(tool switch
        {
            EditTool.Shape => ShapeIcon.Create(ShapeKind.Rectangle, ShapeOptions.Default, 18),
            EditTool.Counter => new TextBlock { Text = "#", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
            _ => new FontIcon { Glyph = glyph!, FontSize = 18 },
        });
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var item = new ComboBoxItem { Tag = tool, Content = content };
        AutomationProperties.SetName(item, label);
        AutomationProperties.SetAutomationId(item, $"ScreenshotStyleTool{tool}");
        ToolChoice.Items.Add(item);
    }

    private void OnToolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ToolChoice.SelectedItem is not ComboBoxItem { Tag: EditTool tool }) return;
        if (tool == EditTool.Shape) _draft.SelectShapeTool(_draft.LastShapeKind);
        else _draft.SetTool(tool);
    }

    internal ScreenshotLookStyle ReadDraft() => _draft.CaptureLookStyle();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _sample = new CanvasControl();
        _sample.Draw += OnDraw;
        SampleHost.Child = _sample;
        UpdateSampleHint();
        FocusDraft();
    }

    internal void FocusDraft()
    {
        StyleName.Focus(FocusState.Keyboard);
        StyleName.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }

    internal void CloseDraft() => _draft.Dispose();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_sample is not null)
        {
            _sample.Draw -= OnDraw;
            _sample.RemoveFromVisualTree();
            SampleHost.Child = null;
            _sample = null;
        }
    }

    private void OnBodySizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 630;
        Inspector.Height = wide ? 328 : 240;
        SampleHost.Height = wide ? 244 : 156;
        OptionsColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(Options, wide ? 1 : 0);
        Grid.SetRow(Options, wide ? 0 : 1);
        Options.Margin = wide ? new Thickness(20, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }

    private void UpdateSampleHint()
    {
        SampleHint.Text = _draft.Tool != EditTool.Background
            ? AppText.Get("SavedStyleToolHint")
            : _draft.BgStyle == ExportBackgroundStyle.Image
                ? AppText.Get("SavedStyleImageHint")
                : AppText.Get("SavedStylePlacementHint");
        _sample?.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args) =>
        EditorController.DrawStyleSample(args.DrawingSession, new Size(sender.ActualWidth, sender.ActualHeight),
            ReadDraft(), _draft.Tool, _draft.CurrentShapeKind, _draft.TextShapeDefault);

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        CloseDraft();
        _finished(null);
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var style = ReadDraft();
        Guid id;
        try
        {
            if (_original is null)
                id = _catalog.Create(StyleName.Text, style).Id;
            else
            {
                _catalog.SaveEdit(_original, StyleName.Text, style);
                id = _original.Id;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            ShowError(ScreenshotStylesPanel.ErrorMessage(ex));
            return;
        }
        CloseDraft();
        _finished(id);
    }

    private void ShowError(string message)
    {
        SaveError.Text = message;
        SaveError.Visibility = Visibility.Visible;
        var peer = FrameworkElementAutomationPeer.FromElement(SaveError) ?? FrameworkElementAutomationPeer.CreatePeerForElement(SaveError);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
