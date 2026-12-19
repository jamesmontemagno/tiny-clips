using TinyClips.Core.Studio;

namespace TinyClips.Core.Editing;

/// <summary>One window, independent of Undo. Only the last successfully written copy can
/// be updated. Crossing a source boundary forgets that permission, never the inputs.</summary>
public sealed class ScreenshotReplacementFiles
{
    private readonly HashSet<string> _inputs = new(StringComparer.OrdinalIgnoreCase);
    private StudioExportTarget? _copy;
    private long _source;
    public string? CopyPath => _copy?.Path;

    public void Protect(string? input)
    {
        if (!string.IsNullOrEmpty(input)) _inputs.Add(input);
    }

    public void StartSource()
    {
        _source++;
        _copy = null;
    }

    private void Validate(StudioExportTarget target)
    {
        VideoEditorInput.RequirePermanentOutput(target.Path);
        if (new FileInfo(target.Path).LinkTarget is not null ||
            _inputs.Any(input => StudioExportTarget.Capture(input).NamesSameFile(target)))
            throw new IOException("This is a source image. Choose a new filename for the edited copy.");
    }

    public async Task<string> WriteAsync(string path, bool createNew, Func<string, CancellationToken, Task> encode,
        Func<bool> isCurrent, CancellationToken token)
    {
        var source = _source;
        void CheckCurrent()
        {
            token.ThrowIfCancellationRequested();
            if (source != _source || !isCurrent()) throw new OperationCanceledException("The image changed before saving.");
        }

        CheckCurrent();
        var target = StudioExportTarget.Capture(path);
        Validate(target);
        if (createNew && target.Length.HasValue)
            throw new IOException("That file already exists. Choose a new filename for the edited copy.");
        if (!createNew && (!target.Length.HasValue || target != _copy))
            throw new IOException("The saved copy changed. Use Save As to make a new copy.");

        var stage = ScreenshotExportFile.TemporaryPath(StudioExportTarget.ResolvePath(path));
        try
        {
            // Resume on the owning thread: no edits can interleave the revision check, atomic
            // move and publication of the new target. The encoder works off-thread.
            await encode(stage, token);
            CheckCurrent();
            Validate(target);
            var staged = StudioExportTarget.Capture(stage);
            target.Commit(stage); // Rechecks path/version; new files use overwrite: false.
            var saved = StudioExportTarget.Capture(target.Path);
            if (!staged.NamesSameFile(saved)) throw new IOException("The saved file changed. Use Save As.");
            _copy = saved;
            return saved.Path;
        }
        finally
        {
            File.Delete(stage);
        }
    }
}
