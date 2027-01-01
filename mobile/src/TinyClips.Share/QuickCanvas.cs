using System.Collections.Immutable;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using ImageIO;
using TinyClips.Core.Editing;
using TinyClips.Photo;
using UIKit;

namespace TinyClips.Mobile;

internal sealed class QuickCanvas : UIImageView
{
    private const int PixelBudget = 4_000_000;
    private sealed record Mark(CGPath Path, InkColor Ink, bool Mask);

    private readonly UIImage source;
    private readonly CAShapeLayer live = new();
    private UIImage? flattened;
    private readonly double width;
    private readonly List<PointD> points = [];
    private readonly AnnotationEditHistory<ImmutableList<Mark>> history = new([], EqualityComparer<ImmutableList<Mark>>.Default, 60);
    public EditTool Tool { get; set; } = EditTool.Pen;
    public InkColor Ink { get; set; } = ScreenshotPalette.Inks.First(i => i.Name == "Red").Color;
    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public bool HasMarks => !history.Current.IsEmpty;
    public bool Drawing => points.Count != 0;
    public event Action? Changed;

    // NSItemProvider removes its temporary file when the callback returns. Decode
    // directly to upright working pixels here, not a full photo and a resized copy.
    public static (UIImage Image, bool Reduced) Read(NSUrl url)
    {
        if (!url.IsFileUrl || url.Path is not { } path) throw new InvalidDataException();
        if (new FileInfo(path).Length > PhotoAsset.MaximumBytes) throw new PhotoLimitException();
        using var source = CGImageSource.FromUrl(url, new CGImageOptions { ShouldCache = false });
        if (source == null || source.ImageCount != 1 || source.GetStatus() != CGImageSourceStatus.Complete ||
            source.TypeIdentifier is not ("public.png" or "public.jpeg" or "org.webmproject.webp" or "public.heic" or "public.heif"))
            throw new InvalidDataException();
        var info = source.GetProperties(0, new CGImageOptions { ShouldCache = false });
        if (info?.PixelWidth is not { } w || info.PixelHeight is not { } h) throw new InvalidDataException();
        PhotoAsset.CheckSize(w, h);
        int longest = Math.Max(w, h);
        int edge = longest;
        if (w * h > PixelBudget)
        {
            edge = (int)(longest * Math.Sqrt((double)PixelBudget / (w * h)));
            // ImageIO may round the short edge up.
            while (edge * Math.Ceiling((double)edge * Math.Min(w, h) / longest) > PixelBudget) edge--;
        }
        using var pixels = source.CreateThumbnail(0, new CGImageThumbnailOptions
        {
            CreateThumbnailFromImageAlways = true, CreateThumbnailWithTransform = true,
            ShouldCacheImmediately = true, MaxPixelSize = edge,
        });
        if (pixels == null || source.GetStatus(0) != CGImageSourceStatus.Complete) throw new InvalidDataException();
        PhotoAsset.CheckSize((int)pixels.Width, (int)pixels.Height, PixelBudget);
        return (UIImage.FromImage(pixels), pixels.Width * pixels.Height < w * h);
    }

    public QuickCanvas(UIImage image) : base(new CGRect(CGPoint.Empty, image.Size))
    {
        source = image;
        width = Math.Clamp(Math.Round(Math.Min(image.Size.Width, image.Size.Height) / 80), 2, 40);
        Image = source;
        UserInteractionEnabled = true;
        ClipsToBounds = true;
        live.Frame = Bounds;
        Layer.AddSublayer(live);
        IsAccessibilityElement = true;
        AccessibilityTraits = UIAccessibilityTrait.Image | UIAccessibilityTrait.AllowsDirectInteraction;
        AddGestureRecognizer(new UILongPressGestureRecognizer(Drag) { MinimumPressDuration = 0 });
    }

    // Keep both the backing store and the PNG at 1:1. Only the already masked
    // composite is scaled to fit, never pixels from behind a redaction.
    public void Fit(CGRect bounds)
    {
        if (bounds.IsEmpty) return;
        ContentScaleFactor = 1;
        var scale = Math.Min(bounds.Width / Bounds.Width, bounds.Height / Bounds.Height);
        Transform = CGAffineTransform.MakeScale((nfloat)scale, (nfloat)scale);
        Center = new(bounds.GetMidX(), bounds.GetMidY());
    }

    public void Step(bool redo)
    {
        if (redo) history.Redo(); else history.Undo();
        Refresh();
        Changed?.Invoke();
    }

    private void Drag(UILongPressGestureRecognizer gesture)
    {
        var p = gesture.LocationInView(this);
        var point = new PointD(Math.Clamp(p.X, 0, Bounds.Width), Math.Clamp(p.Y, 0, Bounds.Height));
        if (gesture.State == UIGestureRecognizerState.Began)
        {
            points.Add(point);
            Changed?.Invoke();
        }
        else if (Drawing)
        {
            if (Tool != EditTool.Pen && points.Count == 2) points[1] = point;
            else if (points[^1] != point) points.Add(point);
            if (gesture.State != UIGestureRecognizerState.Changed)
            {
                if (gesture.State == UIGestureRecognizerState.Ended && Stroke() is { } mark)
                {
                    history.Record(history.Current.Add(mark));
                    Refresh();
                }
                points.Clear();
                Changed?.Invoke();
            }
        }
        SetNeedsLayout();
    }

    private Mark? Stroke()
    {
        if (!Drawing) return null;
        var a = points[0];
        var b = points[^1];
        if (Tool == EditTool.Redact)
        {
            if (a.X == b.X || a.Y == b.Y) return null;
            double x = Math.Floor(Math.Min(a.X, b.X)), y = Math.Floor(Math.Min(a.Y, b.Y));
            var mask = new CGPath();
            mask.AddRect(new CGRect(x, y, Math.Ceiling(Math.Max(a.X, b.X)) - x, Math.Ceiling(Math.Max(a.Y, b.Y)) - y));
            return new(mask, InkColor.Black, true);
        }
        if (Tool == EditTool.Pen && points.Count == 1)
        {
            var dot = new CGPath();
            dot.AddEllipseInRect(new CGRect(a.X - width / 2, a.Y - width / 2, width, width));
            return new(dot, Ink, false);
        }
        var outline = Tool == EditTool.Arrow
            ? ArrowGeometry.Build(a, b, width, ArrowShapeOptions.Classic, StrokeCap.Round, StrokeJoin.Round).Points
            : PenGeometry.Outline(points, width);
        if (outline.Count < 3) return null;
        var path = new CGPath();
        path.MoveToPoint((nfloat)outline[0].X, (nfloat)outline[0].Y);
        for (int i = 0; i < outline.Count; i++)
        {
            var p = outline[i];
            if (Tool == EditTool.Arrow) path.AddLineToPoint((nfloat)p.X, (nfloat)p.Y);
            else
            {
                var next = outline[(i + 1) % outline.Count];
                path.AddQuadCurveToPoint((nfloat)p.X, (nfloat)p.Y, (nfloat)((p.X + next.X) / 2), (nfloat)((p.Y + next.Y) / 2));
            }
        }
        path.CloseSubpath();
        return new(path, Ink, false);
    }

    // Preview the vector only. Repainting a full bitmap on every touch causes
    // Core Animation to buffer several 4 MP surfaces at once inside the extension.
    public override void LayoutSubviews()
    {
        base.LayoutSubviews();
        var mark = Stroke();
        using var path = mark?.Path;
        CATransaction.Begin();
        CATransaction.DisableActions = true;
        live.Path = path;
        if (mark != null) live.FillColor = UIColor.FromRGB(mark.Ink.R, mark.Ink.G, mark.Ink.B).CGColor;
        CATransaction.Commit();
    }

    private void Refresh()
    {
        using var previous = flattened;
        flattened = HasMarks ? Flatten() : null;
        Image = flattened ?? source;
    }

    private UIImage Flatten()
    {
        using var original = source.CGImage!;
        using var space = CGColorSpace.CreateSrgb();
        using var context = new CGBitmapContext(IntPtr.Zero, original.Width, original.Height, 8, 0, space,
            CGBitmapFlags.ByteOrder32Little | CGBitmapFlags.PremultipliedFirst);
        context.DrawImage(new CGRect(CGPoint.Empty, source.Size), original);
        // The source is already upright. Only the marks use a top-left origin.
        context.TranslateCTM(0, original.Height);
        context.ScaleCTM(1, -1);
        foreach (var mark in history.Current.Where(m => !m.Mask))
        {
            context.SetFillColor(mark.Ink.R / 255f, mark.Ink.G / 255f, mark.Ink.B / 255f, 1);
            context.AddPath(mark.Path);
            context.FillPath();
        }
        context.SetShouldAntialias(false);
        context.SetFillColor(0, 0, 0, 1);
        foreach (var mark in history.Current.Where(m => m.Mask))
        {
            context.AddPath(mark.Path);
            context.FillPath();
        }
        using var pixels = context.ToImage();
        return UIImage.FromImage(pixels!);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Image = null;
            source.Dispose();
            flattened?.Dispose();
        }
        base.Dispose(disposing);
    }

    public Task<NSData> Encode() => Task.Run<NSData>(() =>
    {
        using var pool = new NSAutoreleasePool();
        using var fresh = flattened == null ? Flatten() : null;
        using var pixels = (flattened ?? fresh!).CGImage ?? throw new InvalidDataException();
        var data = new NSMutableData();
        using var destination = CGImageDestination.Create(data, "public.png", 1) ?? throw new IOException();
        destination.AddImage(pixels);
        if (!destination.Close()) throw new IOException();
        return data;
    });
}
