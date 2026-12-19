using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ScreenshotEditor;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.App.Settings.Sections;

public sealed partial class ScreenshotStyleEditor : UserControl
{
    private static readonly ScreenshotLookStyle Starter = new(
        new(Color.FromArgb(255, 31, 81, 198), 7, Color.FromArgb(32, 31, 81, 198), Colors.White, 2, Colors.White, null, null, null),
        new(LookBackdrop.Gradient, Color.FromArgb(255, 168, 219, 255), Color.FromArgb(255, 155, 131, 237), 35, 52, 22, 14));

    private readonly ScreenshotLookCatalog _catalog;
    private readonly ScreenshotLook? _original;
    private readonly Action<Guid?> _finished;
    private readonly List<(StudioSliderRow Row, long Token)> _subscriptions = [];
    private CanvasControl? _sample;

    internal ScreenshotStyleEditor(ScreenshotLookCatalog catalog, ScreenshotLook? original, Action<Guid?> finished)
    {
        _catalog = catalog;
        _original = original;
        _finished = finished;
        InitializeComponent();
        StyleName.Text = original?.Name ?? "";
        var (marks, canvas) = original?.Style ?? Starter;
        BackdropChoice.SelectedIndex = (int)canvas.Backdrop;
        FirstColor.Color = canvas.Primary ?? Starter.Canvas.Primary!.Value;
        SecondColor.Color = canvas.Secondary ?? Starter.Canvas.Secondary!.Value;
        Direction.Value = canvas.Direction ?? Starter.Canvas.Direction!.Value;
        Inset.Value = canvas.Padding;
        Corners.Value = canvas.Corners;
        ShadowRadius.Value = canvas.Shadow;
        Ink.Color = marks.Ink;
        StrokeWidth.Value = marks.Width;
        ShapeFill.Color = marks.Fill;
        Outline.Color = marks.Outline;
        OutlineWidth.Value = marks.OutlineWidth;
        Numeral.Color = marks.Numeral;
        UseForeground.IsChecked = marks.Foreground.HasValue;
        TextInk.Color = marks.Foreground ?? TextBoxStyle.Ink;
        UseBoxFill.IsChecked = marks.BoxFill.HasValue;
        BoxFill.Color = marks.BoxFill ?? Colors.White;
        UseBoxBorder.IsChecked = marks.BoxBorder.HasValue;
        BoxBorder.Color = marks.BoxBorder ?? marks.Ink;

        SectionChoice.SelectionChanged += (_, _) => ShowOptions();
        BackdropChoice.SelectionChanged += (_, _) => RefreshPreview();
        foreach (var swatch in new[] { FirstColor, SecondColor, Ink, ShapeFill, Outline, Numeral, TextInk, BoxFill, BoxBorder })
            swatch.ColorChanged += (_, _) => RefreshPreview();
        foreach (var check in new[] { UseForeground, UseBoxFill, UseBoxBorder })
        {
            check.Checked += OnOverrideChanged;
            check.Unchecked += OnOverrideChanged;
        }
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    // Read only the active options. Switching tabs or backdrop type can keep values in the
    // controls, but inactive swatches and directions never enter the preview or saved recipe.
    internal ScreenshotLookStyle ReadDraft()
    {
        var backdrop = (LookBackdrop)BackdropChoice.SelectedIndex;
        var gradient = backdrop == LookBackdrop.Gradient;
        return new(
            new(Ink.Color, StrokeWidth.Value, ShapeFill.Color, Outline.Color, OutlineWidth.Value, Numeral.Color,
                UseForeground.IsChecked == true ? TextInk.Color : null,
                UseBoxFill.IsChecked == true ? BoxFill.Color : null,
                UseBoxBorder.IsChecked == true ? BoxBorder.Color : null),
            new(backdrop, gradient || backdrop == LookBackdrop.Solid ? FirstColor.Color : null,
                gradient ? SecondColor.Color : null, gradient ? Direction.Value : null,
                Inset.Value, Corners.Value, ShadowRadius.Value));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        foreach (var slider in new[] { Direction, Inset, Corners, ShadowRadius, StrokeWidth, OutlineWidth })
        {
            _subscriptions.Add((slider, slider.RegisterPropertyChangedCallback(StudioSliderRow.ValueProperty, OnSliderChanged)));
            OnSliderChanged(slider, StudioSliderRow.ValueProperty);
        }
        _sample = new CanvasControl();
        _sample.Draw += OnDraw;
        SampleHost.Child = _sample;
        ShowOptions();
        RefreshPreview();
        StyleName.Focus(FocusState.Programmatic);
        StyleName.SelectAll();
        StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        foreach (var (row, token) in _subscriptions)
            row.UnregisterPropertyChangedCallback(StudioSliderRow.ValueProperty, token);
        _subscriptions.Clear();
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
        var wide = e.NewSize.Width >= 650;
        OptionsColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(Options, wide ? 1 : 0);
        Grid.SetRow(Options, wide ? 0 : 1);
        Options.Margin = wide ? new Thickness(20, 0, 0, 0) : new Thickness(0, 12, 0, 0);
    }

    private void ShowOptions()
    {
        CanvasOptions.Visibility = SectionChoice.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkOptions.Visibility = SectionChoice.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        TextOptions.Visibility = SectionChoice.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSliderChanged(DependencyObject sender, DependencyProperty property)
    {
        var slider = (StudioSliderRow)sender;
        slider.ValueText = slider == Direction ? $"{slider.Value:0.##}°" : $"{slider.Value:0.##} px";
        _sample?.Invalidate();
    }

    private void OnOverrideChanged(object sender, RoutedEventArgs e) => RefreshPreview();

    private void RefreshPreview()
    {
        var backdrop = (LookBackdrop)BackdropChoice.SelectedIndex;
        FirstColorRow.Visibility = backdrop is LookBackdrop.Solid or LookBackdrop.Gradient ? Visibility.Visible : Visibility.Collapsed;
        SecondColorRow.Visibility = Direction.Visibility = backdrop == LookBackdrop.Gradient ? Visibility.Visible : Visibility.Collapsed;
        SampleHint.Text = backdrop == LookBackdrop.Keep
            ? "The sample uses a neutral backdrop. Your current background stays in place."
            : "This sample uses no screenshots. Styles never replace an image background.";
        TextInk.IsEnabled = UseForeground.IsChecked == true;
        BoxFill.IsEnabled = UseBoxFill.IsChecked == true;
        BoxBorder.IsEnabled = UseBoxBorder.IsChecked == true;
        _sample?.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args) =>
        EditorController.DrawStyleSample(args.DrawingSession, new Size(sender.ActualWidth, sender.ActualHeight), ReadDraft());

    private void OnCancel(object sender, RoutedEventArgs e) => _finished(null);

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var style = ReadDraft();
        if (style.Marks.BoxFill is { A: 0 } || style.Marks.BoxBorder is { A: 0 })
        {
            ShowError("Choose a visible box color or turn off its override in Text.");
            return;
        }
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
            ShowError(ex.Message);
            return;
        }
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
