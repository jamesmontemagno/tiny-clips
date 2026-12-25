using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App;
using TinyClips.Tools.StudioPreviewCheck;
using TinyClips.Tools.StudioWindowCheck.Capture;
using WinRT.Interop;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// The screenshot editor's command bar: the output size, Styles, the AppBarButtons, Save and More
// share one centre line and one height, in each theme and at the editor's smallest width and a
// wide one, and More is a bare ellipsis.
internal sealed partial class WindowChecks
{
    private const double BarTolerance = 0.5;
    private static readonly string[] BarPartNames = ["Size", "Styles", "Undo", "Redo", "Delete", "Reset", "Copy", "Save", "More"];

    private void ScreenshotCommandBar()
    {
        var image = Path.Combine(_services.ExportDirectory, "Command bar fixture.png");
        PngWriter.WriteBgra(image, Enumerable.Repeat((byte)255, 1280 * 720 * 4).ToArray(), 1280, 720);
        var window = OnUi(() => new ScreenshotEditorWindow(image));
        var handle = OnUi(() => WindowNative.GetWindowHandle(window));
        WindowCamera? camera = null;
        try
        {
            OnUi(() => _services.Windows.ActivateWindow(window));
            if (OnUi(() => window.InitialLoad).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() != ScreenshotEditorLoadOutcome.Loaded)
                throw new InvalidOperationException("Could not load the screenshot fixture.");
            camera = new WindowCamera(handle);

            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                foreach (var (width, squeezed) in new[] { (1100, 0.0), (760, 0.0), (1100, 430.0) })
                {
                    var label = $"{theme} theme, window {width} dip wide{(squeezed > 0 ? $", bar squeezed to {squeezed:0}" : string.Empty)}";
                    var before = camera.Take()?.Serial ?? 0;
                    OnUi(() => ArrangeCommandBar(window, theme, width, squeezed));
                    Thread.Sleep(900);
                    var parts = OnUi(() => MeasureCommandBar(window));
                    Shot? shot = null;
                    for (var attempt = 0; attempt < 30 && (shot is null || shot.Serial <= before); attempt++)
                    {
                        Thread.Sleep(100);
                        shot = camera.Take();
                    }

                    shot?.Save(Path.Combine(_output, $"screenshot-command-bar-{theme}-{width}{(squeezed > 0 ? "-squeezed" : string.Empty)}.png"));
                    CheckCommandBarParts(label, parts, width > 760 && squeezed == 0);
                }
            }

            foreach (var (fromOverflow, width, squeezed) in new[] { (false, 1100, 0.0), (true, 1100, 430.0) })
            {
                OnUi(() => ArrangeCommandBar(window, ElementTheme.Light, width, squeezed));
                Thread.Sleep(900);
                var opened = OnUi(() => OpenMoreMenuAsync(window, fromOverflow)).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
                _report.Check($"More opens its menu with its Delete screenshot item {(fromOverflow ? "from the bar's overflow" : "from the bar")}", opened.Shown, opened.Detail);
            }
        }
        finally
        {
            camera?.Dispose();
            OnUi(window.CloseAfterOpenFailure);
        }
    }

    private static void ArrangeCommandBar(ScreenshotEditorWindow window, ElementTheme theme, int width, double squeezedTo)
    {
        var root = (FrameworkElement)window.Content;
        root.RequestedTheme = theme;
        var scale = root.XamlRoot.RasterizationScale;
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Round(width * scale), (int)Math.Round(720 * scale)));
        var bar = (CommandBar)root.FindName("EditorCommands");
        bar.HorizontalAlignment = squeezedTo > 0 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        bar.Width = squeezedTo > 0 ? squeezedTo : double.NaN;
        root.UpdateLayout();
    }

    private sealed record BarPart(string Name, Windows.Foundation.Rect Bounds, bool InOverflow, bool HasLabel, bool HasChevron, bool HasEllipsis, string Name2, object? ToolTip, string LabelParts = "");

    // Overflowed commands drop out of the page's name scope, so look them up in the bar itself.
    private static FrameworkElement? FindBarCommand(CommandBar bar, string automationId, out ICommandBarElement? item)
    {
        foreach (var command in bar.PrimaryCommands)
        {
            item = command;
            if (command is DependencyObject own && AutomationProperties.GetAutomationId(own) == automationId)
            {
                return command as FrameworkElement;
            }

            if (command is AppBarElementContainer { Content: FrameworkElement inner } && AutomationProperties.GetAutomationId(inner) == automationId)
            {
                return inner;
            }
        }

        item = null;
        return null;
    }

    private static async Task<(bool Shown, string Detail)> OpenMoreMenuAsync(ScreenshotEditorWindow window, bool fromOverflow)
    {
        var root = (FrameworkElement)window.Content;
        var bar = (CommandBar)root.FindName("EditorCommands");
        if (fromOverflow)
        {
            bar.IsOpen = true;
            await Task.Delay(700);
        }

        var more = FindBarCommand(bar, "EditorMoreButton", out var item) as AppBarButton;
        if (more is null || item is null || item.IsInOverflow != fromOverflow)
        {
            return (false, $"More is {(more is null ? "missing" : item?.IsInOverflow == true ? "in the overflow" : "in the bar")}, expected {(fromOverflow ? "the overflow" : "the bar")}");
        }

        var flyout = (MenuFlyout)more.Flyout;
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(more);
        var expand = peer.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
        var invoke = peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        if (expand is null && invoke is null)
        {
            return (false, "More exposes neither Invoke nor ExpandCollapse");
        }

        if (invoke is not null)
        {
            invoke.Invoke();
        }
        else
        {
            expand!.Expand();
        }

        await Task.Delay(700);
        var delete = flyout.Items.OfType<MenuFlyoutItem>().FirstOrDefault(entry => AutomationProperties.GetAutomationId(entry) == "EditorDeleteScreenshotButton");
        var shown = flyout.IsOpen && delete is { IsLoaded: true, ActualWidth: > 0 };
        var detail = $"invoke {invoke is not null}, expand/collapse {expand is not null}, menu open {flyout.IsOpen}, delete item shown {shown}";
        flyout.Hide();
        bar.IsOpen = false;
        await Task.Delay(200);
        return (shown, detail);
    }

    private static List<BarPart> MeasureCommandBar(ScreenshotEditorWindow window)
    {
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var bar = (CommandBar)root.FindName("EditorCommands");
        var parts = new List<BarPart>();

        foreach (var name in BarPartNames)
        {
            FrameworkElement? element = name switch
            {
                "Size" => DescendantIn<Button>(root, "EditorOutputScaleButton"),
                "Styles" => DescendantIn<DropDownButton>(root, "EditorLooksButton"),
                _ => FindBarCommand(bar, "Editor" + name + "Button", out _),
            };
            if (element is null)
            {
                continue;
            }

            FindBarCommand(bar, "Editor" + name + "Button", out var item);
            var inOverflow = item is { IsInOverflow: true };
            var visible = new List<FrameworkElement>();
            Collect(element, visible);
            // An AppBarButton draws its hover rect on an inner border; everything else fills its own bounds.
            var drawn = visible.OfType<Border>().FirstOrDefault(border => border.Name == "AppBarButtonInnerBorder") ?? element;
            var bounds = inOverflow || drawn.ActualWidth <= 0
                ? default
                : drawn.TransformToVisual(bar).TransformBounds(new(0, 0, drawn.ActualWidth, drawn.ActualHeight));
            // FontIcon renders its glyph through a TextBlock; only readable text counts as a label.
            var labels = visible.OfType<TextBlock>().Where(e => IsShown(e, element) && e.Text.Any(character => character is < '\uE000' or > '\uF8FF') && !string.IsNullOrWhiteSpace(e.Text)).ToList();
            var hasLabel = labels.Count > 0;
            var rootGrid = visible.OfType<Grid>().FirstOrDefault(grid => grid.Name == "Root");
            var labelParts = string.Join(", ", labels.Select(e => $"'{e.Name}' \"{e.Text}\" {e.ActualWidth:0}x{e.ActualHeight:0}"))
                + $" button {element.ActualWidth:0.#}x{element.ActualHeight:0.#} MinWidth {element.MinWidth} Width {element.Width}, Root {rootGrid?.ActualWidth:0.#} MinWidth {rootGrid?.MinWidth}";
            var hasChevron = visible.Any(e => e is FontIcon { Glyph: "\uE70D" } && IsShown(e, element));
            var hasEllipsis = visible.Any(e => e is FontIcon { Glyph: "\uE712" } && IsShown(e, element));
            parts.Add(new BarPart(name, bounds, inOverflow, hasLabel, hasChevron, hasEllipsis, AutomationProperties.GetName(element), ToolTipService.GetToolTip(element), labelParts));
        }

        var barVisuals = new List<FrameworkElement>();
        Collect(bar, barVisuals);
        // The CommandBar's own "…" button is a template Button, not an ICommandBarElement.
        var overflowButton = barVisuals.OfType<Button>().FirstOrDefault(button => button is not ICommandBarElement && button.Name == "MoreButton" && IsShown(button, bar));
        if (overflowButton is not null)
        {
            var drawnOverflow = barVisuals.Where(element => element.Name == "ContentPresenter" && IsInside(element, overflowButton)).FirstOrDefault() ?? overflowButton;
            parts.Add(new BarPart("Overflow", drawnOverflow.TransformToVisual(bar).TransformBounds(new(0, 0, drawnOverflow.ActualWidth, drawnOverflow.ActualHeight)), false, false, false, false, string.Empty, null));
        }

        return parts;

        // Collapsed template parts keep a stale size, so a part only counts when it and every ancestor up to the root is shown.
        static bool IsShown(FrameworkElement node, DependencyObject root)
        {
            for (DependencyObject? current = node; current is not null; current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
            {
                if (current is UIElement { Visibility: Visibility.Collapsed } or UIElement { Opacity: 0 })
                {
                    return false;
                }

                if (ReferenceEquals(current, root))
                {
                    break;
                }
            }

            return node.ActualWidth > 0;
        }

        static bool IsInside(DependencyObject node, DependencyObject ancestor)
        {
            for (var current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node); current is not null; current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
            {
                if (ReferenceEquals(current, ancestor))
                {
                    return true;
                }
            }

            return false;
        }

        static void Collect(DependencyObject node, List<FrameworkElement> into)
        {
            var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var index = 0; index < count; index++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, index);
                if (child is FrameworkElement element)
                {
                    into.Add(element);
                }

                Collect(child, into);
            }
        }
    }

    private void CheckCommandBarParts(string label, List<BarPart> parts, bool wide)
    {
        var inBar = parts.Where(part => !part.InOverflow && part.Bounds.Width > 0).ToList();
        string Row(BarPart part) => part.InOverflow
            ? $"{part.Name}: overflow"
            : $"{part.Name}: y {part.Bounds.Y:0.##}-{part.Bounds.Bottom:0.##} h {part.Bounds.Height:0.##} centre {part.Bounds.Y + part.Bounds.Height / 2:0.##}, x {part.Bounds.X:0.#}-{part.Bounds.Right:0.#}";
        var numbers = string.Join("; ", parts.Select(Row));
        _report.Note($"{label}: {numbers}");

        var size = inBar.FirstOrDefault(part => part.Name == "Size");
        var styles = inBar.FirstOrDefault(part => part.Name == "Styles");
        var save = inBar.FirstOrDefault(part => part.Name == "Save");
        var more = inBar.FirstOrDefault(part => part.Name == "More");
        var overflow = inBar.FirstOrDefault(part => part.Name == "Overflow");
        var commands = inBar.Where(part => part.Name is "Undo" or "Redo" or "Delete" or "Reset" or "Copy").ToList();

        _report.Check(wide
                ? $"{label}: the output size, Styles, the AppBarButtons, Save and More are all in the bar"
                : $"{label}: the output size, Styles and Save stay in the bar, and More is in it or behind the bar's own overflow button",
            size is not null && styles is not null && save is not null
            && (wide ? BarPartNames.All(name => inBar.Any(part => part.Name == name)) && overflow is null : more is not null || overflow is not null),
            numbers);

        var centres = inBar.Select(part => part.Bounds.Y + part.Bounds.Height / 2).ToList();
        var heights = inBar.Select(part => part.Bounds.Height).ToList();
        _report.Check($"{label}: everything in the command bar shares one vertical centre (within {BarTolerance} px)",
            centres.Count > 1 && centres.Max() - centres.Min() <= BarTolerance,
            $"spread {(centres.Count > 0 ? centres.Max() - centres.Min() : 0):0.##} px: {numbers}");
        _report.Check($"{label}: everything in the command bar is as tall as the AppBarButtons (within {BarTolerance} px)",
            heights.Count > 1 && heights.Max() - heights.Min() <= BarTolerance,
            $"spread {(heights.Count > 0 ? heights.Max() - heights.Min() : 0):0.##} px: {numbers}");

        _report.Check($"{label}: the output size comes first, then Styles, then the commands, and Save is at the right end (More after it when it is in the bar)",
            size is not null && styles is not null && save is not null
            && styles.Bounds.X >= size.Bounds.Right - 1
            && commands.All(command => command.Bounds.X >= styles.Bounds.Right - 1 && save.Bounds.X >= command.Bounds.Right - 1)
            && (more is null || more.Bounds.X >= save.Bounds.Right - 1)
            && (overflow is null || overflow.Bounds.X >= save.Bounds.Right - 1),
            numbers);

        var moreAll = parts.FirstOrDefault(part => part.Name == "More");
        if (moreAll is { InOverflow: false })
        {
            _report.Note($"{label}: More metrics: {moreAll.LabelParts}");
        }

        if (moreAll is not null)
        {
            _report.Check($"{label}: More is a bare ellipsis named More with a tooltip, with no text and no chevron",
                moreAll is { Name2: "More" } && moreAll.ToolTip is string tip && tip.Contains("More")
                && (moreAll.InOverflow || moreAll is { HasLabel: false, HasChevron: false, HasEllipsis: true }),
                $"in overflow {moreAll.InOverflow}, label {moreAll.HasLabel}, chevron {moreAll.HasChevron}, ellipsis {moreAll.HasEllipsis}, name \"{moreAll.Name2}\", tooltip \"{moreAll.ToolTip}\", label parts [{moreAll.LabelParts}]");
        }
    }
}
