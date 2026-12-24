using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TinyClips.App.Controls.Studio;
using TinyClips.App.Views.Studio;
using TinyClips.Core.Studio;
using TinyClips.Core.Studio.Editing;
using TinyClips.Tools.StudioWindowCheck.Automation;
using TinyClips.Tools.StudioWindowCheck.Host;
using Windows.Foundation;
using Windows.System;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

// The annotations: the tools that add them, the lane that comes with the first and goes with the
// last, and the Annotate panel. Everything is read through UI Automation and from the project, so
// this group takes no pictures, apart from the callout shapes in both themes. What an annotation
// looks like is checked by StudioRenderCheck.
internal sealed partial class WindowChecks
{
    private const string AnnotationLane = "StudioAnnotationLane";
    private const string AnnotationList = "StudioAnnotationLayerList";
    private const string AnnotationBox = "StudioAnnotationTextBox";

    private StudioAnnotation[] AnnotationsOf(Editor editor) => OnUi(() => editor.Window.ViewModel.Annotations.ToArray());

    private int? SelectedAnnotationOf(Editor editor) => OnUi(() => editor.Window.ViewModel.SelectedAnnotationIndex);

    /// <summary>The rows of the list of annotations, top first, with a star before the selected one.</summary>
    private string AnnotationRows(Editor editor) => OnUi(() =>
    {
        Descendant<ListView>(editor.Window.Content, AnnotationList)?.UpdateLayout();
        var list = Descendant<ListView>(editor.Window.Content, AnnotationList);
        return list is null
            ? "no list"
            : string.Join(" | ", list.Items.OfType<ListViewItem>().Select(item => (ReferenceEquals(list.SelectedItem, item) ? "*" : string.Empty) + item.Content));
    });

    private void Annotations()
    {
        Timeline.Mark("16: annotations");
        _report.Check(
            "the window maps the A, C, T, H, E, B and M keys to the editor's keyboard model",
            StudioWindow.MapKey(VirtualKey.A) == StudioShortcutKey.A && StudioWindow.MapKey(VirtualKey.C) == StudioShortcutKey.C && StudioWindow.MapKey(VirtualKey.T) == StudioShortcutKey.T
                && StudioWindow.MapKey(VirtualKey.H) == StudioShortcutKey.H && StudioWindow.MapKey(VirtualKey.E) == StudioShortcutKey.E && StudioWindow.MapKey(VirtualKey.B) == StudioShortcutKey.B && StudioWindow.MapKey(VirtualKey.M) == StudioShortcutKey.M,
            $"A is {StudioWindow.MapKey(VirtualKey.A)}, C is {StudioWindow.MapKey(VirtualKey.C)}, T is {StudioWindow.MapKey(VirtualKey.T)}, H is {StudioWindow.MapKey(VirtualKey.H)}, E is {StudioWindow.MapKey(VirtualKey.E)}, B is {StudioWindow.MapKey(VirtualKey.B)}, M is {StudioWindow.MapKey(VirtualKey.M)}");
        AddingAnnotations();
        AnnotationTransformControls();
        AnnotationsAProjectAlreadyHolds();
        NewMarksTakeTheMarkDefaults();
        AnnotationClipboardActions();
        LettingGoOfTheSelectedAnnotation();
    }

    /// <summary>
    /// Esc, and a press on the preview away from the annotation, let go of the selected
    /// annotation and change nothing else. No pointer is pressed: what is checked is that the
    /// preview's border is what such a press lands on, on the picture and around it, and what
    /// the window does with that press.
    /// </summary>
    private void LettingGoOfTheSelectedAnnotation()
    {
        const string label = "Letting go of an annotation";
        if (OpenReady(NewScreenProject(label), label) is not { } editor) return;
        try
        {
            OnUi(() => editor.Window.ViewModel.AddArrowAtPlayhead());
            var selected = SelectedAnnotationOf(editor);
            var escape = Escape(editor);
            var afterEscape = SelectedAnnotationOf(editor);
            var questions = Questions(editor).Count;
            _report.Check(
                "Esc with an annotation selected lets go of it, keeps it, and leaves the editor open",
                selected == 0 && escape == StudioShortcutAction.DeselectAnnotation && afterEscape is null
                    && AnnotationsOf(editor).Length == 1 && questions == 0 && Native.Exists(editor.Handle),
                $"selected: {selected}; Esc: {escape}; then selected: {afterEscape}; annotations: {AnnotationsOf(editor).Length}; questions: {questions}");

            var (landings, letGo, again, afterPress) = OnUi(() =>
            {
                var window = editor.Window;
                var content = (FrameworkElement)window.Content;
                window.ViewModel.SelectAnnotation(0);
                content.UpdateLayout();
                var border = (Border)content.FindName("CanvasBorder");
                var host = (StudioCanvasHost)content.FindName("CanvasHost");
                var overlay = host.Children.OfType<StudioPreviewOverlay>().Single();
                var layer = (UIElement)overlay.FindName("AnnotationLayer");
                var rect = host.CanvasRect;

                // Each corner of the picture, and the margin around it.
                (string Where, UIElement From, Point At)[] points =
                [
                    ("top left of the picture", host, new Point(rect.X + 6, rect.Y + 6)),
                    ("top right of the picture", host, new Point(rect.Right - 6, rect.Y + 6)),
                    ("bottom left of the picture", host, new Point(rect.X + 6, rect.Bottom - 6)),
                    ("bottom right of the picture", host, new Point(rect.Right - 6, rect.Bottom - 6)),
                    ("margin", border, new Point(8, 8)),
                ];
                var landings = points.Select(point =>
                {
                    var at = point.From.TransformToVisual(content).TransformPoint(point.At);
                    var hits = VisualTreeHelper.FindElementsInHostCoordinates(at, content).ToList();
                    var onAnnotation = hits.Count > 0 && IsInside(hits[0], layer);
                    return (point.Where, Lands: hits.Contains(border) && !onAnnotation, Top: hits.Count > 0 ? hits[0].GetType().Name : "nothing");
                }).ToArray();
                var letGo = window.DeselectAnnotationFromPreview();
                var again = window.DeselectAnnotationFromPreview();
                return (landings, letGo, again, window.ViewModel.SelectedAnnotationIndex);
            });
            _report.Check(
                "a press on the preview away from the annotation lands on its border, which lets go of the annotation",
                landings.Count(landing => landing.Lands) >= 4 && landings[^1].Lands && letGo && !again && afterPress is null && AnnotationsOf(editor).Length == 1,
                $"{string.Join("; ", landings.Select(landing => $"{landing.Where}: {(landing.Lands ? "border" : "not the border")}, top {landing.Top}"))}; let go: {letGo}, then again: {again}; selected: {afterPress}");
        }
        finally
        {
            CloseQuietly(editor);
        }

        static bool IsInside(DependencyObject element, DependencyObject ancestor)
        {
            for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, ancestor)) return true;
            }
            return false;
        }
    }

    private void AnnotationDrag()
    {
        CheckDrag("Single recording", null);
        CheckDrag("Two-clip timeline", project =>
        {
            var root = StudioTimelineEditing.ToTimelineProject(project);
            var lane = root.Timeline!;
            return root with { Timeline = StudioTimelineEditing.Split(lane, lane.Clips[0].Id, 2)! };
        });
    }

    private void CheckDrag(string label, Func<StudioProject, StudioProject>? setup)
    {
        if (OpenReady(NewScreenProject(label, setup), label) is not { } editor) return;
        try
        {
            OnUi(() =>
            {
                var vm = editor.Window.ViewModel;
                vm.AddArrowAtPlayhead();
                editor.Window.Content.UpdateLayout();
                var grip = Descendant<FrameworkElement>(editor.Window.Content, "StudioAnnotationTipHandle");
                var start = vm.BeginAnnotationDrag(0)!;
                var left = grip is null ? double.NaN : Canvas.GetLeft(grip);
                var samples = new List<double>();
                vm.BeginGesture();
                for (var i = 1; i <= 60; i++)
                {
                    var tick = Stopwatch.GetTimestamp();
                    vm.DragAnnotation(0, start, StudioAnnotationPart.Body, i * 2, i, null);
                    editor.Window.Content.UpdateLayout();
                    samples.Add(Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                }
                var sameGrip = grip is not null && ReferenceEquals(grip,
                    Descendant<FrameworkElement>(editor.Window.Content, "StudioAnnotationTipHandle"));
                _report.Check("the same selection handle follows the annotation during drag",
                    sameGrip && Canvas.GetLeft(grip!) > left,
                    $"{label}; retained handle: {sameGrip}; 60 UI updates including layout: median {samples.Order().ElementAt(30):F2} ms, p95 {samples.Order().ElementAt(56):F2} ms");
                vm.EndGesture();
                vm.Undo();
                _report.Check("one undo returns the annotation to its original position", vm.Annotations[0] == start, "60 drag samples");
            });
            CheckLensControls(editor);
            CheckLiveSliders(editor, label);
        }
        finally
        {
            CloseQuietly(editor);
        }
    }

    private void CheckLiveSliders(Editor editor, string label)
    {
        OnUi(() =>
        {
            var vm = editor.Window.ViewModel;
            vm.AddRectangleAtPlayhead();
            vm.AnnotationShapeFilled = true;
            var root = editor.Window.Content;
            root.UpdateLayout();
            CheckSlider("StudioAnnotationScaleSlider", "Outline width", 0.5, 0.05, 50, () => vm.AnnotationScale);
            CheckSlider("StudioAnnotationShapeFillOpacitySlider", "Fill opacity", 0, 0.05, 20, () => vm.AnnotationShapeFillOpacity);
            vm.AddTextAtPlayhead();
            root.UpdateLayout();
            CheckSlider("StudioAnnotationFillOpacitySlider", "Text fill opacity", 0, 0.05, 20, () => vm.AnnotationFillOpacity);

            vm.ShowInspectorPanel(StudioInspectorPanel.Background);
            root.UpdateLayout();
            CheckSlider("StudioPaddingSlider", "Padding", 0, 0.01, 40, () => vm.CanvasPadding);
            CheckSlider("StudioGradientDirectionSlider", "Gradient direction", 0, 1, 60, () => vm.GradientDirectionDegrees);

            void CheckSlider(string id, string name, double minimum, double step, int count, Func<double> read)
            {
                if (Descendant<Slider>(root, id) is not { } slider)
                {
                    _report.Check($"{name} slider is present", false, label);
                    return;
                }

                var before = read();
                var refreshes = 0;
                var live = true;
                var samples = new List<double>();
                void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (string.IsNullOrEmpty(e.PropertyName)) refreshes++;
                }
                vm.BeginGesture();
                vm.PropertyChanged += Count;
                for (var i = 1; i <= count; i++)
                {
                    var tick = Stopwatch.GetTimestamp();
                    slider.Value = minimum + i * step;
                    root.UpdateLayout();
                    samples.Add(Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                    live &= Same(read(), minimum + i * step);
                }
                vm.PropertyChanged -= Count;
                vm.EndGesture();
                var final = read();
                vm.Undo();
                _report.Check($"{name} updates live without refreshing all bindings and undoes in one step",
                    live && refreshes == 0 && Same(final, minimum + count * step) && Same(read(), before),
                    $"{label}; live: {live}; {refreshes} full refreshes in {count} samples; median {samples.Order().ElementAt(count / 2):F2} ms, p95 {samples.Order().ElementAt((int)Math.Ceiling(count * 0.95) - 1):F2} ms");
            }
        });
    }

    private void CheckLensControls(Editor editor)
    {
        var added = Invoke(editor, "StudioAddMagnifyButton");
        var configured = SetSlider(editor, "StudioAnnotationLensZoomSlider", 2.5)
            && SetSlider(editor, "StudioAnnotationLensSizeSlider", 0.6)
            && Find(editor, "StudioAnnotationLensOpticsToggle")?.Toggle() == true;
        var lens = Until(() => AnnotationsOf(editor).Last(), a => a.GlassOptics == false, 2);
        _report.Check("Magnify controls edit a lens below the arrow",
            added && configured && lens.Kind == StudioAnnotationKinds.Magnify && Same(lens.Lens.Zoom, 2.5)
            && Same(lens.LensDiameter, 0.6) && !lens.Lens.GlassOptics && AnnotationRows(editor) == "Arrow | *Magnify · 2.5×");
        _report.Check("the lens has only a rim grip and no rotation slider",
            OnUi(() => Descendant<FrameworkElement>(editor.Window.Content, "StudioAnnotationLensRimHandle") is not null
                && Descendant<FrameworkElement>(editor.Window.Content, "StudioAnnotationRotateHandle") is null)
            && Absent(editor, "StudioAnnotationRotationSlider", 0.3));
    }

    private void AnnotationTransformControls()
    {
        var kinds = new[] { StudioAnnotationKinds.Arrow, StudioAnnotationKinds.Callout, StudioAnnotationKinds.Text,
            StudioAnnotationKinds.Rectangle, StudioAnnotationKinds.Ellipse, StudioAnnotationKinds.Redact, StudioAnnotationKinds.Emoji,
            StudioAnnotationKinds.Line, StudioAnnotationKinds.Pointer };
        var folder = NewScreenProject("Annotation transforms", project => project with
        {
            Overlays = project.Overlays with
            {
                Annotations = kinds.Select((kind, index) => new StudioAnnotation
                {
                    Id = $"transform-{index}", Kind = kind, Attach = StudioAnnotationAttach.Frame,
                    Start = 0, End = 5, Text = "Hi",
                }).ToArray(),
            },
        });
        if (OpenReady(folder, "annotation transforms") is not { } editor)
        {
            return;
        }

        for (var index = 0; index < kinds.Length; index++)
        {
            var selected = index;
            OnUi(() => editor.Window.ViewModel.SelectAnnotation(selected));
            var grips = Until(() => OnUi(() =>
                new[] { "TopLeft", "TopRight", "BottomLeft", "BottomRight", "Rotate" }.All(part =>
                    Descendant<Microsoft.UI.Xaml.FrameworkElement>(editor.Window.Content, $"StudioAnnotation{part}Handle") is not null)),
                value => value, 2);
            var slider = SetSlider(editor, "StudioAnnotationRotationSlider", 45);
            var rotation = Until(() => AnnotationsOf(editor)[selected].Rotation, value => Same(value, 45), 1.5);
            _report.Check($"{kinds[index]} has four resize grips, a rotation grip, and an accessible Rotation slider",
                grips && slider && Same(rotation, 45), $"grips {grips}; slider {slider}; rotation {rotation}");
            if (kinds[index] == StudioAnnotationKinds.Arrow)
            {
                var bent = SetSlider(editor, "StudioAnnotationCurveSlider", -0.25);
                var bend = Until(() => AnnotationsOf(editor)[selected].ArrowBend, value => Same(value, -0.25), 1.5);
                _report.Check("a rotated arrow has a bend grip and a keyboard-accessible Curve slider",
                    bent && Same(bend, -0.25) && OnUi(() =>
                        Descendant<Microsoft.UI.Xaml.FrameworkElement>(editor.Window.Content, "StudioAnnotationBendHandle") is not null));
                Invoke(editor, "StudioUndoButton");
            }
            Invoke(editor, "StudioUndoButton");
        }

        _report.Check("emoji has one Size slider and no second size choice",
            Find(editor, "StudioAnnotationScaleSlider") is { IsEnabled: true } &&
                OnUi(() => Descendant<Microsoft.UI.Xaml.FrameworkElement>(editor.Window.Content, "StudioAnnotationSizeChoice") is null),
            "the emoji size preset control is no longer present");
        CloseQuietly(editor);
    }

    private void AddingAnnotations()
    {
        if (OpenReady(NewScreenProject("Annotations"), "annotations") is not { } editor)
        {
            return;
        }

        using var heard = UiaEvents.Listen(_uia, editor.Root);
        SetSlider(editor, "StudioPlayhead", 2.0);

        _report.Check(
            "a recording without annotations has no annotation lane, the header offers the eight tools, and the Annotate panel says how to add one",
            Absent(editor, AnnotationLane, 0.5) && Find(editor, "StudioAddArrowButton") is { IsEnabled: true, Name: "Add arrow" }
                && Find(editor, "StudioAddLineButton") is { IsEnabled: true, Name: "Add line" } && Find(editor, "StudioAddTextButton") is { IsEnabled: true, Name: "Add text" }
                && Find(editor, "StudioAddPointerButton") is { IsEnabled: true, Name: "Add mouse pointer" }
                && Find(editor, "StudioAddShapeButton") is { IsEnabled: true, Name: "Add shape" }
                && Find(editor, "StudioAddRedactionButton") is { IsEnabled: true, Name: "Add redaction" } && Find(editor, "StudioAddEmojiButton") is { IsEnabled: true, Name: "Add emoji" }
                && Find(editor, "StudioAddMagnifyButton") is { IsEnabled: true, Name: "Add magnifying lens" }
                && NameOf(editor, "StudioAnnotationEmptyHint", 1) == StudioEditorText.AnnotationEmptyHint && Absent(editor, "StudioDeleteAnnotationButton", 0.3),
            $"the lane: {LaneText(editor, AnnotationLane)}; the hint: \"{NameOf(editor, "StudioAnnotationEmptyHint", 0.5)}\"");

        var toolLayout = OnUi(() =>
        {
            if (Descendant<Grid>(editor.Window.Content, "StudioAnnotationTools") is not { } grid)
            {
                return (Width: 0.0, Buttons: Array.Empty<(string Label, double X, double Y, double Width, double Height, double LabelWidth, double LabelWants, bool LabelFits)>());
            }

            grid.UpdateLayout();
            // Layout rounds a label's wanted width up to whole device pixels, so allow one of them.
            var pixel = 1 / (grid.XamlRoot?.RasterizationScale is > 0 and var scale ? scale : 1);
            var buttons = grid.Children.OfType<Button>().Select(button =>
            {
                var place = button.TransformToVisual(grid).TransformPoint(default);
                var label = (button.Content as StackPanel)?.Children.OfType<TextBlock>().SingleOrDefault();
                var labelLeft = label?.TransformToVisual(button).TransformPoint(default).X ?? -1;
                var labelFits = label is not null && labelLeft >= -0.5
                    && labelLeft + label.ActualWidth <= button.ActualWidth + 0.5
                    && label.DesiredSize.Width <= label.ActualWidth + pixel + 0.01;
                return (Label: label?.Text ?? "", X: place.X, Y: place.Y, Width: button.ActualWidth, Height: button.ActualHeight,
                    LabelWidth: label?.ActualWidth ?? 0, LabelWants: label?.DesiredSize.Width ?? 0, LabelFits: labelFits);
            }).OrderBy(tool => Math.Round(tool.Y)).ThenBy(tool => tool.X).ToArray();
            return (Width: grid.ActualWidth, Buttons: buttons);
        });
        var tools = toolLayout.Buttons;
        var toolsFit = tools.Length == 8
            && tools.All(tool => tool.Width > 0 && tool.Height > 0 && tool.X >= -0.5 && tool.X + tool.Width <= toolLayout.Width + 0.5 && tool.LabelFits)
            && tools.Take(4).All(tool => Same(tool.Y, tools[0].Y, 0.5))
            && tools.Skip(4).All(tool => Same(tool.Y, tools[4].Y, 0.5))
            && tools[4].Y >= tools[0].Y + tools[0].Height
            && Enumerable.Range(1, 3).All(index => tools[index].X >= tools[index - 1].X + tools[index - 1].Width - 0.5)
            && Enumerable.Range(0, 4).All(index => Same(tools[index].X, tools[index + 4].X, 0.5))
            && tools.Select(tool => tool.Label).SequenceEqual(["Arrow", "Line", "Text", "Pointer", "Shapes", "Redact", "Emoji", "Magnify"]);
        _report.Check(
            "the eight annotation tools fit in four columns and two rows with their labels visible, in the order they are tabbed to",
            toolsFit,
            $"grid width {toolLayout.Width:0.#}; " + string.Join("; ", tools.Select(tool =>
                $"{tool.Label} {tool.Width:0.#}x{tool.Height:0.#} at ({tool.X:0.#},{tool.Y:0.#}), label {tool.LabelWidth:0.#} of {tool.LabelWants:0.#} wanted, fits {tool.LabelFits}")));

        // A brings the lane, with the arrow selected and its panel on show.
        Timeline.Mark("16: A adds an arrow at the playhead");
        var mark = heard.Mark();
        var key = Key(editor, StudioShortcutKey.A);
        var said = Said(heard, mark, StudioEditorText.GetAnnotationAddedMessage(StudioAnnotationKinds.Arrow));
        var lane = Until(() => LaneText(editor, AnnotationLane), text => text != "empty", 2);
        var one = AnnotationsOf(editor);
        var panel = PanelShown(editor, "Annotate", 1);
        _report.Check(
            "what A runs adds an arrow at the playhead for three seconds, which brings the lane with it, selected, with the Annotate panel on show",
            key == StudioShortcutAction.AddArrow && one.Length == 1 && one[0].Kind == StudioAnnotationKinds.Arrow && Same(one[0].Start, 2) && Same(one[0].End, 5)
                && one[0].Id.Length > 0 && lane == "*" + StudioEditorText.GetAnnotationDescription(one[0]) && SelectedAnnotationOf(editor) == 0 && IsShown(panel, "Annotate"),
            $"the key ran {key}; the lane: {lane}; the panel: {PanelWords(panel)}");
        _report.Check("a screen reader is told \"Arrow added.\"", said.Said, $"sent: {said.Heard}");

        // A tool and a key add the others on top, and the list says so.
        Timeline.Mark("16: a callout from the Text tool's menu, and text by T");
        var textMenu = ToolMenu(editor, "StudioAddTextButton");
        var pointerMenu = ToolMenu(editor, "StudioAddPointerButton");
        var pressed = ChooseFromTool(editor, "StudioAddTextButton", "StudioAddCalloutButton");
        var two = Until(() => AnnotationsOf(editor).Length, count => count == 2, 1.5);
        var keyForText = Key(editor, StudioShortcutKey.T);
        var three = Until(() => AnnotationsOf(editor).Length, count => count == 3, 1.5);
        var all = AnnotationsOf(editor);
        var rows = AnnotationRows(editor);
        _report.Check(
            "the Text tool is one button with a menu of Text and Callout, and the Pointer tool a menu of its three cursors, each with a name",
            textMenu.SequenceEqual([("StudioAddPlainTextButton", "Add text"), ("StudioAddCalloutButton", "Add callout")])
                && pointerMenu.SequenceEqual([("StudioAddPointerArrowButton", "Add arrow pointer"), ("StudioAddPointerHandButton", "Add hand pointer"), ("StudioAddPointerTextButton", "Add text cursor")]),
            $"text: {string.Join(", ", textMenu)}; pointer: {string.Join(", ", pointerMenu)}");
        _report.Check(
            "the Callout choice and what T runs add on top: the last one added is selected, the lane has all three, and the list has them top first",
            pressed && two == 2 && three == 3 && keyForText == StudioShortcutAction.AddText
                && all.Select(item => item.Kind).SequenceEqual([StudioAnnotationKinds.Arrow, StudioAnnotationKinds.Callout, StudioAnnotationKinds.Text])
                && all.Select(item => item.Id).Distinct().Count() == 3 && SelectedAnnotationOf(editor) == 2 && LaneItems(editor, AnnotationLane).Count == 3
                && rows == "*Text: Your text | Callout: Your text | Arrow",
            $"pressed: {pressed}; T ran {keyForText}; {all.Length} annotations, selected {SelectedAnnotationOf(editor)}; rows: {rows}");

        EditingTheSelectedAnnotation(editor, heard);
        DeletingAnnotations(editor, heard);
        CloseQuietly(editor);
    }

    /// <summary>The ids and names of the items of a tool's menu, in order, as a screen reader meets them.</summary>
    private (string Id, string Name)[] ToolMenu(Editor editor, string toolId) => OnUi<(string Id, string Name)[]>(() =>
        Descendant<Button>(editor.Window.Content, toolId)?.Flyout is MenuFlyout menu
            ? [.. menu.Items.OfType<MenuFlyoutItem>().Select(item => (Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item), Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(item)))]
            : []);

    /// <summary>Chooses an item of a tool's menu the way a screen reader does, without opening the menu.</summary>
    private bool ChooseFromTool(Editor editor, string toolId, string itemId) => OnUi(() =>
    {
        if (Descendant<Button>(editor.Window.Content, toolId) is not { IsEnabled: true, Flyout: MenuFlyout menu }
            || menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(item => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item) == itemId) is not { IsEnabled: true } choice)
        {
            return false;
        }

        new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(choice).Invoke();
        return true;
    });

    private void EditingTheSelectedAnnotation(Editor editor, UiaEvents heard)
    {
        // Typing goes through the real box, whose change notice comes later, and is one undo step.
        Timeline.Mark("16: typing");
        var box = Find(editor, AnnotationBox);
        var typed = box?.SetValue("Hello") == true && Until(() => AnnotationsOf(editor)[2].Text, text => text == "Hello", 2) == "Hello";
        typed = typed && box?.SetValue("Hello again") == true && Until(() => AnnotationsOf(editor)[2].Text, text => text == "Hello again", 2) == "Hello again";
        var undone = Invoke(editor, "StudioUndoButton") && Until(() => AnnotationsOf(editor)[2].Text, text => text == "Your text", 2) == "Your text";
        var boxAfterUndo = Until(() => Find(editor, AnnotationBox)?.ValueText, text => text == "Your text", 2);
        var redone = Invoke(editor, "StudioRedoButton") && Until(() => AnnotationsOf(editor)[2].Text, text => text == "Hello again", 2) == "Hello again";
        _report.Check(
            "what is typed in the box reaches the selected annotation, one Undo takes back all of it and the box follows, and Redo brings it back",
            typed && undone && boxAfterUndo == "Your text" && redone && SelectedAnnotationOf(editor) == 2,
            $"typed: {typed}; undone: {undone}, the box reads \"{boxAfterUndo}\"; redone: {redone}; selected {SelectedAnnotationOf(editor)}");

        // The real controls, which hand back what they are told to show.
        Timeline.Mark("16: style and place");
        var chose = Find(editor, "StudioAnnotationStyle_Blue")?.Toggle() == true;
        var style = Until(() => AnnotationsOf(editor)[2].Style, value => value == StudioAnnotationStyle.Blue, 1.5);
        var chipOn = OnUi(() => Descendant<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>(editor.Window.Content, "StudioAnnotationStyle_Blue")?.IsChecked);
        var scaled = SetSlider(editor, "StudioAnnotationScaleSlider", 2);
        var scale = Until(() => AnnotationsOf(editor)[2].Scale, value => Same(value, 2, 1e-3), 1.5);
        _report.Check(
            "a style chip chooses the look and shows it is in use, and the Size slider changes the selected annotation",
            chose && style == StudioAnnotationStyle.Blue && chipOn == true && scaled && Same(scale, 2, 1e-3),
            $"chose {style}, the chip is on: {chipOn}; the slider was set: {scaled}; scale {scale}");

        // Colors chosen by hand are one undo step, and a style takes them back.
        OnUi(() =>
        {
            editor.Window.ViewModel.SetAnnotationFillColor(Windows.UI.Color.FromArgb(255, 1, 2, 3));
            editor.Window.ViewModel.SetAnnotationFillColor(Windows.UI.Color.FromArgb(255, 18, 171, 159));
        });
        var fill = Until(() => AnnotationsOf(editor)[2].Fill, value => value == "#12AB9F", 1.5);
        var chipOff = OnUi(() => Descendant<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>(editor.Window.Content, "StudioAnnotationStyle_Blue")?.IsChecked);
        var note = NameOf(editor, "StudioAnnotationCustomNote", 1);
        Invoke(editor, "StudioUndoButton");
        var noFill = Until(() => AnnotationsOf(editor)[2].Fill, value => value.Length == 0, 1.5);
        Invoke(editor, "StudioRedoButton");
        Until(() => AnnotationsOf(editor)[2].Fill, value => value == "#12AB9F", 1.5);
        Find(editor, "StudioAnnotationStyle_Blue")?.Toggle();
        var backToStyle = Until(() => AnnotationsOf(editor)[2].Fill, value => value.Length == 0, 1.5);
        _report.Check(
            "a color chosen by hand turns the chips off and says Custom; choosing colors is one undo step; a chip takes them back",
            fill == "#12AB9F" && chipOff == false && note == "Custom" && noFill.Length == 0 && backToStyle.Length == 0,
            $"fill {fill}; the chip is on: {chipOff}; the note: \"{note}\"; after Undo \"{noFill}\"; after the chip \"{backToStyle}\"");

        // Advanced is closed until it is asked for, and holds the rest.
        var closed = Absent(editor, "StudioAnnotationXSlider", 0.3);
        OnUi(() => Descendant<Expander>(editor.Window.Content, "StudioAnnotationAdvancedGroup")!.IsExpanded = true);
        var opened = Until(() => Find(editor, "StudioAnnotationXSlider", 0.3) is not null, found => found, 1.5);
        _report.Check("Advanced starts closed, and opening it shows the position's sliders", closed && opened, $"closed: {closed}; opened: {opened}");
        var attach = Find(editor, "StudioAnnotationAttachChoice");
        var frameChoice = Find(editor, "StudioAnnotationAttachFrame");
        var screenChoice = Find(editor, "StudioAnnotationAttachScreen");
        var initiallySelected = frameChoice?.IsSelected;
        var selectionMark = heard.Mark();
        var selectedScreen = screenChoice?.Select() == true;
        var screenAttached = Until(() => AnnotationsOf(editor)[2].Attach, value => value == StudioAnnotationAttach.Screen, 1.5);
        var selectedEvents = heard.WaitFor(selectionMark, "selected", e => e.Id == "StudioAnnotationAttachScreen", 1.5);
        var selectedFrame = frameChoice?.Select() == true;
        var frameAttached = Until(() => AnnotationsOf(editor)[2].Attach, value => value == StudioAnnotationAttach.Frame, 1.5);
        _report.Check(
            "the named Attach to control exposes its choices to a screen reader and announces selection changes",
            attach?.Name == "Attach to" && frameChoice?.Name == "Frame" && screenChoice?.Name == "Screen"
                && initiallySelected == true && selectedScreen && screenAttached == StudioAnnotationAttach.Screen
                && selectedEvents.Any(e => e.Id == "StudioAnnotationAttachScreen") && selectedFrame && frameAttached == StudioAnnotationAttach.Frame,
            $"group: \"{attach?.Name}\"; choices: \"{screenChoice?.Name}\", \"{frameChoice?.Name}\"; frame initially selected: {initiallySelected}; selected screen: {selectedScreen}, attachment: {screenAttached}, events: {string.Join(", ", selectedEvents.Select(e => e.Id))}; selected frame: {selectedFrame}, attachment: {frameAttached}; listener: {heard.Problem ?? "ready"}");
        var moved = SetSlider(editor, "StudioAnnotationXSlider", 0.25);
        var x = Until(() => AnnotationsOf(editor)[2].X, value => Same(value, 0.25, 1e-3), 1.5);
        _report.Check(
            "the Style choice and the Horizontal slider change the selected annotation",
            (int)style == 1 && moved && Same(x, 0.25, 1e-3) && Same(SliderValue(editor, "StudioAnnotationXSlider"), 0.25, 1e-3),
            $"style {style}; the slider was set: {moved}; x {x}");

        // Layers: the list's order is the drawing order, and the selection stays on the same annotation.
        Timeline.Mark("16: layers");
        var ids = AnnotationsOf(editor).Select(item => item.Id).ToArray();
        var topIsOff = Find(editor, "StudioBringAnnotationForwardButton") is { IsEnabled: false };
        var back = Invoke(editor, "StudioSendAnnotationBackButton");
        var backIds = Until(() => AnnotationsOf(editor).Select(item => item.Id).ToArray(), now => now.SequenceEqual([ids[0], ids[2], ids[1]]), 1.5);
        var rowsBack = AnnotationRows(editor);
        var undoneBack = Invoke(editor, "StudioUndoButton");
        var restored = Until(() => AnnotationsOf(editor).Select(item => item.Id).ToArray(), now => now.SequenceEqual(ids), 1.5);
        _report.Check(
            "Bring forward is off for the top one; Send back moves it under the next, the selection and the list follow it, and Undo puts it back selected",
            topIsOff && back && backIds.SequenceEqual([ids[0], ids[2], ids[1]]) && rowsBack == "Callout: Your text | *Text: Hello again | Arrow"
                && undoneBack && restored.SequenceEqual(ids) && SelectedAnnotationOf(editor) == 2,
            $"top is off: {topIsOff}; rows after Send back: {rowsBack}; after Undo selected {SelectedAnnotationOf(editor)}");

        // A drag on the preview, by what the overlay's pointer handlers call: one undo step.
        Timeline.Mark("16: dragging");
        var head0 = Playhead(editor);
        var handles = OnUi(() => editor.Window.ViewModel.AnnotationHandles.ToArray());
        var before = AnnotationsOf(editor);
        var dragged = OnUi(() =>
        {
            var viewModel = editor.Window.ViewModel;
            var start = viewModel.BeginAnnotationDrag(0)!;
            viewModel.BeginGesture();
            viewModel.DragAnnotation(0, start, TinyClips.Core.Studio.StudioAnnotationPart.Body, 100, 0);
            var move = viewModel.DragAnnotation(0, start, TinyClips.Core.Studio.StudioAnnotationPart.Body, 200, 0);
            viewModel.EndGesture();
            return move;
        });
        var after = AnnotationsOf(editor);
        var selectedThen = SelectedAnnotationOf(editor);
        Invoke(editor, "StudioUndoButton");
        var undoneDrag = Until(() => AnnotationsOf(editor)[0].X, value => Same(value, before[0].X), 1.5);
        _report.Check(
            "at the playhead the preview can take hold of all three; a drag by the shaft moves an arrow by what it was dragged, selects it, and is one undo step",
            handles.Length == 3 && handles[0].Tail is not null && handles[1].Box is not null && handles[2].Box is not null && dragged is not null
                && after[0].X > before[0].X && Same(after[0].OffsetX, before[0].OffsetX) && selectedThen == 0 && Same(undoneDrag, before[0].X) && Same(Playhead(editor), head0),
            $"{handles.Length} handles; x {before[0].X} to {after[0].X}; selected {selectedThen}; after Undo {undoneDrag}");
        OnUi(() => editor.Window.ViewModel.SelectAnnotation(2));
        Until(() => SelectedAnnotationOf(editor), index => index == 2, 1);

        // The list: reaching it changes nothing, and choosing a row selects that annotation.
        Timeline.Mark("16: the list");
        OnUi(() => editor.Window.ViewModel.SelectAnnotation(null));
        Until(() => SelectedAnnotationOf(editor), index => index is null, 1);
        var head = Playhead(editor);
        var focused = FocusOn(editor, AnnotationList);
        Thread.Sleep(200);
        var followsFocus = OnUi(() => Descendant<ListView>(editor.Window.Content, AnnotationList)?.SingleSelectionFollowsFocus);
        var stillNone = SelectedAnnotationOf(editor) is null && Same(Playhead(editor), head);
        var choseRow = Find(editor, "StudioAnnotationLayer_2")?.Select() == true;
        var chosen = Until(() => SelectedAnnotationOf(editor), index => index == 0, 1.5);
        _report.Check(
            "the keyboard focus reaching the list selects nothing and leaves the playhead; choosing its bottom row selects the bottom annotation",
            followsFocus == false && stillNone && choseRow && chosen == 0,
            $"the focus went to \"{focused}\"; selection follows the focus: {followsFocus}; nothing selected and the playhead still: {stillNone}; chose: {choseRow}, selected {chosen}");
    }

    private void DeletingAnnotations(Editor editor, UiaEvents heard)
    {
        Timeline.Mark("16: deleting");
        FocusOn(editor, "StudioPlayPauseButton");
        var mark = heard.Mark();
        var key = Key(editor, StudioShortcutKey.Delete);
        var said = Said(heard, mark, StudioEditorText.AnnotationDeletedMessage);
        var left = Until(() => AnnotationsOf(editor).Length, count => count == 2, 1.5);
        var undone = Invoke(editor, "StudioUndoButton");
        var back = Until(() => AnnotationsOf(editor).Length, count => count == 3, 1.5);
        _report.Check(
            "what Delete runs takes away the selected annotation and says so; Undo brings it back and selects nothing, as with a cut",
            key == StudioShortcutAction.RemoveSelectedAnnotation && said.Said && left == 2 && undone && back == 3 && SelectedAnnotationOf(editor) is null,
            $"Delete ran {key}, {left} left; sent: {said.Heard}; after Undo {back}, selected {SelectedAnnotationOf(editor)}");

        // With the Delete annotation button, one after the other. The last takes the lane and the list with it.
        var focusAfter = new List<string>();
        for (var count = 3; count > 0; count--)
        {
            OnUi(() => editor.Window.ViewModel.SelectAnnotation(0));
            Until(() => SelectedAnnotationOf(editor), index => index == 0, 1);
            FocusOn(editor, "StudioDeleteAnnotationButton");
            Invoke(editor, "StudioDeleteAnnotationButton");
            Until(() => AnnotationsOf(editor).Length, now => now == count - 1, 1.5);
            focusAfter.Add(Until(() => FocusedId(editor), id => id != "StudioDeleteAnnotationButton", 1));
        }

        var inPanel = focusAfter.Take(2).All(id => id is "StudioNextAnnotationButton" or "StudioPreviousAnnotationButton");
        var onRail = focusAfter[2].StartsWith(InspectorRailId, StringComparison.Ordinal);
        var laneGone = Absent(editor, AnnotationLane, 1) && LaneText(editor, AnnotationLane) == "empty";
        var hint = NameOf(editor, "StudioAnnotationEmptyHint", 1);
        _report.Check(
            "Delete annotation keeps the focus in the inspector: on a button that steps while some are left, then on the rail; the last one takes the lane with it and the panel says how to add one",
            inPanel && onRail && laneGone && hint == StudioEditorText.AnnotationEmptyHint,
            $"the focus went to: {string.Join(", ", focusAfter)}; the lane is gone: {laneGone}; the hint: \"{hint}\"");

        var lanes = Invoke(editor, "StudioUndoButton") && Until(() => LaneText(editor, AnnotationLane), text => text != "empty", 2) != "empty";
        _report.Check("Undo after the last one is deleted brings the lane back", lanes, $"the lane: {LaneText(editor, AnnotationLane)}");
    }

    /// <summary>
    /// A line, a mouse pointer and a callout added from the tools take the colors and the callout shape the project's
    /// mark defaults hold, and the callout's style choice shows that shape and switches it.
    /// </summary>
    private void NewMarksTakeTheMarkDefaults()
    {
        const string label = "New marks take the defaults";
        Timeline.Mark("16: new marks take the mark defaults");
        var folder = NewScreenProject(label, project => project with
        {
            Canvas = project.Canvas with
            {
                MarkDefaults = new StudioMarkDefaults
                {
                    Arrow = new StudioArrowMarkDefaults { Fill = "#FF0000" },
                    Line = new StudioLineMarkDefaults { Fill = "#22C55E" },
                    Pointer = new StudioPointerMarkDefaults { Fill = "#FFD500", FillOpacity = 0.85 },
                    Callout = new StudioCalloutMarkDefaults { Fill = "#0B1F3A", TextColor = "#FFFFFF", CalloutShape = StudioCalloutShape.Thought },
                },
            },
        });
        if (OpenReady(folder, label) is not { } editor) return;
        try
        {
            var added = Invoke(editor, "StudioAddLineButton")
                & ChooseFromTool(editor, "StudioAddPointerButton", "StudioAddPointerArrowButton")
                & ChooseFromTool(editor, "StudioAddTextButton", "StudioAddCalloutButton");
            var marks = Until(() => AnnotationsOf(editor), items => items.Length == 3, 2);
            var ok = added && marks.Length == 3
                && marks[0] is { Kind: StudioAnnotationKinds.Line, Fill: "#22C55E" }
                && marks[1] is { Kind: StudioAnnotationKinds.Pointer, Fill: "#FFD500", FillOpacity: { } opacity } && Same(opacity, 0.85, 1e-3)
                && marks[2] is { Kind: StudioAnnotationKinds.Callout, Fill: "#0B1F3A", TextColor: "#FFFFFF", CalloutShape: StudioCalloutShape.Thought };
            _report.Check(
                "a line, a mouse pointer and a callout added from the tools take the project's line color, pointer color and opacity, and callout colors and shape",
                ok,
                string.Join("; ", marks.Select(mark => $"{mark.Kind} fill {mark.Fill} opacity {mark.FillOpacity} text {mark.TextColor} shape {mark.CalloutShape}")));

            var shown = Find(editor, "StudioAnnotationCalloutStyleThought", 1)?.IsSelected == true;
            var switched = true;
            foreach (var (id, shape) in new[]
            {
                ("StudioAnnotationCalloutStyleThought", StudioCalloutShape.Thought),
                ("StudioAnnotationCalloutStyleOval", StudioCalloutShape.Oval),
                ("StudioAnnotationCalloutStyleRectangle", StudioCalloutShape.Rectangle),
            })
            {
                switched &= (shape == StudioCalloutShape.Thought || Find(editor, id, 1)?.Select() == true)
                    && Until(() => AnnotationsOf(editor)[2].CalloutShape, now => now == shape, 2) == shape;
                foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                {
                    OnUi(() => ((FrameworkElement)editor.Window.Content).RequestedTheme = theme);
                    Thread.Sleep(600);
                    editor.Camera.Take()?.Save(Path.Combine(_output, $"annotation-callout-{shape.ToString().ToLowerInvariant()}-{theme}.png"));
                }
            }

            OnUi(() => ((FrameworkElement)editor.Window.Content).RequestedTheme = ElementTheme.Default);
            var kept = AnnotationsOf(editor)[2] is { Kind: StudioAnnotationKinds.Callout, Text: "Your text", Fill: "#0B1F3A" };
            _report.Check(
                "the callout's style choice shows the thought bubble and switches it to an oval and a rectangle without changing its text or colors",
                shown && switched && kept && Find(editor, "StudioAnnotationCalloutStyleOval", 1)?.Name == "Oval callout",
                $"thought shown: {shown}; switched: {switched}; kept: {kept}");
        }
        finally
        {
            CloseQuietly(editor);
        }
    }

    /// <summary>
    /// A project that opens with annotations in it, one of which holds what its sliders cannot show
    /// and the other a line break written another way. All of that is allowed, and showing it is no edit.
    /// </summary>
    private void AnnotationsAProjectAlreadyHolds()
    {
        Timeline.Mark("16: a project that holds annotations");
        var folder = NewScreenProject("Annotations held", project => project with
        {
            Overlays = project.Overlays with
            {
                Annotations =
                [
                    new StudioAnnotation { Id = "a", Kind = StudioAnnotationKinds.Arrow, Start = 1, End = 3, X = -1, Y = 1.5, OffsetX = 5, OffsetY = -5 },
                    new StudioAnnotation { Id = "b", Kind = StudioAnnotationKinds.Text, Start = 2, End = 4, X = 0.5, Y = 0.5, Text = "one\r\ntwo" },
                ],
            },
        });
        if (OpenReady(folder, "annotations held") is not { } editor)
        {
            return;
        }

        var rows = Until(() => { Find(editor, AnnotationList); return AnnotationRows(editor); }, text => text == "Text: one two | Arrow", 2);
        _report.Check(
            "a project that opens with annotations has their lane and fills the list, with nothing selected",
            LaneItems(editor, AnnotationLane).Count == 2 && rows == "Text: one two | Arrow" && SelectedAnnotationOf(editor) is null,
            $"the lane: {LaneText(editor, AnnotationLane)}; rows: {rows}; selected {SelectedAnnotationOf(editor)}");

        foreach (var index in new[] { 0, 1, 0 })
        {
            OnUi(() => editor.Window.ViewModel.SelectAnnotation(index));
            Until(() => SelectedAnnotationOf(editor), selected => selected == index, 1);

            // What the text box says it has changed to comes a moment after it is given a text.
            Thread.Sleep(300);
        }

        var held = AnnotationsOf(editor);
        var canUndo = Find(editor, "StudioUndoButton", 0.5)?.IsEnabled;
        var arrow = SliderValue(editor, "StudioAnnotationXSlider");
        _report.Check(
            "selecting them edits nothing: what no slider can show stays in the project, as does the line break, and there is nothing to undo",
            canUndo == false && Same(held[0].X, -1) && Same(held[0].Y, 1.5) && Same(held[0].OffsetX, 5) && Same(held[0].OffsetY, -5) && held[1].Text == "one\r\ntwo" && Same(arrow, 0) && Same(OnUi(() => editor.Window.ViewModel.AnnotationScale), 1),
            $"Undo is on: {canUndo}; the arrow: {held[0].X}, {held[0].Y}, {held[0].OffsetX}, {held[0].OffsetY}; its slider shows {arrow}; the text has \\r\\n: {held[1].Text.Contains("\r\n", StringComparison.Ordinal)}");

        // Moving the slider is the edit that clamps what was held.
        var moved = SetSlider(editor, "StudioAnnotationXSlider", 0.25);
        var x = Until(() => AnnotationsOf(editor)[0].X, value => Same(value, 0.25, 1e-3), 1.5);
        _report.Check(
            "moving a slider is an edit, and writes what it was moved to",
            moved && Same(x, 0.25, 1e-3) && Find(editor, "StudioUndoButton", 1) is { IsEnabled: true },
            $"the slider was set: {moved}; x {x}");
        CloseQuietly(editor);
    }
}
