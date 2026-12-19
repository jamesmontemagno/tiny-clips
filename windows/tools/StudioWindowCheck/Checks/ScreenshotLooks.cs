using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using TinyClips.App;
using TinyClips.App.Controls.Studio;
using TinyClips.App.ScreenshotEditor;
using TinyClips.App.Settings.Sections;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using TinyClips.Tools.StudioPreviewCheck;
using Windows.Foundation;
using Windows.UI;

namespace TinyClips.Tools.StudioWindowCheck.Checks;

internal sealed partial class WindowChecks
{
    private void ScreenshotLooks()
    {
        var image = Path.Combine(_services.ExportDirectory, "Look fixture.png");
        PngWriter.WriteBgra(image, Enumerable.Repeat((byte)255, 320 * 240 * 4).ToArray(), 320, 240);
        var window = OnUi(() => new ScreenshotEditorWindow(image));
        var other = OnUi(() => new ScreenshotEditorWindow(image));
        try
        {
            foreach (var editor in new[] { other, window })
            {
                OnUi(() => _services.Windows.ActivateWindow(editor));
                if (OnUi(() => editor.InitialLoad).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() != ScreenshotEditorLoadOutcome.Loaded)
                    throw new InvalidOperationException("Could not load the screenshot fixture.");
            }
            OnUi(() => CheckScreenshotLooksAsync(window, other, image)).WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        }
        finally
        {
            OnUi(window.CloseAfterOpenFailure);
            OnUi(other.CloseAfterOpenFailure);
        }
    }

    private async Task CheckScreenshotLooksAsync(ScreenshotEditorWindow window, ScreenshotEditorWindow second, string image)
    {
        static EditorController Controller(ScreenshotEditorWindow target) => (EditorController)typeof(ScreenshotEditorWindow)
            .GetField("_controller", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
        var editor = Controller(window);
        var other = Controller(second);
        var catalog = TinyClips.App.App.Services.GetRequiredService<ScreenshotLookCatalog>();
        var button = DescendantIn<DropDownButton>(window.Content, "EditorLooksButton")
            ?? throw new InvalidOperationException("The Styles picker is missing.");
        var flyout = (Flyout)button.Flyout;
        flyout.AreOpenCloseAnimationsEnabled = false;
        var white = Color.FromArgb(255, 255, 255, 255);
        var navy = Color.FromArgb(255, 12, 32, 76);
        var coral = Color.FromArgb(255, 255, 122, 107);

        async Task<T> Visible<T>(string id) where T : FrameworkElement
        {
            for (var i = 0; i < 100; i++)
            {
                await Task.Delay(15);
                if (flyout.IsOpen && DescendantIn<T>(flyout.Content, id) is { IsLoaded: true, ActualWidth: > 0 } item)
                    return item;
            }
            throw new InvalidOperationException($"Missing style control: {id} (flyout open: {flyout.IsOpen})");
        }

        async Task Activate(string id)
        {
            flyout.ShowAt(button);
            var action = await Visible<Button>(id);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClosed(object? sender, object args) => closed.TrySetResult();
            flyout.Closed += OnClosed;
            try
            {
                PressStyleButton(action);
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally { flyout.Closed -= OnClosed; }
        }

        _report.Check("a new window starts at Custom without a document edit",
            !editor.IsDirty && !editor.CanUndo && AutomationProperties.GetName(button) == "Styles, Custom");
        var inspector = (EditorInspector)((FrameworkElement)window.Content).FindName("Inspector");
        var requests = new List<Guid?>();
        inspector.ManageStylesRequested += (_, id) => requests.Add(id);
        await Activate("EditorManageStyles");
        _report.Check("an empty picker can request Settings without changing the editor",
            requests.Count == 1 && requests[0] is null && !editor.IsDirty && catalog.Looks.IsEmpty);

        var paint = new ScreenshotLookMarks(navy, 2, default, white, 0, white, null, null, null);
        var tools = ScreenshotLookTools.Default.WithPaint(paint);
        var canvas = editor.CaptureLookStyle().Canvas;
        var first = catalog.Create("Draft", new(null, canvas, tools));
        editor.SetTool(EditTool.Rectangle);
        await Activate($"EditorLook_{first.Id:N}");
        other.ApplyLook(first);
        await Activate("EditorManageStyles");
        _report.Check("Manage sends the active ID, not a copy of the screenshot or defaults",
            requests.Count == 2 && requests[1] == first.Id && editor.ActiveLookId == first.Id && !editor.IsDirty && !editor.CanUndo);
        var variants = await CheckStyleSettingsAsync(catalog, editor);
        catalog.SaveEdit(first, "Product docs", first.Style with { Canvas = canvas with { Backdrop = LookBackdrop.Solid, Primary = white } });
        var docs = catalog.Looks.Single();
        _report.Check("editing in Settings refreshes both selectors, not the screenshots",
            editor.IsModified(docs) && other.IsModified(docs) && !other.IsDirty && !other.CanUndo
            && AutomationProperties.GetName(button) == "Styles, Product docs, modified");
        await Activate("EditorLookCustom");
        var remembered = _services.Settings.ScreenshotEditorShapeDefaults;
        editor.SetTool(EditTool.Ellipse, rememberShape: false);
        editor.SelectShapeTool(ShapeKind.Rectangle);
        _report.Check("Custom detaches without resetting defaults or publishing style preferences",
            editor.ActiveLookId is null && editor.CaptureLookStyle() == first.Style
            && !editor.CanRememberPreferences && remembered == _services.Settings.ScreenshotEditorShapeDefaults);
        var demo = catalog.Create("Client demo", new(null,
            new(LookBackdrop.Gradient, coral, navy, 35, 24, 10, 5, canvas.Frame),
            tools.WithPaint(paint with { Ink = coral, Width = 7 }) with { Redaction = RedactionStyle.Pixelate, Arrow = ArrowShapeOptions.Tapered }));
        await Activate($"EditorLook_{demo.Id:N}");
        other.ApplyLook(demo);
        editor.HasPendingCrop = true;
        editor.ApplyLook(docs);
        _report.Check("a pending crop blocks a switch without clearing the draft",
            editor.HasPendingCrop && editor.CaptureLookStyle() == demo.Style);
        editor.HasPendingCrop = false;
        await Activate($"EditorLook_{docs.Id:N}");
        _report.Check("a saved zero overrides the manual background starter",
            editor.BgStyle == ExportBackgroundStyle.Solid && editor.CanvasPadding == 0 && editor.StrokeColor == navy);
        editor.SetTool(EditTool.Rectangle);
        var mark = editor.BeginAnnotation(EditTool.Rectangle, new Point(35, 30));
        editor.ApplyLook(demo);
        _report.Check("a drag blocks switching and keeps the in-flight mark",
            editor.ActiveAnnotation == mark && mark.Color == navy && mark.Thickness == 2 && editor.ActiveLookId == docs.Id);
        editor.UpdateActiveAnnotationDrag(new Point(35, 30), new Point(92, 80), false);
        editor.CommitActiveAnnotation();
        editor.SetStrokeColor(white);
        var badge = editor.AddCounterAnnotation(new Point(245, 90));
        var mask = editor.BeginAnnotation(EditTool.Redact, new Point(152, 105));
        editor.UpdateActiveAnnotationDrag(new Point(152, 105), new Point(168, 135), false);
        mask.RedactStyle = RedactionStyle.Solid;
        editor.CommitActiveAnnotation();
        editor.PlaceLens(new Point(160, 120));
        var lens = editor.Annotations[^1];
        editor.Select(mark);
        _report.Check("editing a selected mark does not modify the style", !editor.IsModified(docs));

        async Task<byte[]> Render()
        {
            using var snapshot = editor.CaptureRenderSnapshot();
            var frame = snapshot.State.Frame.ImageBounds;
            var crop = editor.AppliedCrop ?? new PixelRect(0, 0, 320, 240);
            using var result = await editor.RenderToBitmapAsync(snapshot, CancellationToken.None);
            if (frame.Width != crop.Width || frame.Height != crop.Height
                || result.PixelWidth != crop.Width + 2 * editor.CanvasPadding
                || result.PixelHeight != crop.Height + 2 * editor.CanvasPadding)
                throw new InvalidOperationException($"Unexpected export: {result.PixelWidth}x{result.PixelHeight}, card {frame}, crop {crop}, padding {editor.CanvasPadding}.");
            var pixels = new byte[result.PixelWidth * result.PixelHeight * 4];
            result.CopyToBuffer(pixels.AsBuffer());
            // Outside the opaque rectangle, but inside the lens's magnified copy of that rectangle.
            var offset = (((int)frame.Y + 120 - crop.Y) * result.PixelWidth + (int)frame.X + 171 - crop.X) * 4;
            if (BitConverter.ToUInt32(pixels, offset) != 0xff000000)
                throw new InvalidOperationException("The lens exposed masked source pixels.");
            var path = Path.Combine(_services.ExportDirectory, "Look output.png");
            await ScreenshotExportFile.WriteAsync(path,
                (temporary, token) => ScreenshotEditorWindow.EncodeBitmapToFileAsync(path, temporary, result, 1, token),
                CancellationToken.None);
            var saved = ScreenshotBackgroundDecoder.Decode(path);
            if (saved.Width != result.PixelWidth || saved.Height != result.PixelHeight || !saved.BgraPixels.SequenceEqual(pixels))
                throw new InvalidOperationException("The saved PNG differs from the bitmap rendered for Copy.");
            return pixels;
        }

        var before = await Render();
        await Activate($"EditorLook_{demo.Id:N}");
        var switched = await Render();
        _report.Check("switching via the flyout leaves the tool, selection, mixed marks and lens masks intact",
            editor.SelectedAnnotation == mark && editor.Tool == EditTool.Rectangle && editor.RestyleCount == 2
            && mark.Color == white && badge.Color == navy && mask.RedactStyle == RedactionStyle.Solid && editor.CaptureLensPreview(lens).Masks.Single() == mask.Bounds
            && switched.Length == (320 + 48) * (240 + 48) * 4);
        await Activate("EditorRestyleMarkup");
        var restyled = await Render();
        _report.Check("explicit restyle repaints just the two eligible marks",
            editor.RestyleCount == 0 && mark.Color == coral && badge.Color == coral && badge.Number == 1
            && !restyled.SequenceEqual(switched));
        editor.MoveAnnotationBy(mark, 6, 3);
        var moved = await Render();
        await editor.ApplyCropAsync(new PixelRect(10, 10, 280, 200));
        var cropped = await Render();
        catalog.Delete(demo);
        _report.Check("deleting the recipe detaches both windows without changing the crop or paint",
            editor.ActiveLookId is null && other.ActiveLookId is null && other.CaptureLookStyle() == demo.Style
            && editor.StrokeColor == coral && cropped.Length == (280 + 48) * (200 + 48) * 4);
        foreach (var step in new[] { moved, restyled, switched, before })
        {
            await editor.UndoAsync();
            _report.Check("undo reproduces the previous export", (await Render()).SequenceEqual(step));
            if (step == restyled)
            {
                using var saved = editor.CaptureRenderSnapshot();
                editor.MarkSaved(saved.Revision);
                editor.RestyleExistingMarkup();
                _report.Check("a no-op restyle leaves redo and the saved revision intact",
                    editor.CanApplyLook && editor.RestyleCount == 0 && editor.CanRedo && !editor.IsDirty);
                editor.Select(null);
                editor.SetStrokeThickness(11);
            }
            if (step == switched)
                _report.Check("undoing a restyle leaves unrelated defaults alone", editor.StrokeThickness == 11);
        }
        _report.Check("undo restores associated defaults and exact mixed colors",
            editor.StrokeColor == navy && editor.ActiveLookId == docs.Id && mark.Color == white && badge.Color == navy);
        using (var saved = editor.CaptureRenderSnapshot()) editor.MarkSaved(saved.Revision);
        editor.ApplyLook(docs);
        editor.ApplyLook(docs with { Style = docs.Style with { Tools = tools.WithPaint(paint with { Ink = white }) } });
        _report.Check("a defaults-only switch preserves redo and does not dirty", editor.CanRedo && !editor.IsDirty);
        foreach (var step in new[] { switched, restyled, moved, cropped })
        {
            await editor.RedoAsync();
            _report.Check("redo reproduces the recorded export without the recipe", (await Render()).SequenceEqual(step));
        }
        _report.Check("a deleted style stays detached and the counter sequence continues",
            editor.ActiveLookId is null && editor.StrokeColor == coral && editor.AddCounterAnnotation(new Point(130, 80)).Number == 2);
        var token = editor.BeginBackgroundSelection();
        try { await editor.ImportBackgroundAsync(image, token); }
        finally { editor.CancelBackgroundSelection(); }
        editor.ApplyLook(docs);
        _report.Check("an image background stays local while padding is applied",
            editor.CaptureLookStyle().Canvas is { Backdrop: LookBackdrop.Keep, Primary: null, Padding: 0 } && editor.HasBackgroundImage);

        other.SetTool(EditTool.Text);
        other.SetTextShape(null);
        var boxed = paint with { BoxFill = white, BoxBorder = coral };
        other.ApplyLook(docs with { Style = new(boxed, docs.Style.Canvas with { Frame = null }) });
        _report.Check("a plain default stays plain but retains compatible callout paint",
            other.TextBoxStyleDefault == TextBoxStyle.Plain && other.ArrowDefault == ArrowShapeOptions.Tapered
            && other.RedactionStyleDefault == RedactionStyle.Pixelate);
        other.SetTextShape(CalloutShape.Thought);
        _report.Check("new callouts use style swatches and automatic contrast",
            other.TextBoxStyleDefault.BackgroundColor == white && other.TextBoxStyleDefault.BorderColor == coral
            && other.TextColorDefault == TextBoxStyle.Ink);
        other.AddCounterAnnotation(new Point(50, 75));
        other.DeleteSelected();
        other.AddCounterAnnotation(new Point(45, 50));
        await other.UndoAsync();
        _report.Check("history preserves the next number even after an earlier badge was deleted",
            other.AddCounterAnnotation(new Point(55, 50)).Number == 2);
        await CheckNewMarksAsync(other, catalog.Create("Variants", variants));
    }

    private async Task CheckNewMarksAsync(EditorController editor, ScreenshotLook saved)
    {
        var recent = editor.RecentEmoji.ToArray();
        var shapes = _services.Settings.ScreenshotEditorShapeDefaults;
        var expansion = _services.Settings.ScreenshotEditorExpandCanvasForAnnotations;
        var tools = saved.Style.Tools!;
        editor.ApplyLook(saved);
        var frame = new LookFrame(ExportFramePreset.Square, ExportHorizontalAlignment.Left,
            ExportVerticalAlignment.Bottom, !expansion, BackgroundImagePlacement.Fit);
        editor.ApplyLook(saved with { Style = saved.Style with { Canvas = saved.Style.Canvas with { Frame = frame } } });
        _report.Check("canvas styles apply frame, placement and expansion", editor.CaptureLookStyle().Canvas.Frame == frame);
        await editor.UndoAsync();
        _report.Check("canvas undo restores defaults without writing global preferences",
            editor.CaptureLookStyle().Canvas.Frame == saved.Style.Canvas.Frame && editor.CaptureLookStyle().Tools == tools
            && expansion == _services.Settings.ScreenshotEditorExpandCanvasForAnnotations && recent.SequenceEqual(editor.RecentEmoji));
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            editor.SelectShapeTool(kind);
            var mark = editor.BeginAnnotation(editor.Tool, new Point(10, 15));
            _report.Check($"new {kind} uses its own width and color", mark.ShapeOutlineKind == kind
                && mark.Thickness == 10 + (int)kind && mark.Color == tools.Strokes.For(editor.Tool, kind).Ink);
            editor.CancelActiveAnnotation();
        }
        _report.Check("switching styled shapes does not publish their options", shapes == _services.Settings.ScreenshotEditorShapeDefaults);
        foreach (var tool in new[] { EditTool.Arrow, EditTool.Line, EditTool.Pen, EditTool.Redact })
        {
            editor.SetTool(tool);
            var mark = editor.BeginAnnotation(tool, new Point(11, 20));
            _report.Check($"new {tool} uses the saved defaults", tool == EditTool.Redact ? mark.RedactStyle == RedactionStyle.Solid
                : mark.Thickness == tools.Strokes.For(tool, default).Width && (tool != EditTool.Arrow || mark.Arrow == ArrowShapeOptions.Tapered));
            editor.CancelActiveAnnotation();
        }
        editor.SetTool(EditTool.Text);
        for (var i = 0; i < 4; i++)
        {
            CalloutShape? shape = i == 0 ? null : (CalloutShape)(i - 1);
            editor.Select(null);
            editor.SetTextShape(shape);
            var text = editor.TextDefault;
            var input = new AnnotationText("Hi", text.Font, text.Size, text.Color, text.Bold, text.Italic,
                text.Underline, text.Strikethrough, text.Box, shape, editor.CalloutPointerWidthDefault, text.PointerWidth.HasValue);
            _report.Check($"new text variant {i} keeps its own typography and box", text.Size == 20 + i
                && editor.TryAddTextAnnotation(new Point(145, 90), input, out _)
                && editor.Annotations[^1].TextBoxStyle == tools.Labels.For(shape).Box);
        }
        var point = new Point(130, 100);
        editor.PlaceLens(point);
        _report.Check("new lens, pointer, emoji and badge use independent sizes and appearance",
            editor.Annotations[^1].Bounds.Width == 108 && editor.AddPointerAnnotation(point).Bounds.Width == 90
            && editor.AddEmojiAnnotation(point).Text == "🚀" && editor.AddCounterAnnotation(point).SizeScale == 2);
        _report.Check("drawing and switching tools do not modify the recipe", !editor.IsModified(saved));
        editor.SetTool(EditTool.Pen);
        editor.SetStrokeThickness(19);
        editor.SetTool(EditTool.Arrow);
        _report.Check("a default on an inactive tool still counts as Modified", editor.IsModified(saved) && editor.StrokeThickness == 20);
        editor.ApplyLook(saved);
        _report.Check("reapplying restores the default without switching tools", !editor.IsModified(saved)
            && editor.Tool == EditTool.Arrow && editor.CaptureLookStyle().Tools == tools);
    }

    private static void PressStyleButton(Button action)
    {
        if (!action.IsEnabled) throw new InvalidOperationException($"Disabled style action: {AutomationProperties.GetAutomationId(action)}");
        ((IInvokeProvider)new ButtonAutomationPeer(action)).Invoke();
    }

    private async Task<ScreenshotLookStyle> CheckStyleSettingsAsync(ScreenshotLookCatalog catalog, EditorController editor)
    {
        var working = editor.CaptureLookStyle();
        var active = catalog.Looks.Single();
        var host = new Border { Width = 740 };
        var window = new Window { Content = new ScrollViewer { Content = host } };
        var timeout = TimeSpan.FromSeconds(5);
        async Task<(ScreenshotStyleEditor View, Task<Guid?> Done)> Open(ScreenshotLook? existing)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = new TaskCompletionSource<Guid?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var view = new ScreenshotStyleEditor(catalog, existing, id =>
            {
                host.Child = null;
                result.SetResult(id);
            });
            view.Loaded += (_, _) => ready.TrySetResult();
            host.Child = view;
            await ready.Task.WaitAsync(timeout);
            view.UpdateLayout();
            return (view, result.Task);
        }

        try
        {
            _services.Windows.ActivateWindow(window);
            var (view, done) = await Open(null);
            var sample = (CanvasControl)((Border)view.FindName("SampleHost")).Child;
            ComboBox Choices() => (ComboBox)view.FindName("ToolChoice");
            EditorInspector Inspector() => (EditorInspector)view.FindName("Inspector");
            T Control<T>(string name) where T : FrameworkElement => (T)Inspector().FindName(name);
            void Choose(EditTool tool)
            {
                Choices().SelectedItem = Choices().Items.OfType<ComboBoxItem>().Single(i => (EditTool)i.Tag == tool);
                view.UpdateLayout();
            }
            var initial = view.ReadDraft();
            var recent = editor.RecentEmoji.ToArray();
            _report.Check("creating a style opens Canvas with a visible sample",
                Choices().SelectedIndex == 0 && Choices().Items.Count == 11 && initial != working && sample.ActualWidth > 0 && Grid.GetColumn((StackPanel)view.FindName("Options")) == 1);
            async Task ExpectRedraw(Action change)
            {
                var drawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnDraw(CanvasControl sender, CanvasDrawEventArgs args) => drawn.TrySetResult();
                sample.Draw += OnDraw;
                try
                {
                    change();
                    await drawn.Task.WaitAsync(timeout);
                }
                finally { sample.Draw -= OnDraw; }
            }

            ColorPicker Picker(string name) => (ColorPicker)Control<SwatchColorPicker>(name).FindName("PART_Picker");
            void Width(double value) => Control<Slider>("StrokeSlider").Value = value;
            await ExpectRedraw(sample.Invalidate);
            ((TextBox)view.FindName("StyleName")).Text = "  Settings draft  ";
            await ExpectRedraw(() => Control<Slider>("PaddingSlider").Value = 40);
            await ExpectRedraw(() => Control<ComboBox>("BackgroundStyleChoice").SelectedIndex = (int)LookBackdrop.Solid);
            Control<Slider>("ShadowSlider").Value = 0;
            Choose(EditTool.Shape);
            var ink = Color.FromArgb(255, 32, 50, 99);
            await ExpectRedraw(() => Picker("AnnotationColorPicker").Color = ink);
            foreach (var kind in Enum.GetValues<ShapeKind>())
            {
                Control<ComboBox>("ShapeKindCombo").SelectedIndex = (int)kind;
                Width(10 + (int)kind);
                _report.Check($"Settings exposes fill only for closed shapes: {kind}",
                    (Control<StackPanel>("FillSection").Visibility == Visibility.Visible) == kind.IsFillable());
            }
            Choose(EditTool.Arrow);
            Control<StudioSegmented>("ArrowPresetChoice").SelectedIndex = (int)ArrowPreset.Tapered;
            await ExpectRedraw(() => Width(20));
            Choose(EditTool.Line);
            Width(3);
            Choose(EditTool.Pen);
            Width(5);
            Choose(EditTool.Text);
            var shapePicker = (StudioSegmented)Control<TextAppearancePicker>("AppearancePicker").FindName("ShapeGroup");
            var fill = Color.FromArgb(255, 247, 201, 93);
            await ExpectRedraw(() => Picker("TextBackgroundColorPicker").Color = fill);
            for (var i = 0; i < 4; i++)
            {
                shapePicker.SelectedIndex = i;
                Control<Slider>("FontSizeSlider").Value = 20 + i;
            }
            Choose(EditTool.Counter);
            Control<Slider>("NumberSizeSlider").Value = 2;
            Choose(EditTool.Pointer);
            Control<Slider>("PointerSizeSlider").Value = 90;
            Choose(EditTool.Emoji);
            Control<TextBox>("CustomEmojiBox").Text = "🚀";
            Choose(EditTool.Redact);
            Control<StudioSegmented>("RedactStyleChoice").SelectedIndex = (int)RedactionStyle.Solid;
            _report.Check("the isolated inspector has no document or catalog actions",
                Control<StackPanel>("SensitiveTextSection").Visibility == Visibility.Collapsed
                && Control<Button>("TextActionButton").Visibility == Visibility.Collapsed
                && Control<Button>("PointerPlaceAtCenterButton").Visibility == Visibility.Collapsed
                && Control<DropDownButton>("LooksButton").Visibility == Visibility.Collapsed
                && !Control<StudioSegmented>("RedactionChoice").IsEnabled);
            Choose(EditTool.Magnify);
            await ExpectRedraw(() => Control<StudioSliderRow>("LensSizeSlider").Value = 45);
            var style = view.ReadDraft();
            var tools = style.Tools!;
            _report.Check("all tool edits stay in the draft and emoji history stays private",
                style.Canvas is { Padding: 40, Backdrop: LookBackdrop.Solid, Secondary: null, Direction: null }
                && tools.Strokes.Rectangle.Ink == ink && tools.Labels.Plain.Box.BackgroundColor == fill
                && tools.Strokes.Arrow.Width == 20 && tools.Arrow == ArrowShapeOptions.Tapered
                && tools.Strokes.Line.Width == 3 && tools.Strokes.Pen.Width == 5 && tools.Counter.Scale == 2
                && tools.PointerSize == 90 && tools.Emoji == "🚀" && tools.LensSize == 45 && tools.Redaction == RedactionStyle.Solid
                && catalog.Looks.Single() == active && recent.SequenceEqual(editor.RecentEmoji));
            using var preview = new CanvasRenderTarget(sample.Device, 720, 400, 96);
            Color[] RenderSample(EditTool tool, ShapeKind kind = ShapeKind.Rectangle, CalloutShape? label = null)
            {
                using (var ds = preview.CreateDrawingSession())
                {
                    ds.Clear(default(Color));
                    EditorController.DrawStyleSample(ds, new Size(720, 400), style, tool, kind, label);
                }
                return preview.GetPixelColors();
            }
            foreach (var kind in Enum.GetValues<ShapeKind>())
            {
                var tool = kind switch { ShapeKind.Rectangle => EditTool.Rectangle, ShapeKind.Ellipse => EditTool.Ellipse, _ => EditTool.Shape };
                _report.Check($"sample uses {kind} ink", RenderSample(tool, kind).Contains(tools.Strokes.For(tool, kind).Ink));
            }
            foreach (var shape in Enum.GetValues<CalloutShape>())
                _report.Check($"callout sample draws {shape}", RenderSample(EditTool.Text, label: shape).Contains(tools.Labels.For(shape).Accent));
            _report.Check("sample uses the selected text fill and synthetic pixels for redaction",
                RenderSample(EditTool.Text).Contains(fill) && RenderSample(EditTool.Redact).Contains(Microsoft.UI.Colors.Black));
            _report.Check("canvas includes the backdrop and independent rectangle", RenderSample(EditTool.Background).Contains(ink));
            PressStyleButton((Button)view.FindName("SaveButton"));
            var id = await done.WaitAsync(timeout);
            var saved = catalog.Looks.Single(s => s.Id == id);
            _report.Check("saving publishes the trimmed name and the previewed style", saved.Name == "Settings draft" && saved.Style == style);

            host.Width = 360;
            (view, done) = await Open(saved);
            _report.Check("a narrow editor stacks the options and preserves every saved value",
                Grid.GetRow((StackPanel)view.FindName("Options")) == 1 && view.ReadDraft() == style);
            ((TextBox)view.FindName("StyleName")).Text = "Guide";
            Control<ComboBox>("BackgroundStyleChoice").SelectedIndex = (int)LookBackdrop.Keep;
            Control<Slider>("PaddingSlider").Value = 0;
            PressStyleButton((Button)view.FindName("SaveButton"));
            var renamed = await done.WaitAsync(timeout);
            var guide = catalog.Looks.Single(s => s.Id == renamed);
            _report.Check("editing keeps the ID and drops unused colors without adding padding",
                renamed == id && guide.Name == "Guide" && guide.Style.Tools == tools
                && guide.Style.Canvas is { Backdrop: LookBackdrop.Keep, Primary: null, Padding: 0 });
            (view, done) = await Open(guide);
            ((TextBox)view.FindName("StyleName")).Text = "Discard";
            Control<Slider>("PaddingSlider").Value = 25;
            PressStyleButton((Button)view.FindName("CancelButton"));
            _report.Check("cancel leaves both the catalog and the open editor untouched",
                await done.WaitAsync(timeout) is null && catalog.Looks.Contains(guide)
                && editor.ActiveLookId == active.Id && editor.CaptureLookStyle() == working && !editor.IsDirty && !editor.CanUndo);
            (view, done) = await Open(null);
            _report.Check("New always uses the starter, not the last editor or draft", view.ReadDraft() == initial);
            ((TextBox)view.FindName("StyleName")).Text = "Custom";
            PressStyleButton((Button)view.FindName("SaveButton"));
            for (int i = 0; i < 100 && ((TextBlock)view.FindName("SaveError")).Visibility == Visibility.Collapsed; i++)
                await Task.Delay(15);
            _report.Check("invalid names leave the draft open for correction", !done.IsCompleted
                && ((TextBlock)view.FindName("SaveError")).Visibility == Visibility.Visible && catalog.Looks.Contains(guide));
            PressStyleButton((Button)view.FindName("CancelButton"));
            await done.WaitAsync(timeout);
            catalog.Delete(guide);
            return guide.Style;
        }
        finally { window.Close(); }
    }
}
