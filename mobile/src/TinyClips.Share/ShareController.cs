using System.Resources;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using TinyClips.Core.Editing;
using TinyClips.Photo;
using UIKit;
using UniformTypeIdentifiers;

namespace TinyClips.Mobile;

[Register("ShareController")]
public sealed class ShareController : UIViewController
{
    private static readonly ResourceManager Strings = new("TinyClips.Mobile.Resources.Strings.Editor", typeof(ShareController).Assembly);
    private static string L(string key) => Strings.GetString(key) ?? throw new MissingManifestResourceException(key);
    private static UIImage? Symbol(string key) => UIImage.GetSystemImage(Symbols.Get(key).Apple);
    private static readonly UIColor Blue = UIColor.FromRGB(7, 92, 199);
    private readonly UIView viewport = new() { ClipsToBounds = true };
    private readonly UILabel feedback = new()
    {
        Hidden = true, Lines = 0, TextAlignment = UITextAlignment.Center,
        AdjustsFontForContentSizeCategory = true,
    };
    private readonly UIActivityIndicatorView progress = new(UIActivityIndicatorViewStyle.Large);
    private readonly UINavigationItem title = new(L("Quick"));
    private readonly UIStackView dock = new() { Spacing = 8, Hidden = true };
    private readonly Dictionary<EditTool, UIButton> tools = [];
    private readonly UIButton ink = new(UIButtonType.System);
    private readonly UIButton undo = Button("Undo"), redo = Button("Redo");
    private QuickCanvas? canvas;
    private bool started, busy, finished;

    public ShareController() { }
    public ShareController(NativeHandle handle) : base(handle) { }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        view.BackgroundColor = UIColor.SecondarySystemBackground;
        if (UIFont.PreferredSubheadline is { } font) feedback.Font = font;
        var header = new UINavigationBar();
        title.LeftBarButtonItem = new(UIBarButtonSystemItem.Close, (_, _) => Close()) { AccessibilityLabel = L("Cancel") };
        header.SetItems([title], false);
        dock.AddArrangedSubview(Group(Tool(EditTool.Pen), Tool(EditTool.Arrow), Tool(EditTool.Redact), ink));
        dock.AddArrangedSubview(Group(undo, redo));
        ink.AccessibilityLabel = L("Color");
        ink.ShowsMenuAsPrimaryAction = true;
        ink.PreferredMenuElementOrder = UIContextMenuConfigurationElementOrder.Fixed;
        undo.TouchUpInside += (_, _) => canvas!.Step(false);
        redo.TouchUpInside += (_, _) => canvas!.Step(true);
        var body = new UIStackView([feedback, viewport]) { Axis = UILayoutConstraintAxis.Vertical, Spacing = 12 };
        foreach (var item in new UIView[] { header, body, dock, progress })
        {
            item.TranslatesAutoresizingMaskIntoConstraints = false;
            view.AddSubview(item);
        }
        var safe = view.SafeAreaLayoutGuide;
        NSLayoutConstraint.ActivateConstraints([
            header.TopAnchor.ConstraintEqualTo(safe.TopAnchor),
            header.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor), header.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor),
            body.TopAnchor.ConstraintEqualTo(header.BottomAnchor, 12), body.BottomAnchor.ConstraintEqualTo(dock.TopAnchor, -12),
            body.LeadingAnchor.ConstraintEqualTo(safe.LeadingAnchor, 12), body.TrailingAnchor.ConstraintEqualTo(safe.TrailingAnchor, -12),
            dock.CenterXAnchor.ConstraintEqualTo(safe.CenterXAnchor), dock.BottomAnchor.ConstraintEqualTo(safe.BottomAnchor, -8),
            progress.CenterXAnchor.ConstraintEqualTo(viewport.CenterXAnchor), progress.CenterYAnchor.ConstraintEqualTo(viewport.CenterYAnchor),
        ]);
        progress.StartAnimating();
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        canvas?.Fit(viewport.Bounds);
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        if (started) return;
        started = true;
        try { CleanExports(); }
        catch (Exception e) when (IsUserError(e)) { Report(e, "ExportFailed"); return; }
        var items = ExtensionContext!.InputItems.SelectMany(i => i.Attachments ?? [])
            .Where(p => p.HasItemConformingTo(UTTypes.Image.Identifier)).ToArray();
        if (items.Length != 1) { ShowError("ImportFailed"); return; }
        items[0].LoadFileRepresentation(UTTypes.Image.Identifier, (url, error) =>
        {
            try
            {
                if (error != null || url == null) throw new IOException("Image unavailable.");
                var (image, reduced) = QuickCanvas.Read(url);
                BeginInvokeOnMainThread(() =>
                {
                    if (finished) image.Dispose();
                    else Show(image, reduced);
                });
            }
            catch (Exception e) when (IsUserError(e))
            {
                BeginInvokeOnMainThread(() => Report(e, "ImportFailed"));
            }
        });
    }

    private void Show(UIImage image, bool reduced)
    {
        progress.StopAnimating();
        canvas = new(image) { AccessibilityLabel = L("Canvas") };
        viewport.AddSubview(canvas);
        canvas.Fit(viewport.Bounds);
        canvas.Changed += UpdateActions;
        var size = $"{image.Size.Width} × {image.Size.Height} px";
        var dimensions = reduced ? string.Format(L("ShareReduced"), size) : size;
        UIAction Output(string key, UIImage? icon) => UIAction.Create(L(key), icon, key, _ => Export(key));
        if (reduced && OperatingSystem.IsIOSVersionAtLeast(26)) title.Subtitle = dimensions;
        var menu = UIMenu.Create(reduced ? dimensions : $"PNG · {size}", [
            Output("SavePhotos", Symbol("Photos")), Output("SaveFiles", Symbol("Files")),
            Output("CopyImage", Symbol("Copy")), Output("ContinueInApp", UIImage.GetSystemImage("arrow.up.forward.app")),
        ]);
        title.RightBarButtonItem = new(Symbol("Export"), menu)
        {
            AccessibilityLabel = L("Export"), AccessibilityValue = dimensions,
            Style = OperatingSystem.IsIOSVersionAtLeast(26) ? UIBarButtonItemStyle.Prominent : UIBarButtonItemStyle.Done,
            PreferredMenuElementOrder = UIContextMenuConfigurationElementOrder.Fixed,
        };
        Select(canvas.Tool);
        UpdateActions();
        dock.Hidden = false;
    }

    private static UIButton Button(string key)
    {
        var button = new UIButton(UIButtonType.System) { TintColor = UIColor.Label, AccessibilityLabel = L(key) };
        button.SetImage(Symbol(key), UIControlState.Normal);
        return button;
    }

    private UIButton Tool(EditTool tool)
    {
        var button = Button("EditTool_" + tool);
        button.TouchUpInside += (_, _) => Select(tool);
        return tools[tool] = button;
    }

    private static UIView Group(params UIButton[] buttons)
    {
        UIVisualEffect effect = OperatingSystem.IsIOSVersionAtLeast(26)
            ? UIGlassEffect.Create(UIGlassEffectStyle.Regular) : UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemMaterial);
        var group = new UIVisualEffectView(effect) { ClipsToBounds = true };
        group.Layer.CornerRadius = 28;
        group.HeightAnchor.ConstraintEqualTo(56).Active = true;
        group.WidthAnchor.ConstraintEqualTo(buttons.Length * 48 + 8).Active = true;
        for (int i = 0; i < buttons.Length; i++)
        {
            var button = buttons[i];
            button.Frame = new CGRect(i * 48 + 4, 4, 48, 48);
            button.Layer.CornerRadius = 24;
            group.ContentView.AddSubview(button);
        }
        return group;
    }

    private void Select(EditTool tool)
    {
        canvas!.Tool = tool;
        foreach (var (key, button) in tools)
        {
            button.BackgroundColor = key == tool ? Blue : UIColor.Clear;
            button.TintColor = key == tool ? UIColor.White : UIColor.Label;
            button.AccessibilityTraits = UIAccessibilityTrait.Button | (key == tool ? UIAccessibilityTrait.Selected : 0);
        }
        canvas.AccessibilityValue = tools[tool].AccessibilityLabel;
        ink.Enabled = tool != EditTool.Redact;
        Palette();
    }

    private void Palette()
    {
        var current = canvas!.Tool == EditTool.Redact ? InkColor.Black : canvas.Ink;
        var items = ScreenshotPalette.Inks.Select(p =>
        {
            var name = L("Paint_" + p.Name.ToLowerInvariant());
            var chip = Chip(p.Color);
            var action = UIAction.Create(name, chip, p.Name, _ => { canvas.Ink = p.Color; Palette(); });
            if (p.Color == current)
            {
                action.State = UIMenuElementState.On;
                ink.AccessibilityValue = name;
                ink.SetImage(chip, UIControlState.Normal);
            }
            return action;
        });
        var rows = items.Chunk(4).Select(row =>
        {
            var menu = UIMenu.Create("", null, (NSString?)null, UIMenuOptions.DisplayInline, row);
            menu.PreferredElementSize = UIMenuElementSize.Small;
            return menu;
        });
        ink.Menu = UIMenu.Create(L("Color"), rows.ToArray());
    }

    private static UIImage Chip(InkColor color)
    {
        using var renderer = new UIGraphicsImageRenderer(new CGSize(24, 24));
        using var image = renderer.CreateImage(c =>
        {
            c.CGContext.SetFillColor(UIColor.SystemGray.CGColor);
            c.CGContext.FillEllipseInRect(new CGRect(0, 0, 24, 24));
            c.CGContext.SetFillColor(UIColor.FromRGB(color.R, color.G, color.B).CGColor);
            c.CGContext.FillEllipseInRect(new CGRect(1, 1, 22, 22));
        });
        return image.ImageWithRenderingMode(UIImageRenderingMode.AlwaysOriginal);
    }

    private void UpdateActions()
    {
        var ready = !busy && !canvas!.Drawing;
        ModalInPresentation = !ready || canvas!.HasMarks;
        title.LeftBarButtonItem!.Enabled = title.RightBarButtonItem!.Enabled = ready;
        undo.Enabled = ready && canvas!.CanUndo;
        redo.Enabled = ready && canvas!.CanRedo;
        foreach (var button in tools.Values) button.UserInteractionEnabled = ready;
        ink.UserInteractionEnabled = ready;
        viewport.UserInteractionEnabled = !busy;
    }

    private async void Export(string output)
    {
        if (busy || canvas == null || canvas.Drawing) return;
        busy = true;
        feedback.Hidden = true;
        UpdateActions();
        progress.StartAnimating();
        try
        {
            using var data = await canvas.Encode();
            switch (output)
            {
                case "CopyImage": Media.Copy(UTTypes.Png, data); break;
                case "SavePhotos": await Media.SavePhoto(data); break;
                case "SaveFiles": if (!await Files(data)) return; break;
                case "ContinueInApp":
                    // Photos share extensions can't launch their containing app.
                    await Task.Run(() =>
                    {
                        using var file = data.AsStream();
                        Inbox.Current.Store(file, autoOpen: true);
                    });
                    var receipt = UIAlertController.Create("Tiny Clips", L("InboxSaved"), UIAlertControllerStyle.Alert);
                    receipt.AddAction(UIAlertAction.Create(L("Ok"), UIAlertActionStyle.Default, _ => Complete()));
                    PresentViewController(receipt, true, null);
                    return;
                default: throw new ArgumentOutOfRangeException(nameof(output));
            }
            Complete();
        }
        catch (Exception e) when (IsUserError(e))
        {
            Report(e, output == "ContinueInApp" ? "ReceiveFailed" : "ExportFailed");
        }
        finally
        {
            progress.StopAnimating();
            busy = false;
            if (!finished) UpdateActions();
        }
    }

    private static string ExportFolder => Inbox.Protect(Path.Combine(Path.GetTempPath(), "Export"));

    private static void CleanExports()
    {
        var folder = ExportFolder;
        using var gate = Media.OpenGate(folder);
        if (!Media.LockGate(gate, Media.GateMode.TryExclusive)) return;
        foreach (var path in Directory.EnumerateFiles(folder, "Tiny Clips-*.png")) File.Delete(path);
    }

    private async Task<bool> Files(NSData data)
    {
        // Keep other extension instances from sweeping this picker. Never hold
        // the App Group inbox lock while waiting for the user.
        var folder = ExportFolder;
        using var gate = Media.OpenGate(folder);
        Media.LockGate(gate, Media.GateMode.Shared);
        var path = Path.Combine(folder, $"Tiny Clips-{Guid.NewGuid():N}.png");
        try
        {
            if (!data.Save(path, false, out var error)) throw new IOException(error?.Domain);
            using var url = NSUrl.FromFilename(path);
            using var picker = new UIDocumentPickerViewController([url], true);
            return await Media.Document(this, picker) != null;
        }
        finally { File.Delete(path); }
    }

    private void Close()
    {
        if (canvas?.HasMarks != true) { Cancel(); return; }
        var alert = UIAlertController.Create(L("Quick"), L("LeaveQuick"), UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create(L("Cancel"), UIAlertActionStyle.Cancel, null));
        alert.AddAction(UIAlertAction.Create(L("Discard"), UIAlertActionStyle.Destructive, _ => Cancel()));
        PresentViewController(alert, true, null);
    }

    private static bool IsUserError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or PhotoLimitException or NSErrorException;

    private void Report(Exception e, string fallback)
    {
        System.Diagnostics.Trace.TraceWarning("Tiny Clips share: {0} ({1})", fallback, e.GetType().Name);
        ShowError(e switch { UnauthorizedAccessException => "Denied", PhotoLimitException => "TooLarge", _ => fallback });
    }

    // A modal alert can get hidden behind the host's Photos permission prompt.
    private void ShowError(string key)
    {
        if (finished) return;
        progress.StopAnimating();
        viewport.Hidden = canvas == null;
        feedback.Text = L(key);
        feedback.Hidden = false;
        UIAccessibility.PostNotification(UIAccessibilityPostNotification.LayoutChanged, feedback);
    }

    public override void ViewDidDisappear(bool animated)
    {
        base.ViewDidDisappear(animated);
        if (!finished && !busy && IsBeingDismissed) Finish();
    }

    // Photos may reuse this process. Drop the image buffers before the next request.
    private void Finish()
    {
        finished = true;
        View!.UserInteractionEnabled = false;
        canvas?.RemoveFromSuperview();
        canvas?.Dispose();
        canvas = null;
        ink.Menu = null;
        title.RightBarButtonItem = null;
    }

    private void Cancel()
    {
        Finish();
        ExtensionContext!.CancelRequest(new NSError(NSError.CocoaErrorDomain, (nint)NSCocoaError.UserCancelled));
    }

    private void Complete()
    {
        Finish();
        ExtensionContext!.CompleteRequest([], null);
    }
}
