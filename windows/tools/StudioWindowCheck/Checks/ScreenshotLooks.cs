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
            OnUi(() => CheckScreenshotTopBarAsync(window)).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        }
        finally
        {
            OnUi(window.CloseAfterOpenFailure);
            OnUi(other.CloseAfterOpenFailure);
        }
    }

    private async Task CheckScreenshotTopBarAsync(ScreenshotEditorWindow window)
    {
        var root = (FrameworkElement)window.Content;
        var scale = root.XamlRoot.RasterizationScale;
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Round(760 * scale), (int)Math.Round(720 * scale)));
        await Task.Delay(600);
        root.UpdateLayout();
        var bar = (CommandBar)root.FindName("EditorCommands");
        var styles = DescendantIn<DropDownButton>(root, "EditorLooksButton");
        var save = DescendantIn<DropDownButton>(root, "EditorSaveButton");
        var more = FindBarCommand(bar, "EditorMoreButton", out var moreItem) as AppBarButton;
        var output = DescendantIn<Button>(root, "EditorOutputScaleButton");
        _report.Check("the top bar has the output size, Styles and Save as drop-downs, an icon-only More menu button and no Close button",
            styles is not null && save is not null && more is not null && output is not null
            && DescendantIn<FrameworkElement>(root, "EditorCloseButton") is null
            && bar.Content is DependencyObject content && DescendantIn<FrameworkElement>(content, "EditorLooksButton") is not null
            && new[] { save, styles }.All(button => FrameworkElementAutomationPeer.CreatePeerForElement(button)
                .GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider && button.IsTabStop && button.Flyout is not null)
            && more.Flyout is MenuFlyout && more.LabelPosition == CommandBarLabelPosition.Collapsed
            && FrameworkElementAutomationPeer.CreatePeerForElement(more).GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider);
        if (styles is null || save is null || more is null || output is null) return;

        Rect Bounds(FrameworkElement element) => element.TransformToVisual(bar).TransformBounds(new(0, 0, element.ActualWidth, element.ActualHeight));
        var parts = new FrameworkElement[] { styles, output, save }.Select(Bounds).OrderBy(bounds => bounds.X).ToArray();
        var fits = parts.All(bounds => bounds.Width > 0 && bounds.X >= -1 && bounds.Right <= bar.ActualWidth + 1)
            && parts.Zip(parts.Skip(1)).All(pair => pair.Second.X >= pair.First.Right - 1);
        _report.Check("at the editor's minimum width the output size, Styles and Save fit side by side in the primary bar, and More stays on the bar or behind its overflow button",
            fits && !((ICommandBarElement)save.Parent).IsInOverflow && (moreItem?.IsInOverflow != false || Bounds(more).Right <= bar.ActualWidth + 1)
            && styles.ActualHeight > 0 && Math.Abs(styles.ActualHeight - save.ActualHeight) <= 1,
            $"bar {bar.ActualWidth:0} wide; " + string.Join(", ", parts.Select(bounds => $"{bounds.X:0}-{bounds.Right:0}")));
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

        _report.Check("a new window starts at Default without a document edit",
            !editor.IsDirty && !editor.CanUndo && AutomationProperties.GetName(button) == "Styles, Default");
        editor.SetTool(EditTool.Rectangle);
        editor.SetStrokeThickness(17);
        editor.SetFillColor(navy);
        other.SetTool(EditTool.Arrow);
        other.SetStrokeThickness(9);
        await Activate("EditorLookCustom");
        editor.SetStrokeThickness(21);
        await Activate("EditorLookDefault");
        _report.Check("only Default edits are remembered, independently of other editors' tools",
            editor.StrokeThickness == 17 && editor.FillEnabled && editor.FillColor == navy
            && _services.Settings.ReadScreenshotEditorToolDefaults().Strokes.Arrow.Width == 9
            && !editor.IsDirty && !editor.CanUndo);
        var picker = (EditorLooksPicker)((FrameworkElement)window.Content).FindName("LooksPicker");
        var requests = new List<Guid?>();
        picker.ManageStylesRequested += (_, id) => requests.Add(id);
        await Activate("EditorManageStyles");
        _report.Check("an empty picker can request Settings without changing the editor",
            requests.Count == 1 && requests[0] is null && !editor.IsDirty && catalog.Looks.IsEmpty);

        var paint = new ScreenshotLookMarks(navy, 2, default, white, 0, white, null, null, null);
        var tools = ScreenshotLookTools.Default.WithPaint(paint);
        var canvas = editor.CaptureLookStyle().Canvas;
        var first = catalog.Create("Draft", new(canvas, tools));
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
        var demo = catalog.Create("Client demo", new(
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
            && mark.Color == white && badge.Color == navy && mask.RedactStyle == RedactionStyle.Solid && editor.CaptureLensPreview(lens).Redactions.Single().Bounds == mask.Bounds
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
        other.ApplyLook(docs with { Style = docs.Style with { Tools = demo.Style.Tools.WithPaint(boxed) } });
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
        await CheckReplacementAsync(editor, other);

        await editor.LoadAsync(image);
        editor.PlaceLens(new Point(160, 120));
        var originalLens = editor.Annotations.Single();
        SensitiveTextSuggestion[] approved =
        [
            new("Name or phrase", "Ann Lee", new Rect(152, 105, 16, 30)),
            new("Name or phrase", "ANN LEE", new Rect(32, 40, 40, 16)),
        ];
        using var scan = editor.CaptureRenderSnapshot(includeBackground: false, includeLenses: false);
        _report.Check("phrase scan omits the lens without removing it", scan.State.Annotations.IsEmpty);
        await editor.ApplyCropAsync(new PixelRect(10, 10, 280, 200));
        await editor.ApplyCropAsync(null);
        _report.Check("widening back to the original size does not revive old matches",
            !editor.ApplySensitiveTextRedactions(scan.Revision, approved) && editor.Annotations.Single() == originalLens);
        using var fresh = editor.CaptureRenderSnapshot(includeBackground: false, includeLenses: false);
        _report.Check("Apply covers both matches; the lens samples only the overlapping redaction",
            editor.ApplySensitiveTextRedactions(fresh.Revision, approved)
            && editor.Annotations.Where(a => a.Tool == EditTool.Redact).Select(a => a.Bounds).SequenceEqual(approved.Select(s => s.Bounds))
            && editor.CaptureLensPreview(originalLens).SampledRedactions.Select(r => r.Bounds).SequenceEqual([approved[0].Bounds]));
        var redacted = await Render();
        await editor.UndoAsync();
        _report.Check("one Undo removes the entire batch, not the lens", editor.Annotations.Single() == originalLens);
        await editor.RedoAsync();
        _report.Check("one Redo restores the same protected Copy and Save pixels", (await Render()).SequenceEqual(redacted));

        await editor.LoadAsync(image);
        var baseImage = editor.Bitmap;
        var revision = editor.Revision;
        if (!editor.ConfirmPrivacy(revision)) throw new InvalidOperationException("Expected the replacement review to be pending.");
        var rail = DescendantIn<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>(window.Content, "EditorToolImage")
            ?? throw new InvalidOperationException("The Image tool is missing.");
        var menu = (MenuFlyout)rail.ContextFlyout;
        var actions = menu.Items.OfType<MenuFlyoutItem>().ToArray();
        _report.Check("Image is keyboard accessible and offers explicit sources without a paste shortcut",
            rail.IsTabStop && AutomationProperties.GetName(rail) == "Image"
            && menu.Items.Count == 3
            && actions.Select(item => item.Text).SequenceEqual(["Choose Image…", "From Clipboard", "Take Screenshot…"]));
        var capture = actions.Single(item => AutomationProperties.GetAutomationId(item) == "EditorImageCapture");
        var fixture = new CapturedFrame(Enumerable.Repeat((byte)255, 2000 * 1000 * 4).ToArray(), 2000, 1000);
        var requestsForImage = 0;
        window.CaptureEditorImage = (requesting, title, _) =>
        {
            if (requesting != window || title != "Add Image") throw new InvalidOperationException("Unexpected editor capture.");
            return Task.FromResult<CapturedFrame?>(++requestsForImage == 1 ? null : fixture);
        };
        async Task TakeScreenshot()
        {
            menu.ShowAt(rail);
            for (var i = 0; i < 100 && !capture.IsLoaded; i++) await Task.Delay(15);
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(capture);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            for (var i = 0; i < 100 && menu.IsOpen; i++) await Task.Delay(15);
        }
        await TakeScreenshot();
        _report.Check("canceling image capture leaves the draft untouched",
            requestsForImage == 1 && !editor.CanUndo && editor.IsCurrent(revision) && !editor.NeedsPrivacyReview);
        await TakeScreenshot();
        window.CaptureEditorImage = null;
        var inserted = editor.Annotations.Single();
        _report.Check("captured image is centered and selected without replacing the source",
            inserted.Tool == EditTool.Image && inserted == editor.SelectedAnnotation && editor.IsSameDocument(revision)
            && editor.Bitmap == baseImage && editor.NeedsPrivacyReview
            && inserted.Bounds == new Rect(80, 80, 160, 80) && inserted.ImagePixels?.BgraPixels == fixture.BgraPixels);
        var inspector = (EditorInspector)((FrameworkElement)window.Content).FindName("Inspector");
        var toggle = (CheckBox)inspector.FindName("ImageShadow");
        var opacity = (StudioSliderRow)inspector.FindName("ImageOpacity");
        var shadowOpacity = (StudioSliderRow)inspector.FindName("ImageShadowOpacity");
        foreach (var enabled in new[] { true, false, true })
        {
            toggle.IsChecked = enabled;
            await Task.Delay(100);
            _report.Check($"selected image shadow toggles to {enabled} at default blur",
                inserted.ImageAppearance.DropShadow == new ScreenshotImageShadow(Enabled: enabled)
                && opacity.ActualHeight > 0 && opacity.Value == 100);
        }
        opacity.Value = 60;
        shadowOpacity.Value = 25;
        ((StudioSliderRow)inspector.FindName("ImageBlur")).Value = 8;
        ((StudioSliderRow)inspector.FindName("ImageOffsetY")).Value = -6;
        await Task.Delay(100);
        _report.Check("image and shadow opacity have distinct names and independent values",
            opacity.AccessibleName == "Image opacity" && shadowOpacity.AccessibleName == "Shadow opacity"
            && inserted.ImageAppearance is { Opacity: .6, DropShadow: { Enabled: true, Opacity: .25, Blur: 8, OffsetY: -6 } });
        editor.SetRotation(30);
        editor.BeginAnnotationEdit();
        editor.SetImageAppearance(new() { CornerRadius = 10 });
        editor.SetImageAppearance(new() { CornerRadius = 15, DropShadow = new(true) });
        editor.EndAnnotationEdit();
        await editor.UndoAsync();
        _report.Check("one undo restores image appearance without changing rotation", inserted.Rotation == 30
            && inserted.ImageAppearance is { CornerRadius: 0, Opacity: .6, DropShadow.Opacity: .25 });
        await editor.RedoAsync();
        _report.Check("redo restores the image shadow and corners", inserted.ImageAppearance is { CornerRadius: 15, DropShadow.Enabled: true });
    }

    private async Task CheckNewMarksAsync(EditorController editor, ScreenshotLook saved)
    {
        var recent = editor.RecentEmoji.ToArray();
        var shapes = _services.Settings.ScreenshotEditorShapeDefaults;
        var expansion = _services.Settings.ScreenshotEditorExpandCanvasForAnnotations;
        var tools = saved.Style.Tools;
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
        editor.SetTool(EditTool.Emoji);
        var sticker = editor.AddEmojiAnnotation(point);
        editor.SetEmoji("⭐");
        var nextSticker = editor.AddEmojiAnnotation(new Point(point.X + 100, point.Y));
        _report.Check("placing another emoji uses the updated selected glyph without changing the saved default",
            sticker.Text == "⭐" && nextSticker.Text == sticker.Text && editor.EmojiDefault == "🚀");
        _report.Check("drawing and switching tools do not modify the recipe", !editor.IsModified(saved));
        editor.SetTool(EditTool.Pen);
        editor.SetStrokeThickness(19);
        editor.SetTool(EditTool.Arrow);
        _report.Check("a default on an inactive tool still counts as Modified", editor.IsModified(saved) && editor.StrokeThickness == 20);
        editor.ApplyLook(saved);
        _report.Check("reapplying restores the default without switching tools", !editor.IsModified(saved)
            && editor.Tool == EditTool.Arrow && editor.CaptureLookStyle().Tools == tools);
    }

    // Reuse both real editors and the crop, image background, mask and lens from the style check.
    // No desktop capture, clipboard access or external files are needed.
    private async Task CheckReplacementAsync(EditorController editor, EditorController other)
    {
        var ids = editor.Annotations.ToArray();
        var mask = ids.Single(a => a.Tool == EditTool.Redact);
        var lens = ids.Single(a => a.Tool == EditTool.Magnify);
        var oldLens = editor.CaptureLensPreview(lens);
        var oldCrop = editor.AppliedCrop;
        var oldRevision = editor.Revision;
        var selected = editor.SelectedAnnotation;
        var style = editor.CaptureLookStyle();
        var otherRevision = other.Revision;
        async Task<byte[]> PixelsAsync(EditorRenderSnapshot snapshot)
        {
            using (snapshot)
            using (var bitmap = await editor.RenderToBitmapAsync(snapshot, snapshot.DocumentCancellation))
            {
                var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                bitmap.CopyToBuffer(bytes.AsBuffer());
                return bytes;
            }
        }
        ReplacementDraft Draft(int width, int height)
        {
            var bgra = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
            for (var i = 0; i < bgra.Length; i += 4) bgra[i] = 0;
            var pixels = ScreenshotReplacementInput.CopyFrame(new(bgra, width, height), 4096, CancellationToken.None);
            pixels.DpiX = pixels.DpiY = 144;
            return editor.CreateReplacement(pixels);
        }

        var before = await PixelsAsync(editor.CaptureRenderSnapshot());
        using var draft = Draft(640, 500);
        var proposal = draft.Propose(ReplacementPlacement.FitAndCenter);
        var proposedPixels = await PixelsAsync(editor.PreviewReplacement(draft, proposal));
        _report.Check("preview leaves the edit, selection and output untouched",
            editor.IsCurrent(oldRevision) && editor.SelectedAnnotation == selected && !editor.NeedsPrivacyReview);
        await editor.ApplyReplacementAsync(draft, proposal, CancellationToken.None);
        _report.Check("apply matches preview pixels and retains mark identity, style and density",
            (await PixelsAsync(editor.CaptureRenderSnapshot())).SequenceEqual(proposedPixels)
            && editor.Annotations.SequenceEqual(ids) && editor.AppliedCrop == proposal.Crop
            && editor.CaptureLookStyle() == style && editor.Bitmap!.DpiX == 144 && other.IsCurrent(otherRevision));
        _report.Check("old approval and lens work cannot target the new source",
            oldLens.Document.IsCancellationRequested && !editor.ConfirmPrivacy(oldRevision) && !editor.CanPublish && editor.CanExport);
        editor.ConfirmPrivacy(editor.Revision);
        await editor.UndoAsync();
        _report.Check("one Undo restores original pixels and crop but not review approval",
            !editor.CanPublish && editor.AppliedCrop == oldCrop && (await PixelsAsync(editor.CaptureRenderSnapshot())).SequenceEqual(before));
        await editor.RedoAsync();
        _report.Check("one Redo restores the proposed output and still requires review",
            !editor.CanPublish && (await PixelsAsync(editor.CaptureRenderSnapshot())).SequenceEqual(proposedPixels));
        editor.ConfirmPrivacy(editor.Revision);
        editor.MoveAnnotationBy(ids[0], 2, 2);
        _report.Check("moving a shape preserves review", editor.CanPublish);
        editor.BeginAnnotationEdit();
        editor.MoveAnnotationBy(mask, 3, 1);
        _report.Check("moving a mask blocks output even while layout is frozen", !editor.CanPublish && editor.IsLayoutFrozen);
        editor.EndAnnotationEdit();
        editor.ConfirmPrivacy(editor.Revision);
        await editor.UndoAsync();
        _report.Check("undoing a mask move also requires review", !editor.CanPublish);

        using var sameSize = Draft(640, 500);
        await editor.ApplyReplacementAsync(sameSize, sameSize.Propose(ReplacementPlacement.KeepPixels), CancellationToken.None);
        _report.Check("same dimensions still change the document", !editor.IsSameDocument(sameSize.Revision));
        await editor.UndoAsync();
        editor.MoveAnnotationBy(mask, 1, 1); // discard the redo source
        bool released = false;
        try { using var lease = sameSize.Source.Acquire(); }
        catch (ObjectDisposedException) { released = true; }
        _report.Check("branching history releases a discarded source", released && !editor.CanRedo);

        SensitiveTextSuggestion[] matches = [new("Name or phrase", "Ann Lee", new Rect(32, 40, 40, 16))];
        _report.Check("matches from before replacement cannot be applied",
            !editor.ApplySensitiveTextRedactions(oldRevision, matches));
        _report.Check("applying fresh matches requires another privacy review",
            editor.ConfirmPrivacy(editor.Revision) && editor.ApplySensitiveTextRedactions(editor.Revision, matches)
            && editor.NeedsPrivacyReview && !editor.CanPublish);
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
                Choices().SelectedIndex == 0 && Choices().Items.Count == 12 && initial != working && sample.ActualWidth > 0 && Grid.GetColumn((StackPanel)view.FindName("Options")) == 1);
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
            Choose(EditTool.Image);
            await ExpectRedraw(() => Control<StudioSliderRow>("ImageOpacity").Value = 60);
            await ExpectRedraw(() => Control<StudioSliderRow>("ImageRadius").Value = 24);
            Control<CheckBox>("ImageShadow").IsChecked = true;
            await ExpectRedraw(() => Control<StudioSliderRow>("ImageOffsetX").Value = -12);
            _report.Check("Image exposes shadow controls with accessible names in the style preview",
                Control<StackPanel>("ImageShadowSettings").ActualHeight > 0
                && !string.IsNullOrEmpty(Control<StudioSliderRow>("ImageOffsetX").AccessibleName));
            Choose(EditTool.Redact);
            Control<StudioSegmented>("RedactStyleChoice").SelectedIndex = (int)RedactionStyle.Solid;
            _report.Check("the isolated inspector has no document or catalog actions",
                Control<StackPanel>("SensitiveTextSection").Visibility == Visibility.Collapsed
                && Control<Button>("TextActionButton").Visibility == Visibility.Collapsed
                && Control<Button>("PointerPlaceAtCenterButton").Visibility == Visibility.Collapsed
                && Inspector().FindName("LooksButton") is null
                && !Control<StudioSegmented>("RedactionChoice").IsEnabled);
            Choose(EditTool.Magnify);
            await ExpectRedraw(() => Control<StudioSliderRow>("LensSizeSlider").Value = 45);
            var style = view.ReadDraft();
            var tools = style.Tools;
            _report.Check("all tool edits stay in the draft and emoji history stays private",
                style.Canvas is { Padding: 40, Backdrop: LookBackdrop.Solid, Secondary: null, Direction: null }
                && tools.Strokes.Rectangle.Ink == ink && tools.Labels.Plain.Box.BackgroundColor == fill
                && tools.Strokes.Arrow.Width == 20 && tools.Arrow == ArrowShapeOptions.Tapered
                && tools.Strokes.Line.Width == 3 && tools.Strokes.Pen.Width == 5 && tools.Counter.Scale == 2
                && tools.PointerSize == 90 && tools.Emoji == "🚀" && tools.LensSize == 45 && tools.Redaction == RedactionStyle.Solid
                && tools.Image is { CornerRadius: 24, DropShadow: { Enabled: true, OffsetX: -12 } }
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
