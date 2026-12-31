using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using TinyClips.Core.Editing;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>The vertical tool rail. Owns nothing but its own toggle buttons — every click just
/// tells the shared <see cref="EditorController"/> which tool is active.</summary>
public sealed partial class EditorToolbar : UserControl
{
    private EditorController _controller = null!;
    internal enum ImageSourceKind { File, Clipboard, Capture }
    internal event EventHandler<ImageSourceKind>? ImageRequested;
    internal bool CanCaptureImage { set => CaptureImageItem.IsEnabled = value; }

    private void OnImageClick(object sender, RoutedEventArgs e)
    {
        ToolImage.IsChecked = _controller.Tool == EditTool.Image;
        ImageFlyout.ShowAt(ToolImage);
    }
    private void OnChooseImage(object sender, RoutedEventArgs e) => ImageRequested?.Invoke(this, ImageSourceKind.File);
    private void OnClipboardImage(object sender, RoutedEventArgs e) => ImageRequested?.Invoke(this, ImageSourceKind.Clipboard);
    private void OnCaptureImage(object sender, RoutedEventArgs e) => ImageRequested?.Invoke(this, ImageSourceKind.Capture);

    public EditorToolbar()
    {
        InitializeComponent();
        foreach (var (button, tool) in ToolButtons())
        {
            AutomationProperties.SetName(button, ToolName(tool));
        }
    }

    internal static string ToolName(EditTool tool) => tool switch
    {
        EditTool.Select => AppText.Get("EditorSelectMove"),
        EditTool.Background => AppText.Get("EditorBackground"),
        EditTool.Crop => AppText.Get("EditorCrop"),
        EditTool.Arrow => AppText.Get("EditorArrow"),
        EditTool.Line => AppText.Get("EditorLine"),
        EditTool.Pen => AppText.Get("EditorDraw"),
        EditTool.Text => AppText.Get("EditorText"),
        EditTool.Counter => AppText.Get("EditorBadge"),
        EditTool.Emoji => AppText.Get("EditorEmoji"),
        EditTool.Image => AppText.Get("ShotImageTool"),
        EditTool.Pointer => AppText.Get("EditorPointer"),
        EditTool.Magnify => AppText.Get("EditorMagnify"),
        EditTool.Spotlight => AppText.Get("EditorSpotlight"),
        EditTool.Redact => AppText.Get("EditorRedact"),
        _ => AppText.Get("EditorTool"),
    };

    internal static string ShapeName(ShapeKind kind) => kind switch
    {
        ShapeKind.Rectangle => AppText.Get("EditorRectangle"),
        ShapeKind.Ellipse => AppText.Get("EditorEllipse"),
        ShapeKind.Star => AppText.Get("EditorStar"),
        ShapeKind.Triangle => AppText.Get("EditorTriangle"),
        ShapeKind.Diamond => AppText.Get("EditorDiamond"),
        ShapeKind.Polygon => AppText.Get("EditorPolygon"),
        ShapeKind.Heart => AppText.Get("EditorHeart"),
        ShapeKind.Checkmark => AppText.Get("EditorCheckmark"),
        ShapeKind.XMark => AppText.Get("EditorXMark"),
        _ => kind.DisplayName(),
    };

    internal void Attach(EditorController controller)
    {
        _controller = controller;
        _controller.ToolChanged += (_, tool) => SyncCheckedState(tool);
        _controller.ShapeDefaultsChanged += (_, _) => SyncShapeIcon();
        _controller.LookApplied += (_, _) => SyncShapeIcon();
        BuildShapeGrid();
        SyncCheckedState(controller.Tool);
    }

    private void BuildShapeGrid()
    {
        var kinds = Enum.GetValues<ShapeKind>();
        for (var i = 0; i < kinds.Length; i++)
        {
            var kind = kinds[i];
            var name = ShapeName(kind);
            var button = new Button
            {
                MinWidth = 76,
                Height = 64,
                Padding = new Thickness(4),
                Tag = kind,
                Content = new StackPanel
                {
                    Spacing = 4,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        ShapeIcon.Create(kind, ShapeOptions.Default, 20),
                        new TextBlock
                        {
                            Text = name,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                        },
                    },
                },
            };
            AutomationProperties.SetAutomationId(button, $"EditorShape{kind}");
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, ShapeTooltip(kind));
            button.Click += OnShapeChoiceClick;
            Grid.SetColumn(button, i % 3);
            Grid.SetRow(button, i / 3);
            ShapeGrid.Children.Add(button);
        }
    }

    private static string ShapeTooltip(ShapeKind kind) => kind switch
    {
        ShapeKind.Rectangle => $"{ShapeName(kind)} (R)",
        ShapeKind.Ellipse => $"{ShapeName(kind)} (O)",
        _ => ShapeName(kind),
    };

    private void OnShapeToolClick(object sender, RoutedEventArgs e)
    {
        if (_controller.Tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape)
        {
            ToolShape.IsChecked = true;
            ShowShapeFlyout();
            return;
        }

        _controller.SelectShapeTool(_controller.LastShapeKind);
    }

    internal void ShowShapeFlyout() => ShapeFlyout.ShowAt(ToolShape);

    private void OnShapeChoiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ShapeKind kind })
        {
            ShapeFlyout.Hide();
            _controller.SelectShapeTool(kind);
        }
    }

    private void SyncShapeIcon()
    {
        var kind = _controller.CurrentShapeKind;
        ShapeToolIcon.Child = ShapeIcon.Create(kind, _controller.ShapeOptionsDefault);
        var name = AppText.Format("EditorShapeAccessible", ShapeName(kind));
        AutomationProperties.SetName(ToolShape, name);
        foreach (var child in ShapeGrid.Children)
        {
            if (child is Button { Tag: ShapeKind choice } button)
            {
                button.Style = choice == kind
                    ? (Style)Application.Current.Resources["AccentButtonStyle"]
                    : null;
            }
        }
    }

    private void OnToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<EditTool>(tag, out var tool))
        {
            _controller.SetTool(tool);
        }
    }

    private void SyncCheckedState(EditTool tool)
    {
        foreach (var (button, value) in ToolButtons())
        {
            button.IsChecked = value == tool;
        }
        ToolShape.IsChecked = tool is EditTool.Rectangle or EditTool.Ellipse or EditTool.Shape;
        SyncShapeIcon();
    }

    private IEnumerable<(ToggleButton Button, EditTool Tool)> ToolButtons()
    {
        yield return (ToolSelect, EditTool.Select);
        yield return (ToolBackground, EditTool.Background);
        yield return (ToolCrop, EditTool.Crop);
        yield return (ToolArrow, EditTool.Arrow);
        yield return (ToolLine, EditTool.Line);
        yield return (ToolPen, EditTool.Pen);
        yield return (ToolText, EditTool.Text);
        yield return (ToolCounter, EditTool.Counter);
        yield return (ToolEmoji, EditTool.Emoji);
        yield return (ToolImage, EditTool.Image);
        yield return (ToolPointer, EditTool.Pointer);
        yield return (ToolMagnify, EditTool.Magnify);
        yield return (ToolSpotlight, EditTool.Spotlight);
        yield return (ToolRedact, EditTool.Redact);
    }
}
