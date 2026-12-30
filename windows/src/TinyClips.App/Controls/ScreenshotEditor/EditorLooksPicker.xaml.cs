using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyClips.Core.Editing;
using TinyClips.Core.Services;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>
/// The Styles drop-down in the editor's command bar: the active style, a list of saved styles with
/// previews, restyling of existing markup, and a way into Settings to manage styles.
/// </summary>
public sealed partial class EditorLooksPicker : UserControl
{
    private EditorController _controller = null!;
    private ScreenshotLookCatalog _catalog = null!;

    public EditorLooksPicker()
    {
        InitializeComponent();
        LookName.Text = AppText.Get("EditorDefault");
        LookModified.Text = AppText.Get("EditorModified");
        AutomationProperties.SetName(LooksButton, AppText.Format("EditorStyleName", LookName.Text));
    }

    internal event EventHandler<Guid?>? ManageStylesRequested;
    private ScreenshotLook? ActiveLook => _controller.ActiveLookId is { } id ? _catalog.Looks.FirstOrDefault(l => l.Id == id) : null;
    internal bool IsOpen => LooksFlyout.IsOpen;

    internal void Attach(EditorController controller)
    {
        _controller = controller;
        _catalog = App.Services.GetRequiredService<ScreenshotLookCatalog>();
        _catalog.Changed += OnLooksChanged;
        _controller.LookDefaultsChanged += RefreshLookTitle;
        _controller.BackgroundChanged += RefreshLookTitle;
        _controller.ImageChanged += RefreshLookTitle;
        _controller.LookApplied += RefreshLookTitle;
    }

    internal void Detach() => _catalog.Changed -= OnLooksChanged;

    private void OnLooksChanged(object? sender, EventArgs args)
    {
        RefreshLookTitle(sender, args);
        if (IsOpen) ShowLookRows();
    }

    private void RefreshLookTitle(object? sender, EventArgs args)
    {
        var look = ActiveLook;
        if (_controller.ActiveLookId.HasValue && look is null)
        {
            _controller.AssociateLook(null);
            return;
        }
        var modified = look is not null && _controller.IsModified(look);
        var name = look?.Name ?? (_controller.CanRememberPreferences ? AppText.Get("EditorDefault") : AppText.Get("EditorCustom"));
        if (LookName.Text == name && (LookModified.Visibility == Visibility.Visible) == modified) return;
        LookName.Text = name;
        LookModified.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(LooksButton, modified
            ? AppText.Format("EditorModifiedStyleName", name)
            : AppText.Format("EditorStyleName", name));
    }

    private void OnLooksOpening(object sender, object args)
    {
        LookError.Visibility = Visibility.Collapsed;
        try
        {
            _catalog.Reload();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            LookError.Text = ex is InvalidDataException ? ex.Message : AppText.Format("ShotToolsAccessStylesError", ex.Message);
            LookError.Visibility = Visibility.Visible;
        }
        ShowLookRows();
    }

    private void ShowLookRows()
    {
        var enabled = _controller.CanApplyLook;
        LookHint.Text = !enabled ? AppText.Get("EditorStyleBusy")
            : _controller.BgStyle == ExportBackgroundStyle.Image
                ? AppText.Get("EditorStyleImage")
                : AppText.Get("EditorStyleHint");
        var active = ActiveLook;
        LookRows.Children.Clear();
        AddLookRow(null, _controller.CanRememberPreferences, isDefault: true);
        AddLookRow(null, active is null && !_controller.CanRememberPreferences);
        foreach (var look in _catalog.Looks) AddLookRow(look, look.Id == active?.Id);
        var count = _controller.RestyleCount;
        RestyleButton.Content = AppText.Format("EditorRestyleCount", count);
        RestyleButton.IsEnabled = enabled && count > 0;
    }

    private void AddLookRow(ScreenshotLook? look, bool selected, bool isDefault = false)
    {
        var name = look?.Name ?? (isDefault ? AppText.Get("EditorDefault") : AppText.Get("EditorCustom"));
        var style = look?.Style ?? _controller.CaptureLookStyle();
        var description = isDefault ? AppText.Get("EditorDefaultHint") : look is null ? AppText.Get("EditorCustomHint") : null;
        if (isDefault)
        {
            try
            {
                style = style with { Tools = App.Services.GetRequiredService<ICaptureSettings>().ReadScreenshotEditorToolDefaults() };
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                LookError.Text = AppText.Format("ShotToolsDefaultSettingsError", ex.Message);
                LookError.Visibility = Visibility.Visible;
                return;
            }
        }
        var keepsBackdrop = style.Canvas.Backdrop == LookBackdrop.Keep;
        var modified = selected && look is not null && _controller.IsModified(look);
        var content = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(),
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };
        content.Children.Add(LookPreview(style));
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (description is not null)
            label.Children.Add(new TextBlock { Text = description, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        if (modified)
            label.Children.Add(new TextBlock { Text = AppText.Get("EditorModified"), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        if (keepsBackdrop)
            label.Children.Add(new TextBlock { Text = AppText.Get("EditorKeepBackdrop"), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        if (selected)
        {
            var check = new FontIcon { Glyph = "\uE73E", FontSize = 14 };
            Grid.SetColumn(check, 2);
            content.Children.Add(check);
        }
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6), Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = content, IsEnabled = _controller.CanApplyLook,
        };
        AutomationProperties.SetAutomationId(button, isDefault ? "EditorLookDefault" : look is null ? "EditorLookCustom" : $"EditorLook_{look.Id:N}");
        var descriptions = new List<string> { name };
        if (selected) descriptions.Add(AppText.Get("EditorSelected"));
        if (modified) descriptions.Add(AppText.Get("EditorModified"));
        if (keepsBackdrop) descriptions.Add(AppText.Get("EditorKeepBackdrop"));
        AutomationProperties.SetName(button, string.Join(", ", descriptions));
        ToolTipService.SetToolTip(button, isDefault ? AppText.Get("EditorDefaultHelp")
            : look is null ? AppText.Get("EditorCustomHelp") : name);
        button.Click += (_, _) =>
        {
            if (!_controller.CanApplyLook) return;
            if (isDefault) _controller.ApplyDefaultTools(style.Tools);
            else if (look is null) _controller.AssociateLook(null);
            else _controller.ApplyLook(look);
            LooksFlyout.Hide();
        };
        LookRows.Children.Add(button);
    }

    private void OnRestyleMarkup(object sender, RoutedEventArgs e)
    {
        _controller.RestyleExistingMarkup();
        LooksFlyout.Hide();
    }

    private void OnManageStyles(object sender, RoutedEventArgs e)
    {
        LooksFlyout.Hide();
        ManageStylesRequested?.Invoke(this, ActiveLook?.Id);
    }

    private static Border LookPreview(ScreenshotLookStyle style)
    {
        var canvas = style.Canvas;
        var tools = style.Tools;
        var rectangle = tools.Strokes.Rectangle;
        var arrow = tools.Strokes.Arrow;
        var text = tools.Labels.Plain;
        var (start, end) = ScreenshotGradientMath.Endpoints(canvas.Direction ?? 0, 88, 48);
        Brush paint = canvas.Secondary is { } second && canvas.Primary is { } first
            ? new LinearGradientBrush
            {
                StartPoint = new Point(start.X, start.Y), EndPoint = new Point(end.X, end.Y),
                GradientStops = { new GradientStop { Color = first }, new GradientStop { Color = second, Offset = 1 } },
            }
            : new SolidColorBrush(canvas.Primary ?? Color.FromArgb(32, 128, 128, 128));
        var sample = new Grid { Width = 70, Height = 30 };
        var width = Math.Clamp(rectangle.Width / 3, 1, 4);
        static Brush Paint(Color color, AnnotationGradient? gradient, PointD from, PointD to, double thickness = 0)
        {
            if (gradient is null) return new SolidColorBrush(color);
            var brush = SwatchColorPicker.GradientBrush(gradient, color.A);
            SwatchColorPicker.PositionGradient(brush, gradient, from, to, thickness);
            return brush;
        }
        sample.Children.Add(new Rectangle
        {
            Width = 18, Height = 14, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left,
            StrokeThickness = width,
            Stroke = Paint(rectangle.Ink, rectangle.StrokeGradient ?? rectangle.Gradient?.Expand(), default, new(18, 14)),
            Fill = Paint(rectangle.VisibleFill, rectangle.FillGradient, default, new(18, 14)),
        });
        void Arrow(double thickness, Brush brush) => sample.Children.Add(new Polyline
        {
            Stroke = brush, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round,
            Points = new PointCollection { new(22, 19), new(33, 10), new(27, 10), new(33, 10), new(33, 16) },
        });
        width = Math.Clamp(arrow.Width / 3, 1, 4);
        if (arrow.OutlineWidth > 0) Arrow(width + Math.Clamp(arrow.OutlineWidth / 2, 1, 3), new SolidColorBrush(arrow.Outline));
        Arrow(width, Paint(arrow.Ink, arrow.StrokeGradient ?? arrow.Gradient?.Expand(), new(22, 19), new(33, 10), width));
        TextBlock Glyph(string text, Brush color) => new()
        {
            Text = text, FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = color,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsTextScaleFactorEnabled = false,
        };
        sample.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 17, 0), Background = new SolidColorBrush(text.Box.BackgroundColor),
            BorderBrush = new SolidColorBrush(text.Box.BorderColor),
            BorderThickness = new Thickness(text.Box.BorderWidth > 0 ? 1 : 0), CornerRadius = new CornerRadius(2),
            Child = Glyph("Aa", new SolidColorBrush(text.Color)),
        });
        sample.Children.Add(new Border
        {
            Width = 15, Height = 15, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Right,
            Background = new SolidColorBrush(tools.Counter.Ink), Child = Glyph("1", new SolidColorBrush(tools.Counter.Numeral)),
        });
        var inset = 1 + Math.Min(6, canvas.Padding / 10);
        var radius = new CornerRadius(Math.Min(7, canvas.Corners / 4));
        var swatch = new Grid();
        if (canvas.Shadow > 0)
            swatch.Children.Add(new Border
            {
                Margin = new Thickness(inset, inset + 2, inset, inset - 1), CornerRadius = radius,
                Background = new SolidColorBrush(Color.FromArgb((byte)(50 + canvas.Shadow * 3), 0, 0, 0)),
            });
        swatch.Children.Add(new Border { Margin = new Thickness(inset), Background = new SolidColorBrush(Colors.White),
            CornerRadius = radius, Child = sample });
        return new Border { Background = paint, Width = 88, Height = 48, CornerRadius = new CornerRadius(5), Child = swatch };
    }
}
