using System.Globalization;
using System.Runtime.InteropServices;
using TinyClips.Core.Capture;
using TinyClips.Core.Editing;
using Windows.Graphics.Imaging;

namespace TinyClips.Core.Tests;

public sealed class GifEditorTests
{
    // Independently authored 4x1 GIF: red, green patch/previous, blue patch/background, green patch.
    private static readonly byte[] Patches = Convert.FromBase64String(
        "R0lGODlhBAABAIEAAAAAAP8AAAD/AAAA/yH/C05FVFNDQVBFMi4wAwEAAAAh+QQFCgAAACwAAAAABAABAAACBAzDMAUAIfkEDTIAAAAsAAAAAAIAAQAAAgIEVQAh+QQJFAAAACwCAAAAAQABAAACAlwBACH5BAUjAAAALAMAAAABAAEAAAICVAEAOw==");

    private sealed class Lease : IAsyncDisposable
    {
        public int Releases { get; private set; }
        public ValueTask DisposeAsync() { Releases++; return ValueTask.CompletedTask; }
    }

    private static CapturedFrame Frame(int i)
    {
        var pixels = new byte[64 * 32 * 4];
        MemoryMarshal.Cast<byte, uint>(pixels).Fill(0xff000000u | (uint)(0x40 * (i + 1)) << 16);
        return new CapturedFrame(pixels, 64, 32);
    }

    private static GifEditorSource Selection(double[] starts, double duration) => GifEditorSource.FromVideo(
        64, 32, starts.Select(TimeSpan.FromSeconds).ToArray(), TimeSpan.FromSeconds(duration), "Take.gif",
        (i, _) => ValueTask.FromResult(Frame(i)), new Lease());

    [Fact]
    public void DecimalLimitsUseLocalSeparatorsAndRejectPartialOrOverflowingBytes()
    {
        var de = CultureInfo.GetCultureInfo("de-DE");
        Assert.Equal(1_250_000, GifFitLimit.Parse("1,25", true, de));
        Assert.Equal(1, GifFitLimit.Parse("0,001", false, de));
        foreach (var text in new[] { "", "0", "-1", "0,0001", "1,0001", "1.5", "10X", "9223372036854776" })
            Assert.Throws<FormatException>(() => GifFitLimit.Parse(text, false, de));
    }

    [Fact]
    public async Task VariableTimingRoundsBoundariesOnceAndSplitsLongHolds()
    {
        await using var source = Selection(Enumerable.Range(0, 301).Select(i => i / 30.0).ToArray(), 10.005);
        var edit = new GifEdit(source, 0, 300, 1, null);
        var schedule = edit.Schedule();
        Assert.Equal(1002, schedule.Sum(s => s.Duration));
        Assert.Equal(2, schedule[^1].Duration);
        Assert.Equal(1, GifEdit.AtTime(schedule, 3));
        Assert.Equal(1335, (edit with { Speed = 0.75 }).Schedule().Sum(s => s.Duration));
        await using var slow = Selection([0], 655.36);
        var split = GifEdit.SplitLongHolds(new GifEdit(slow, 0, 0, 1, null).Schedule());
        Assert.Equal([65534L, 2L], split.Select(s => s.Duration));
        Assert.Equal(65534L, split[1].Start);
    }

    [Fact]
    public async Task FinalHoldAddsOutputTimeOnlyToTheLastSelectedFrame()
    {
        await using var source = Selection([0, .1, .6], .8);
        var edit = new GifEdit(source, 1, 2, 2, null) { FinalHoldCentiseconds = 100 };
        Assert.Equal([new GifSample(1, 0, 25), new GifSample(2, 25, 110)], edit.Schedule());
        Assert.Equal([new GifSample(1, 0, 125)], (edit with { Last = 1 }).Schedule());
        Assert.Equal([new GifSample(1, 0, 25)], (edit with { Last = 1, FinalHoldCentiseconds = 0 }).Schedule());
        Assert.Throws<ArgumentException>(() => (edit with { FinalHoldCentiseconds = -1 }).Schedule());
    }

    [Fact]
    public async Task SavedVariableAndSingleFrameGifsKeepTheHoldAtTheSizeLimit()
    {
        var token = TestContext.Current.CancellationToken;
        using var folder = new TestFolder();
        await using var source = Selection([0, .1, .6], .8);
        var edit = new GifEdit(source, 0, 2, 2, null) { FinalHoldCentiseconds = 100 };
        var trimmed = await GifFitter.TrimAsync(edit, token);
        var path = await trimmed.SaveNewAsync(Path.Combine(folder.Path, "variable.gif"), token);
        var reopened = GifFile.Parse(await File.ReadAllBytesAsync(path, token), token);
        Assert.Equal([5, 25, 110], reopened.Frames.Select(frame => frame.Delay));

        var single = edit with { First = 1, Last = 1, Crop = new PixelRect(0, 0, 1, 1) };
        var bytes = (await GifFitter.TrimAsync(single, token)).ByteCount;
        var atLimit = await GifFitter.MeasureAsync(single, new(bytes, GifFitPriority.SharpText), token);
        Assert.Null(atLimit.Winner);
        Assert.Equal(bytes, atLimit.SmallestBytes);
        var fits = await GifFitter.MeasureAsync(single, new(bytes + 1, GifFitPriority.SharpText), token);
        var winner = Assert.IsType<GifExport>(fits.Winner);
        path = await winner.SaveNewAsync(Path.Combine(folder.Path, "single.gif"), token);
        reopened = GifFile.Parse(await File.ReadAllBytesAsync(path, token), token);
        Assert.Equal(125, Assert.Single(reopened.Frames).Delay);
    }

    [Fact]
    public async Task GridPrioritiesPreserveEndpointsPausesAndDuration()
    {
        await using var source = Selection([0, .03, .06, .09, .59, .62, .65], .69);
        var edit = new GifEdit(source, 0, 6, 1, new PixelRect(4, 3, 50, 20));
        var sharp = edit.Candidates(edit.Schedule(), GifFitPriority.SharpText).ToList();
        var smooth = edit.Candidates(edit.Schedule(), GifFitPriority.SmoothMotion).ToList();
        Assert.Equal(50, sharp[1].Width);
        Assert.True(sharp[1].Samples.Length < 7);
        Assert.Equal(40, smooth[1].Width);
        Assert.Equal(7, smooth[1].Samples.Length);
        Assert.InRange(sharp.Count, 2, 9);
        foreach (var pass in sharp.Concat(smooth))
        {
            Assert.Equal(0, pass.Samples[0].SourceIndex);
            Assert.Equal(6, pass.Samples[^1].SourceIndex);
            Assert.Contains(pass.Samples, sample => sample.SourceIndex == 3 && sample.Duration >= 50);
            Assert.Equal(69, pass.Samples.Sum(sample => sample.Duration));
        }
    }

    [Fact]
    public async Task IndependentDisposalFixtureReconstructsFirstKeptFrameAndPreservesTransparency()
    {
        var token = TestContext.Current.CancellationToken;
        var file = GifFile.Parse(Patches, token);
        using var reader = new GifFrameReader(file);
        const uint red = 0xffff0000, green = 0xff00ff00, blue = 0xff0000ff;
        Assert.Equal(new[] { red, red, blue, red }, Colors(await reader.ReadAsync(2, token)));
        Assert.Equal(new[] { red, red, 0u, green }, Colors(await reader.ReadAsync(3, token)));
        Assert.Equal(new[] { red, green, red, red }, Colors(await reader.ReadAsync(1, token)));

        using var folder = new TestFolder();
        var original = Path.Combine(folder.Path, "source.gif");
        await File.WriteAllBytesAsync(original, Patches, token);
        await using var source = await GifEditorSource.OpenAsync(original, token);
        var edit = new GifEdit(source, 1, 3, 1, new PixelRect(1, 0, 3, 1));
        var trimmed = await GifFitter.TrimAsync(edit, token);
        using var preview = trimmed.OpenReader();
        Assert.Equal(new[] { green, red, red }, Colors(await preview.ReadAsync(0, token)));
        Assert.Equal(new[] { red, blue, red }, Colors(await preview.ReadAsync(1, token)));
        Assert.Equal(new[] { red, 0u, green }, Colors(await preview.ReadAsync(2, token)));
        Assert.Equal(Patches, await File.ReadAllBytesAsync(original, token));

        static uint[] Colors(CapturedFrame frame) => MemoryMarshal.Cast<byte, uint>(frame.BgraPixels).ToArray();
    }

    [Fact]
    public async Task ExactCurrentBytesAreSavedWithoutOverwritingAndStrictlyBelowTheCap()
    {
        var token = TestContext.Current.CancellationToken;
        using var folder = new TestFolder();
        var path = Path.Combine(folder.Path, "result.gif");
        await using var source = Selection([0, .1, .6], .8);
        var edit = new GifEdit(source, 0, 2, 2, new PixelRect(4, 3, 32, 16));
        var result = await GifFitter.MeasureAsync(edit, new(1_000_000, GifFitPriority.SharpText), token);
        var winner = Assert.IsType<GifExport>(result.Winner);
        var published = await winner.SaveNewAsync(path, token);
        var expected = await File.ReadAllBytesAsync(published, token);
        Assert.Equal(winner.ByteCount, expected.Length);
        using (var stream = new MemoryStream(expected).AsRandomAccessStream())
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            Assert.Equal(32u, decoder.PixelWidth);
            Assert.Equal(16u, decoder.PixelHeight);
            Assert.Equal(3u, decoder.FrameCount);
            var delays = new List<ushort>();
            for (uint i = 0; i < 3; i++)
            {
                var frame = await decoder.GetFrameAsync(i);
                var properties = await frame.BitmapProperties.GetPropertiesAsync(["/grctlext/Delay"]);
                delays.Add((ushort)properties["/grctlext/Delay"].Value);
            }
            Assert.Equal([5, 25, 10], delays);
        }
        var copy = await winner.SaveNewAsync(path, token);
        Assert.NotEqual(path, copy);
        Assert.Equal(expected, await File.ReadAllBytesAsync(copy, token));
        await using var reopened = await GifEditorSource.OpenAsync(path, token);
        var full = new GifEdit(reopened, 0, 2, 1, null);
        var reuse = await GifFitter.MeasureAsync(full, new(expected.Length + 1, GifFitPriority.SmoothMotion), token);
        var reused = await Assert.IsType<GifExport>(reuse.Winner).SaveNewAsync(path, token);
        Assert.Equal(expected, await File.ReadAllBytesAsync(reused, token));

        var tiny = full with { First = 1, Crop = new PixelRect(0, 0, 1, 1), Last = 1 };
        var size = (await GifFitter.TrimAsync(tiny, token)).ByteCount;
        foreach (var limit in new[] { size - 1, size, size + 1 })
        {
            var fit = await GifFitter.MeasureAsync(tiny, new(limit, GifFitPriority.SharpText), token);
            Assert.Equal(size, fit.SmallestBytes);
            Assert.Equal(size < limit, fit.Winner is not null);
        }
        Assert.Equal(3, Directory.GetFiles(folder.Path).Length);
    }

    [Fact]
    public async Task VideoInputRejectsBadClocksAndWaitsForReadersBeforeReleasing()
    {
        Assert.Throws<ArgumentException>(() => Selection([0.01], 0.2));
        Assert.Throws<ArgumentException>(() => Selection([0, 0.1, 0.1], 0.2));
        Assert.Throws<ArgumentException>(() => Selection([0, 0.2], 0.2));
        var lease = new Lease();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = GifEditorSource.FromVideo(64, 32, [TimeSpan.Zero], TimeSpan.FromSeconds(1),
            "selection", async (i, _) => { await release.Task; return Frame(i); }, lease);
        using var reader = source.OpenReader();
        using var cts = new CancellationTokenSource();
        var frame = reader.ReadAsync(0, cts.Token).AsTask();
        cts.Cancel();
        var closing = source.DisposeAsync().AsTask();
        Assert.False(closing.IsCompleted);
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => frame);
        await closing;
        await source.DisposeAsync();
        Assert.Equal(1, lease.Releases);
    }

    private sealed class TestFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("GifEditorTests-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
