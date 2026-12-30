using System.Globalization;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;

namespace TinyClips.App.ViewModels;

/// <summary>One editor, one current measurement and one sequential preview cursor.</summary>
internal sealed class GifEditorSession(GifEditorSource source) : IAsyncDisposable
{
    private readonly SemaphoreSlim _measureGate = new(1, 1);
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private CancellationTokenSource? _measurement;
    private GifFrameReader? _reader;
    private GifExport? _reading;
    private GifExport? _previewed;
    private bool _closed;

    public GifEdit Edit { get; private set; } = new(source, 0, source.Count - 1, 1, null);
    public GifFitLimit? Limit { get; private set; }
    public GifFitResult? Result { get; private set; }
    public string? Error { get; private set; }
    public bool IsMeasuring => _measurement is not null;
    public bool CanSave => !_closed && (Limit is null || (Result?.Winner is { } winner && winner == _previewed));
    public bool ShowingFit { get; private set; }
    public IReadOnlyList<GifSample> Edited { get; private set; } = [];
    public IReadOnlyList<GifSample> Samples => ShowingFit && Result?.Winner is { } fit ? fit.Samples : Edited;
    public long Duration => Edited[^1].Start + Edited[^1].Duration;
    public long JoinHeadEnd => Math.Min(100, Duration - Edit.FinalHoldCentiseconds);
    public long JoinTailStart => Duration - Edit.FinalHoldCentiseconds - JoinHeadEnd;
    public string SelectionSummary => source.Count == 1
        ? AppText.Get("TrimOneSourceFrame") : AppText.Format("TrimSourceFrames", Edited.Count, source.Count);

    // Comparison changes Samples, not the file that Save writes.
    public string OutputSummary
    {
        get
        {
            if (Result?.Winner is { } winner)
            {
                var frames = AppText.Count("TrimFrames", winner.Samples.Count);
                return $"{AppText.Get("TrimFittedButton.Content")} · {winner.Width} × {winner.Height} · {frames} · {Duration / 100d:0.00} s";
            }
            var bounds = Edit.Bounds;
            return $"{(Limit is null ? "GIF" : AppText.Get("TrimEditedButton.Content"))} · {bounds.Width} × {bounds.Height} · {Duration / 100d:0.00} s";
        }
    }

    internal static string FileSizeStatus(long bytes, long limit, bool includeBytes = false)
    {
        string Size(long count, long? cap = null)
        {
            if (count < 1_000) return AppText.Count("TrimBytes", count);
            var mb = count >= 1_000_000;
            var amount = count / (mb ? 1_000_000m : 1_000m);
            // Within half a rounding step, keep enough digits to show which side of the limit we're on.
            var nearLimit = cap is { } threshold && Math.Abs(count - threshold) <= (mb ? 5_000 : 50);
            var value = amount.ToString(nearLimit ? "#,##0.######" : mb ? "#,##0.##" : "#,##0.#");
            var label = $"{value} {(mb ? "MB" : "KB")}";
            return includeBytes ? AppText.Format("TrimByteDetails", label, count.ToString("N0", CultureInfo.CurrentCulture)) : label;
        }

        var size = Size(bytes, limit);
        if (bytes < limit) return AppText.Format("TrimSize", size);
        return bytes == limit
            ? AppText.Format("TrimAtLimit", size)
            : AppText.Format("TrimOverLimit", size, Size(bytes - limit));
    }

    public event Action? Changed;

    public Task UpdateAsync(GifEdit edit, GifFitLimit? limit, bool retry = false)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!ReferenceEquals(edit.Source, source)) throw new ArgumentException("The GIF source changed.", nameof(edit));
        if (!retry && edit == Edit && limit == Limit && Edited.Count > 0) return Task.CompletedTask;
        if (edit != Edit || Edited.Count == 0) Edited = edit.Schedule();
        Edit = edit;
        Limit = limit;
        CancelPending();
        Result = null;
        _previewed = null;
        Error = null;
        ShowingFit = false;
        if (limit is not { Bytes: > 0 } cap)
        {
            Changed?.Invoke();
            return Task.CompletedTask;
        }

        var job = _measurement = new CancellationTokenSource();
        Changed?.Invoke();
        return MeasureAsync(job, edit, cap);
    }

    private async Task MeasureAsync(CancellationTokenSource job, GifEdit edit, GifFitLimit cap)
    {
        using (job)
        {
            try
            {
                await Task.Delay(300, job.Token);
                await _measureGate.WaitAsync(job.Token);
                try
                {
                    var result = await Task.Run(() => GifFitter.MeasureAsync(edit, cap, job.Token), job.Token);
                    // A native encoder can finish after Cancel, or after the user returned to an
                    // identical edit. Only the request that still owns this slot may enable Save.
                    if (job != _measurement) return;
                    Result = result;
                    ShowingFit = result.Winner is not null;
                }
                finally { _measureGate.Release(); }
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                if (job != _measurement) return;
                Error = AppText.Format("TrimMeasureError", ex.Message);
            }
            if (job != _measurement) return;
            _measurement = null;
            Changed?.Invoke();
        }
    }

    private void CancelPending()
    {
        var pending = _measurement;
        _measurement = null;
        pending?.Cancel();
    }

    public void Cancel()
    {
        if (!IsMeasuring) return;
        CancelPending();
        Changed?.Invoke();
    }

    public void SelectPreview(bool fitted) => ShowingFit = fitted && Result?.Winner is not null;

    public void PreviewDisplayed(GifExport output)
    {
        if (!_closed && ShowingFit && output == Result?.Winner) _previewed = output;
    }

    public Task<CapturedFrame> ReadAsync(long time, bool cropping, CancellationToken token)
    {
        var fit = ShowingFit && !cropping ? Result?.Winner : null;
        var index = fit is not null
            ? GifEdit.AtTime(fit.Samples, time)
            : Edited[GifEdit.AtTime(Edited, time)].SourceIndex;
        var crop = fit is null && !cropping ? Edit.Crop : null;
        return Task.Run(async () =>
        {
            await _previewGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                if (_reader is null || fit != _reading)
                {
                    _reader?.Dispose();
                    _reading = fit;
                    _reader = fit?.OpenReader() ?? source.OpenReader();
                }
                var frame = await _reader.ReadAsync(index, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return crop is { } bounds ? frame.Crop(bounds) : frame;
            }
            finally { _previewGate.Release(); }
        }, token);
    }

    public async Task<string> SaveAsync(string path, CancellationToken token)
    {
        if (!CanSave) throw new InvalidOperationException("Preview a GIF below the limit before saving.");
        var edit = Edit;
        var output = Result?.Winner ?? await Task.Run(() => GifFitter.TrimAsync(edit, token), token);
        if (_closed || edit != Edit || (Limit is not null && output != Result?.Winner))
            throw new InvalidOperationException("The GIF edit changed before saving.");
        return await output.SaveNewAsync(path, token);
    }

    public async ValueTask DisposeAsync()
    {
        if (_closed) return;
        _closed = true;
        CancelPending();
        await _previewGate.WaitAsync().ConfigureAwait(false);
        try { _reader?.Dispose(); }
        finally { _previewGate.Release(); }
        await _measureGate.WaitAsync().ConfigureAwait(false);
        try { await source.DisposeAsync().ConfigureAwait(false); }
        finally { _measureGate.Release(); }
    }
}
