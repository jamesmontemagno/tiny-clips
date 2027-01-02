using System.Collections.Immutable;

namespace TinyClips.Photo;

public sealed record Layer(Guid Id, AnnotationSnapshot Mark, PhotoAsset? Image = null)
{
    public static Layer Create(AnnotationSnapshot mark, PhotoAsset? image = null) => new(Guid.NewGuid(), mark, image);
}

/// <summary>Marks stay in upright source pixels. Frame translation happens only at the boundary.</summary>
public sealed record PhotoScene(PhotoAsset Source, ImmutableArray<Layer> Layers, ScreenshotLookStyle Style,
    PixelRect? Crop = null, PhotoAsset? Backdrop = null, string? GalleryId = null)
{
    public static PhotoScene Open(PhotoAsset source, PhotoLook? preferences = null) => new(source, [], PhotoTools.DefaultStyle(source, preferences));
    public PixelRect Visible => ScreenshotCropFrame.Resolve(Crop, Source.Width, Source.Height);
    public RectD Image => new(Visible.X, Visible.Y, Visible.Width, Visible.Height);
    public bool Expands => Crop is null && Style.Canvas.Frame.Expand;
    public IEnumerable<PhotoAsset> Assets => Layers.Select(l => l.Image).Append(Backdrop).Append(Source)
        .OfType<PhotoAsset>().Distinct();
    public long RemainingPixels => PhotoAsset.MaximumPixels - Assets.Sum(a => (long)a.Width * a.Height);

    public ExportFrameLayout Layout()
    {
        var v = Visible;
        var frame = Style.Canvas.Frame;
        var overflow = Expands ? AnnotationOverflowMath.Compute(Layers.Select(l => l.Mark), v.Width, v.Height,
            strokeBounds: MarkRenderer.StrokeBounds) : default;
        return ExportFrameLayout.Create(v.Width, v.Height, Style.Canvas.Padding, frame.Preset,
            frame.Horizontal, frame.Vertical, overflow);
    }

    public Layer? FindBody(EditTool tool, Layer? selected, PointD point)
    {
        var image = Image;
        var candidates = Expands ? Layers : [.. Layers.Where(l => ScreenshotCropFrame.IsVisible(PhotoTools.VisualBounds(l.Mark), image))];
        return FindBody(tool, candidates, selected, point);
    }

    public static Layer? FindBody(EditTool tool, ImmutableArray<Layer> candidates, Layer? selected, PointD point)
    {
        var index = selected is null ? -1 : candidates.IndexOf(selected);
        if (index >= 0 && selected?.Mark.Tool == tool && MarkRenderer.HasStroke(tool))
            return MarkRenderer.HitsStroke(selected.Mark, point) ? selected : null;

        bool HitsInk(int i)
        {
            var mark = candidates[i].Mark;
            return MarkRenderer.StrokeBounds(mark)?.Ink.Contains(point) == true && MarkRenderer.HitsStroke(mark, point);
        }

        var mutable = candidates.Select(l => PhotoTools.Mutable(l.Mark)).ToArray();
        var hit = ScreenshotAnnotationHitTest.FindBody(tool, mutable, index < 0 ? null : mutable[index], point,
            hitsInk: tool == EditTool.Select ? HitsInk : null);
        return hit is null ? null : candidates[Array.IndexOf(mutable, hit)];
    }

    public PhotoScene Put(Layer layer)
    {
        var old = Layers.FirstOrDefault(l => l.Id == layer.Id ||
            l.Mark.Tool == EditTool.Spotlight && layer.Mark.Tool == EditTool.Spotlight);
        if (layer == old) return this;
        return this with { Layers = old is null ? Layers.Add(layer) : Layers.Replace(old, layer) };
    }

    internal int NextNumber => Layers.Where(l => l.Mark.Tool == EditTool.Counter).Select(l => l.Mark.Number).DefaultIfEmpty().Max() + 1;

    public PhotoScene Duplicate(Layer layer, out Guid selected)
    {
        int index = Layers.IndexOf(layer);
        if (index < 0 || layer.Mark.Tool == EditTool.Spotlight) throw new InvalidOperationException("Cannot duplicate this layer.");
        var (dx, dy) = ScreenshotCropFrame.DuplicateOffset(layer.Mark, Image);
        var mark = ScreenshotCropFrame.Translate(layer.Mark, dx, dy);
        if (mark.Tool == EditTool.Counter) mark = mark with { Number = NextNumber };
        var copy = Layer.Create(mark, layer.Image);
        selected = copy.Id;
        return this with { Layers = Layers.Insert(index + 1, copy) };
    }

    public ScreenshotReplacement Propose(PhotoAsset source, ReplacementPlacement placement) =>
        ScreenshotReplacement.Map(Source.Width, Source.Height, Crop,
            Layers.Select(l => ScreenshotCropFrame.Translate(l.Mark, -Visible.X, -Visible.Y)),
            source.Width, source.Height, placement);

    public PhotoScene Replace(PhotoAsset source, ScreenshotReplacement proposal)
    {
        if (proposal.IsCropEmpty || source.Width != proposal.Width || source.Height != proposal.Height)
            throw new InvalidOperationException("Invalid replacement.");
        var frame = proposal.Frame;
        return this with
        {
            Source = source, Crop = proposal.Crop,
            Layers = [.. Layers.Select((l, i) => l with
                { Mark = ScreenshotCropFrame.Translate(proposal.Marks[i], frame.X, frame.Y) })],
        };
    }

    public PhotoScene ApplyStyle(ScreenshotLookStyle style, bool restyle)
    {
        var result = this with { Style = style with { Canvas = style.Canvas.Over(Style.Canvas) } };
        if (!restyle) return result;
        foreach (var layer in Layers)
        {
            var mark = PhotoTools.Mutable(layer.Mark);
            if (style.Tools.Restyle(mark, apply: true))
                result = result.Put(layer with { Mark = mark.CaptureSnapshot() });
        }
        return result;
    }

    internal IEnumerable<AnnotationSnapshot> ReviewMarks => Layers.Select(l => l.Image is null
        ? l.Mark : l.Mark with { ImagePixels = l.Image.Pixels });
}

public sealed class PhotoSession
{
    private readonly AnnotationEditHistory<PhotoScene> history;
    private readonly ScreenshotPrivacyReview privacy = new();
    public PhotoScene Scene => history.Current;
    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public bool HasReplacement => privacy.HasReplacement;
    public bool NeedsReview => privacy.IsRequired;
    public long Revision { get; private set; }

    public PhotoSession(PhotoScene scene, bool hasReplacement = false, long revision = 0)
    {
        history = new(scene, EqualityComparer<PhotoScene>.Default, 60);
        Revision = revision;
        if (hasReplacement) privacy.SourceChanged();
    }

    public bool Commit(PhotoScene next)
    {
        if (next.RemainingPixels < 0 || next.Layers.Length > 1000) throw new PhotoLimitException();
        if (next == Scene) return false;
        var before = Scene;
        history.Record(next);
        if (!next.Assets.SequenceEqual(before.Assets))
        {
            // Several replacements should not retain sixty full-resolution originals.
            var seen = new HashSet<PhotoAsset>();
            long pixels = 0;
            int keep = 0;
            foreach (var state in history.States.Reverse())
            {
                pixels += state.Assets.Where(seen.Add).Sum(a => (long)a.Width * a.Height);
                if (pixels > PhotoAsset.MaximumPixels * 2) break;
                keep++;
            }
            history.TrimToLast(keep);
        }
        Changed(before);
        return true;
    }

    public void Undo() { var before = Scene; history.Undo(); Changed(before); }
    public void Redo() { var before = Scene; history.Redo(); Changed(before); }

    private void Changed(PhotoScene before)
    {
        Revision++;
        if (before.Source != Scene.Source || HasReplacement &&
            (before.Backdrop != Scene.Backdrop || before.Style.Canvas != Scene.Style.Canvas))
            privacy.SourceChanged();
        privacy.Observe(Scene.Crop, Scene.ReviewMarks);
    }

    public void Approve(long revision)
    {
        if (Revision != revision) throw new InvalidOperationException("The reviewed image has changed.");
        privacy.Confirm(Scene.Crop, Scene.ReviewMarks);
    }

    public PhotoScene ForOutput(long revision)
    {
        if (NeedsReview || Revision != revision) throw new InvalidOperationException("Review the current image before sharing.");
        return Scene;
    }
}
