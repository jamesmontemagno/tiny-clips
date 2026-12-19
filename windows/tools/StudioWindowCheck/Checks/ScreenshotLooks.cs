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
            OnUi(() => CheckScreenshotLooksAsync(window, other, image)).WaitAsync(TimeSpan.FromSeconds(45)).GetAwaiter().GetResult();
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

        async Task Activate(string id, string? name = null, string? command = null)
        {
            flyout.ShowAt(button);
            var action = await Visible<Button>(id);
            if (command is not null)
            {
                var menu = (MenuFlyout)action.Flyout;
                menu.ShowAt(action);
                var item = menu.Items.OfType<MenuFlyoutItem>().Single(i => AutomationProperties.GetAutomationId(i) == command);
                new MenuFlyoutItemAutomationPeer(item).Invoke();
                menu.Hide();
            }
            else if (name is not null) PressStyleButton(action);
            if (name is not null || command is not null)
            {
                action = await Visible<Button>("EditorConfirmLook");
                if (name is not null) (await Visible<TextBox>("EditorLookName")).Text = name;
                else _report.Check("delete waits for confirmation", catalog.Looks.Any(look => look.Id == editor.ActiveLookId));
            }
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
        editor.SetTool(EditTool.Rectangle);
        editor.SetStrokeColor(navy);
        editor.SetStrokeThickness(2);
        await Activate("EditorSaveLookAs", "  Draft  ");
        var first = catalog.Looks.Single();
        _report.Check("saving before drawing selects a trimmed name without an edit",
            first.Name == "Draft" && editor.ActiveLookId == first.Id && !editor.IsDirty && !editor.CanUndo);
        other.ApplyLook(first);
        await CheckStyleSettingsAsync(catalog, editor);
        await Activate($"EditorLookMenu_{first.Id:N}", "Product docs", "EditorRenameLook");
        editor.ApplyCustomSolidBackground(white);
        editor.SetPadding(0);
        await Activate("EditorUpdateLook");
        var docs = catalog.Looks.Single();
        _report.Check("rename and update share a recipe, not live styles",
            docs.Id == first.Id && docs.Name == "Product docs" && !editor.IsModified(docs)
            && other.IsModified(docs) && !other.IsDirty && !other.CanUndo && other.BgStyle == ExportBackgroundStyle.Transparent);
        editor.SetStrokeColor(coral);
        editor.SetStrokeThickness(7);
        editor.SetBackgroundStyle(ExportBackgroundStyle.Gradient);
        editor.SetCustomBgColor(coral);
        editor.SetCustomBgColor2(navy);
        editor.SetGradientDirectionDegrees(35);
        editor.SetPadding(24);
        editor.SetCornerRadius(10);
        editor.SetShadow(5);
        await Activate("EditorSaveLookAs", "Client demo");
        var demo = catalog.Looks.Single(l => l.Name == "Client demo");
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
            && mark.Color == white && badge.Color == navy && editor.CaptureLensPreview(lens).Masks.Single() == mask.Bounds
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
        await Activate($"EditorLookMenu_{demo.Id:N}", command: "EditorDeleteLook");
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
        editor.ApplyLook(docs with { Style = docs.Style with { Marks = docs.Style.Marks with { Ink = white } } });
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
        var boxed = docs.Style.Marks with { BoxFill = white, BoxBorder = coral };
        other.ApplyLook(docs with { Style = docs.Style with { Marks = boxed } });
        _report.Check("a plain default stays plain but retains compatible callout paint",
            other.TextBoxStyleDefault == TextBoxStyle.Plain && other.CaptureLookStyle().Marks == boxed);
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
        _report.Check("Apply covers both matches before the lens resamples",
            editor.ApplySensitiveTextRedactions(fresh.Revision, approved)
            && editor.CaptureLensPreview(originalLens).Masks.SequenceEqual(approved.Select(s => s.Bounds)));
        var redacted = await Render();
        await editor.UndoAsync();
        _report.Check("one Undo removes the entire batch, not the lens", editor.Annotations.Single() == originalLens);
        await editor.RedoAsync();
        _report.Check("one Redo restores the same protected Copy and Save pixels", (await Render()).SequenceEqual(redacted));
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

    private async Task CheckStyleSettingsAsync(ScreenshotLookCatalog catalog, EditorController editor)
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
            var tabs = (StudioSegmented)view.FindName("SectionChoice");
            _report.Check("creating a style opens Canvas with a visible sample",
                tabs.SelectedIndex == 0 && sample.ActualWidth > 0 && Grid.GetColumn((StackPanel)view.FindName("Options")) == 1);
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

            ColorPicker Picker(string name) => (ColorPicker)((SwatchColorPicker)view.FindName(name)).FindName("PART_Picker");

            // The initial draw can precede the subscription. Only this baseline needs a manual invalidation.
            await ExpectRedraw(sample.Invalidate);
            await ExpectRedraw(() => ((StudioSliderRow)view.FindName("Inset")).Value = 40);
            ((TextBox)view.FindName("StyleName")).Text = "  Settings draft  ";
            await ExpectRedraw(() => ((ComboBox)view.FindName("BackdropChoice")).SelectedIndex = (int)LookBackdrop.Solid);
            await ExpectRedraw(() => ((StudioSliderRow)view.FindName("ShadowRadius")).Value = 0);
            tabs.SelectedIndex = 1;
            await ExpectRedraw(() => ((StudioSliderRow)view.FindName("StrokeWidth")).Value = 9);
            var ink = Color.FromArgb(255, 32, 50, 99);
            await ExpectRedraw(() => Picker("Ink").Color = ink);
            tabs.SelectedIndex = 2;
            await ExpectRedraw(() => ((CheckBox)view.FindName("UseBoxFill")).IsChecked = true);
            var fill = Color.FromArgb(255, 247, 201, 93);
            await ExpectRedraw(() => Picker("BoxFill").Color = fill);
            var style = view.ReadDraft();
            _report.Check("changing all three pages redraws the sample but does not publish the draft",
                style.Canvas is { Padding: 40, Backdrop: LookBackdrop.Solid, Secondary: null, Direction: null }
                && style.Marks.Width == 9 && style.Marks.Ink == ink && style.Marks.BoxFill == fill && catalog.Looks.Single() == active);
            using var preview = new CanvasRenderTarget(sample.Device, 720, 400, 96);
            using (var ds = preview.CreateDrawingSession())
            {
                ds.Clear(default(Color));
                EditorController.DrawStyleSample(ds, new Size(720, 400), style);
            }
            var pixels = preview.GetPixelColors();
            _report.Check("the sample paints the backdrop, badge and box with the draft swatches",
                pixels[0] == style.Canvas.Primary && pixels[286 * 720 + 96] == ink && pixels[286 * 720 + 181] == fill);
            PressStyleButton((Button)view.FindName("SaveButton"));
            var id = await done.WaitAsync(timeout);
            var saved = catalog.Looks.Single(s => s.Id == id);
            _report.Check("saving publishes the trimmed name and the previewed style", saved.Name == "Settings draft" && saved.Style == style);

            host.Width = 360;
            (view, done) = await Open(saved);
            _report.Check("a narrow editor stacks the options and preserves every saved value",
                Grid.GetRow((StackPanel)view.FindName("Options")) == 1 && view.ReadDraft() == style);
            ((TextBox)view.FindName("StyleName")).Text = "Guide";
            ((ComboBox)view.FindName("BackdropChoice")).SelectedIndex = (int)LookBackdrop.Keep;
            ((StudioSliderRow)view.FindName("Inset")).Value = 0;
            ((CheckBox)view.FindName("UseBoxFill")).IsChecked = false;
            PressStyleButton((Button)view.FindName("SaveButton"));
            var renamed = await done.WaitAsync(timeout);
            var guide = catalog.Looks.Single(s => s.Id == renamed);
            _report.Check("editing keeps the ID and drops unused colors without adding padding",
                renamed == id && guide.Name == "Guide" && guide.Style.Marks.BoxFill is null
                && guide.Style.Canvas is { Backdrop: LookBackdrop.Keep, Primary: null, Padding: 0 });
            (view, done) = await Open(guide);
            ((TextBox)view.FindName("StyleName")).Text = "Discard";
            ((StudioSliderRow)view.FindName("Inset")).Value = 25;
            PressStyleButton((Button)view.FindName("CancelButton"));
            _report.Check("cancel leaves both the catalog and the open editor untouched",
                await done.WaitAsync(timeout) is null && catalog.Looks.Contains(guide)
                && editor.ActiveLookId == active.Id && editor.CaptureLookStyle() == working && !editor.IsDirty && !editor.CanUndo);
            catalog.Delete(guide);
        }
        finally { window.Close(); }
    }
}
