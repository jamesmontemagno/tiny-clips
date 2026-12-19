using System.Collections.Immutable;
using Microsoft.UI.Xaml.Media.Imaging;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using Windows.Graphics.Imaging;

namespace TinyClips.App.ScreenshotEditor;

/// <summary>The dialog owns these pixels until Apply. Placement changes always start at the
/// original crop and ordered snapshots, never the previously scaled or recovered proposal.</summary>
internal sealed class ReplacementDraft(SoftwareBitmap bitmap, DocumentRevision revision,
    int oldWidth, int oldHeight, PixelRect? oldCrop, ImmutableArray<AnnotationSnapshot> marks) : IDisposable
{
    public SharedResource<EditorImage> Source { get; } = new(new EditorImage(bitmap));
    public DocumentRevision Revision { get; } = revision;
    private bool _isInstalled;

    public ScreenshotReplacement Propose(ReplacementPlacement placement) => ScreenshotReplacement.Map(
        oldWidth, oldHeight, oldCrop, marks, bitmap.PixelWidth, bitmap.PixelHeight, placement);

    internal void TransferOwnership() => _isInstalled = true;
    public void Dispose()
    {
        if (!_isInstalled) Source.Dispose();
    }
}

internal sealed partial class EditorController
{
    // Exactly one owner per source, shared by all of its history entries. Workers take leases.
    private readonly HashSet<SharedResource<EditorImage>> _historySources = [];
    private readonly ScreenshotPrivacyReview _review = new();
    public bool HasReplacement => _review.HasReplacement;
    public bool NeedsPrivacyReview => _review.IsRequired;
    public bool IsSwitchingSource { get; private set; }
    public bool IsLayoutFrozen => _isLayoutFrozen;
    public bool CanPublish => CanExport && !NeedsPrivacyReview && !IsSwitchingSource
        && (!HasReplacement || ActiveAnnotation is null);
    public DocumentRevision Revision => _revision.Current;
    public event EventHandler? ReplacementControlsChanged;
    public event EventHandler? ReplacementSourceChanged;

    private void PruneHistorySources()
    {
        if (_historySources.Count < 2) return;
        var retained = _history.States.Select(s => s.Source).ToHashSet();
        _historySources.RemoveWhere(owner =>
        {
            if (retained.Contains(owner)) return false;
            owner.Dispose();
            return true;
        });
    }

    public bool ConfirmPrivacy(DocumentRevision revision)
    {
        if (!CanExport || !IsCurrent(revision) || !NeedsPrivacyReview) return false;
        _review.Confirm(_appliedCrop, _history.Current.Annotations.Select(a => a.Snapshot));
        return true;
    }

    private void RestartReplacementOutput()
    {
        _review.SourceChanged();
        ReplacementSourceChanged?.Invoke(this, EventArgs.Empty);
    }

    public ReplacementDraft CreateReplacement(SoftwareBitmap bitmap)
    {
        VerifyAccess();
        return new(bitmap, Revision, SourcePixelWidth, SourcePixelHeight, _appliedCrop,
            [.. CaptureHistoryState().Annotations.Select(a => a.Snapshot)]);
    }

    public EditorRenderSnapshot PreviewReplacement(ReplacementDraft draft, ScreenshotReplacement proposal)
    {
        VerifyAccess();
        if (!IsCurrent(draft.Revision)) throw new OperationCanceledException();
        var frame = proposal.Frame;
        var expand = ExpandCanvasForAnnotations && proposal.Crop is null;
        var overflow = expand ? AnnotationOverflowMath.Compute(proposal.Marks, frame.Width, frame.Height) : default;
        var layout = CreateFrameLayout(frame.Width, frame.Height, overflow);
        var scale = (int)Math.Clamp(120_000 / Math.Max(layout.FrameSize.Width, layout.FrameSize.Height), 1, 100);
        var state = CreateRenderState(proposal.Marks, layout, scale, includeBackground: true, expand);
        return LeaseSnapshot(draft.Source, state, proposal.Crop);
    }

    public IEnumerable<(int Index, AnnotationSnapshot Mark, MarkOverflow Overflow)> OutsideMarks()
    {
        var entries = _history.Current.Annotations;
        for (var index = 0; index < entries.Length; index++)
        {
            var mark = entries[index].Snapshot;
            var overflow = ScreenshotReplacement.Overflow(mark, OutputRect);
            if (overflow != MarkOverflow.None) yield return (index, mark, overflow);
        }
    }

    public void BringIntoFrame(int index, DocumentRevision revision)
    {
        if (!CanApplyLook || !IsCurrent(revision)) return;
        var entry = _history.Current.Annotations[index];
        var moved = ScreenshotReplacement.BringIntoFrame(entry.Snapshot, OutputRect);
        var (dx, dy) = ScreenshotCropFrame.Offset(OutputRect, _view);
        entry.Annotation.RestoreSnapshot(ScreenshotCropFrame.Translate(moved, dx, dy));
        if (!ReferenceEquals(moved, entry.Snapshot)) MarkDirty();
        SetTool(EditTool.Select);
        SelectedAnnotation = entry.Annotation;
        SelectionChanged?.Invoke(this, SelectedAnnotation);
        AnnotationsStructureChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task ApplyReplacementAsync(ReplacementDraft draft, ScreenshotReplacement proposal, CancellationToken token)
    {
        VerifyAccess();
        if (!IsCurrent(draft.Revision, token) || !CanApplyLook) throw new OperationCanceledException();
        if (proposal.IsCropEmpty) throw new InvalidOperationException("The proposed crop has no pixels. Choose a different placement.");
        var state = _history.Current with
        {
            Source = draft.Source,
            Crop = proposal.Crop,
            Annotations = _annotations.Select((mark, i) => new AnnotationState(mark, proposal.Marks[i])).ToArray(),
        };
        return SwitchSourceAsync(state, () =>
        {
            _history.EndGroup();
            _history.Record(state);
            _historySources.Add(draft.Source);
            draft.TransferOwnership();
        }, token);
    }

    /// <summary>Apply, Undo and Redo prepare the actual displayed region first. A failed upload,
    /// canceled request or late result cannot advance history or touch the current edit.</summary>
    private async Task SwitchSourceAsync(EditorHistoryState state, Action advance, CancellationToken token)
    {
        var revision = Revision;
        var sourceOwner = state.Source!;
        using var lease = sourceOwner.Acquire();
        var source = lease.Value.Bitmap;
        var view = ScreenshotCropFrame.Resolve(state.Crop, source.PixelWidth, source.PixelHeight);
        SoftwareBitmapSource? preview = null;
        SharedResource<EditorImage>? regionOwner = null;
        IsSwitchingSource = true;
        ReplacementControlsChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            var bitmap = source;
            if (state.Crop is not null)
            {
                bitmap = await Task.Run(() => CopyRegion(source, view), token);
                regionOwner = new(new EditorImage(bitmap));
            }
            preview = new SoftwareBitmapSource();
            await SetPreviewBitmapAsync(preview, bitmap);
            if (!IsCurrent(revision, token)) throw new OperationCanceledException();

            CancelActiveAnnotation();
            CancelDocumentWork();
            _viewRequest++;
            _viewFailures = 0;
            _revision.ReplaceDocument();
            advance();
            var previous = PreviewSource;
            if (!ReferenceEquals(_imageOwner, _sourceOwner)) _imageOwner?.Dispose();
            _sourceOwner = sourceOwner;
            _source = source;
            _imageOwner = regionOwner ?? sourceOwner;
            regionOwner = null;
            _bitmap = bitmap;
            _view = view;
            PreviewSource = preview;
            preview = null;
            _appliedCrop = state.Crop;
            Tool = EditTool.Select;
            RestartReplacementOutput();
            ApplyHistory(state);
            ImageChanged?.Invoke(this, EventArgs.Empty);
            CropChanged?.Invoke(this, EventArgs.Empty);
            BackgroundChanged?.Invoke(this, EventArgs.Empty);
            ToolChanged?.Invoke(this, Tool);
            previous?.Dispose();
        }
        finally
        {
            preview?.Dispose();
            regionOwner?.Dispose();
            IsSwitchingSource = false;
            if (!_isDisposed) ReplacementControlsChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
