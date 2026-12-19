using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using TinyClips.Core.Editing;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace TinyClips.App.ScreenshotEditor;

public sealed partial class EditorInspector
{
    private readonly ScreenshotLookCatalog _catalog = App.Services.GetRequiredService<ScreenshotLookCatalog>();
    private ScreenshotLook? _editingLook;
    private bool _deletingLook;
    private bool _catalogAvailable;
    private ScreenshotLook? ActiveLook => _catalog.Looks.FirstOrDefault(l => l.Id == _controller.ActiveLookId);
    internal bool IsLooksOpen => LooksFlyout.IsOpen;

    private void AttachLooks()
    {
        _catalog.Changed += OnLooksChanged;
        _controller.LookDefaultsChanged += RefreshLookTitle;
        _controller.TextDefaultsChanged += RefreshLookTitle;
        _controller.BackgroundChanged += RefreshLookTitle;
        _controller.ImageChanged += RefreshLookTitle;
        _controller.LookApplied += (sender, args) =>
        {
            _isBrowsingBackgroundImages = false;
            SyncBackgroundControls();
            if (_controller.SelectedAnnotation is { } selected) ShowForSelection(selected);
            else ShowForTool(_controller.Tool);
            RefreshLookTitle(sender, args);
        };
    }

    internal void DetachLooks() => _catalog.Changed -= OnLooksChanged;

    private void OnLooksChanged(object? sender, EventArgs args)
    {
        RefreshLookTitle(sender, args);
        if (IsLooksOpen && LookPicker.Visibility == Visibility.Visible) ShowLookRows();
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
        LookName.Text = look?.Name ?? "Custom";
        LookModified.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(LooksButton, $"Styles, {LookName.Text}{(modified ? ", modified" : "")}");
    }

    private void OnLooksOpening(object sender, object args)
    {
        LookError.Visibility = Visibility.Collapsed;
        _catalogAvailable = TryCatalogAction(_catalog.Reload);
        ShowLookRows();
    }

    private bool TryCatalogAction(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            LookError.Text = ex is InvalidDataException ? ex.Message : $"Could not access saved styles. {ex.Message}";
            LookError.Visibility = Visibility.Visible;
            return false;
        }
    }

    private void ShowLookRows()
    {
        _editingLook = null;
        LookEditor.Visibility = Visibility.Collapsed;
        LookPicker.Visibility = Visibility.Visible;
        LookHeading.Text = "Styles";
        var enabled = _controller.CanApplyLook;
        LookHint.Text = !enabled ? "Finish the current edit before changing styles."
            : _controller.BgStyle == ExportBackgroundStyle.Image
                ? "Your image stays in place. Styles never save background images."
                : "Changes the canvas and your next mark. Existing markup stays as it is.";
        var active = ActiveLook;
        LookRows.Children.Clear();
        AddLookRow(null, active is null);
        foreach (var look in _catalog.Looks) AddLookRow(look, look.Id == active?.Id);
        var count = _controller.RestyleCount;
        RestyleButton.Content = $"Restyle existing markup ({count})";
        RestyleButton.IsEnabled = enabled && count > 0;
        SaveLookButton.IsEnabled = enabled && _catalogAvailable;
        UpdateLookButton.IsEnabled = enabled && _catalogAvailable && active is not null && _controller.IsModified(active);
    }

    private void AddLookRow(ScreenshotLook? look, bool selected)
    {
        var name = look?.Name ?? "Custom";
        var style = look?.Style ?? _controller.CaptureLookStyle();
        var keepsBackdrop = style.Canvas.Backdrop == LookBackdrop.Keep;
        var row = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
        };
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
        if (keepsBackdrop)
            label.Children.Add(new TextBlock { Text = "Keep backdrop", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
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
        AutomationProperties.SetAutomationId(button, look is null ? "EditorLookCustom" : $"EditorLook_{look.Id:N}");
        AutomationProperties.SetName(button, $"{name}{(selected ? ", selected" : "")}{(keepsBackdrop ? ", keep backdrop" : "")}");
        ToolTipService.SetToolTip(button, look is null ? "Keep current values without a saved style" : name);
        button.Click += (_, _) =>
        {
            if (!_controller.CanApplyLook) return;
            if (look is null) _controller.AssociateLook(null);
            else _controller.ApplyLook(look);
            LooksFlyout.Hide();
        };
        row.Children.Add(button);
        if (look is not null)
        {
            var rename = new MenuFlyoutItem { Text = "Rename…" };
            var delete = new MenuFlyoutItem { Text = "Delete…" };
            AutomationProperties.SetAutomationId(rename, "EditorRenameLook");
            AutomationProperties.SetAutomationId(delete, "EditorDeleteLook");
            rename.Click += (_, _) => EditLook(look, delete: false);
            delete.Click += (_, _) => EditLook(look, delete: true);
            var more = new Button
            {
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = new FontIcon { Glyph = "\uE712", FontSize = 16 },
                Flyout = new MenuFlyout { Items = { rename, delete } },
                IsEnabled = _catalogAvailable,
            };
            AutomationProperties.SetAutomationId(more, $"EditorLookMenu_{look.Id:N}");
            AutomationProperties.SetName(more, $"Manage {name}");
            ToolTipService.SetToolTip(more, $"Manage {name}");
            Grid.SetColumn(more, 1);
            row.Children.Add(more);
        }
        LookRows.Children.Add(row);
    }

    private void OnRestyleMarkup(object sender, RoutedEventArgs e)
    {
        _controller.RestyleExistingMarkup();
        LooksFlyout.Hide();
    }

    private void OnUpdateLook(object sender, RoutedEventArgs e)
    {
        if (!_controller.CanApplyLook || ActiveLook is not { } active) return;
        if (!TryCatalogAction(() => _catalog.Update(active, _controller.CaptureLookStyle()))) return;
        _controller.AssociateLook(ActiveLook);
        LooksFlyout.Hide();
    }

    private void OnSaveLookAs(object sender, RoutedEventArgs e) => EditLook(null, delete: false);

    private void EditLook(ScreenshotLook? look, bool delete)
    {
        _editingLook = look;
        _deletingLook = delete;
        LookError.Visibility = LookPicker.Visibility = Visibility.Collapsed;
        LookEditor.Visibility = Visibility.Visible;
        LookHeading.Text = delete ? "Delete style?" : look is null ? "Save current as" : "Rename style";
        LookNameInput.Visibility = delete ? Visibility.Collapsed : Visibility.Visible;
        LookNameInput.Text = look?.Name ?? "";
        LookConfirmation.Text = delete ? $"Delete “{look?.Name}”? Open screenshots keep their current style."
            : "Saves tool defaults and canvas, not the selection.";
        LookConfirmation.Visibility = !delete && look is not null ? Visibility.Collapsed : Visibility.Visible;
        ConfirmLookButton.Content = delete ? "Delete" : look is null ? "Save" : "Rename";
        if (delete) CancelLookButton.Focus(FocusState.Programmatic);
        else
        {
            LookNameInput.Focus(FocusState.Programmatic);
            LookNameInput.SelectAll();
        }
    }

    private void OnLookNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        OnConfirmLookEdit(sender, e);
    }

    private void OnCancelLookEdit(object sender, RoutedEventArgs e)
    {
        LookError.Visibility = Visibility.Collapsed;
        ShowLookRows();
        SaveLookButton.Focus(FocusState.Programmatic);
    }

    private void OnConfirmLookEdit(object sender, RoutedEventArgs e)
    {
        if (_editingLook is null && !_controller.CanApplyLook) return;
        if (TryCatalogAction(() =>
        {
            if (_editingLook is not { } look)
                _controller.AssociateLook(_catalog.Create(LookNameInput.Text, _controller.CaptureLookStyle()));
            else if (_deletingLook) _catalog.Delete(look);
            else _catalog.Rename(look, LookNameInput.Text);
        })) LooksFlyout.Hide();
    }

    // A fixed, synthetic example. No screenshot, selection, or background image is sampled.
    private static Border LookPreview(ScreenshotLookStyle style)
    {
        var (marks, canvas) = style;
        var (start, end) = ScreenshotGradientMath.Endpoints(canvas.Direction ?? 0, 88, 48);
        Brush paint = canvas.Secondary is { } second && canvas.Primary is { } first
            ? new LinearGradientBrush
            {
                StartPoint = new Point(start.X, start.Y), EndPoint = new Point(end.X, end.Y),
                GradientStops = { new GradientStop { Color = first }, new GradientStop { Color = second, Offset = 1 } },
            }
            : new SolidColorBrush(canvas.Primary ?? Color.FromArgb(32, 128, 128, 128));
        var sample = new Grid { Width = 70, Height = 30 };
        var width = Math.Clamp(marks.Width / 3, 1, 4);
        var ink = new SolidColorBrush(marks.Ink);
        sample.Children.Add(new Rectangle
        {
            Width = 18, Height = 14, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left,
            StrokeThickness = width, Stroke = ink, Fill = new SolidColorBrush(marks.Fill),
        });
        void Arrow(double thickness, Brush brush) => sample.Children.Add(new Polyline
        {
            Stroke = brush, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round,
            Points = new PointCollection { new(22, 19), new(33, 10), new(27, 10), new(33, 10), new(33, 16) },
        });
        if (marks.OutlineWidth > 0) Arrow(width + Math.Clamp(marks.OutlineWidth / 2, 1, 3), new SolidColorBrush(marks.Outline));
        Arrow(width, ink);
        TextBlock Glyph(string text, Brush color) => new()
        {
            Text = text, FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = color,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsTextScaleFactorEnabled = false,
        };
        sample.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 17, 0), Background = new SolidColorBrush(marks.BoxFill ?? Colors.Transparent),
            BorderBrush = new SolidColorBrush(marks.BoxBorder ?? Colors.Transparent),
            BorderThickness = new Thickness(marks.BoxBorder.HasValue ? 1 : 0), CornerRadius = new CornerRadius(2),
            Child = Glyph("Aa", new SolidColorBrush(marks.Foreground ?? (marks.BoxFill is { } fill
                ? TextBoxStyle.ContrastTextColor(fill, 10) : marks.Ink))),
        });
        sample.Children.Add(new Border
        {
            Width = 15, Height = 15, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Right,
            Background = ink, Child = Glyph("1", new SolidColorBrush(marks.Numeral)),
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
