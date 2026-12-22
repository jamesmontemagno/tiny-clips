using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace TinyClips.Core.Studio.Rendering;

/// <summary>
/// Which of a run of decoded frames are kept, and which of them stands in for a time. The run
/// is the frames from a keyframe to a target; at most <c>capacity</c> are kept, evenly spaced:
/// every frame while there is room, then every second one, then every fourth, and so on. The
/// first frame of the run is always kept.
/// </summary>
internal sealed class StudioScrubWindow<T> where T : class
{
    private readonly int _capacity;
    private readonly Action<T> _drop;
    private readonly List<(long Time, T Frame)> _kept = [];
    private long _offered;

    public StudioScrubWindow(int capacity, Action<T> drop)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        _capacity = capacity;
        _drop = drop;
    }

    /// <summary>How many frames lie between two kept ones, counting the kept one: 1 keeps every frame.</summary>
    public int Stride { get; private set; } = 1;

    public int Count => _kept.Count;

    /// <summary>The time of the first frame of the run, the keyframe it starts at, or null when nothing is kept.</summary>
    public long? FirstTime => _kept.Count > 0 ? _kept[0].Time : null;

    /// <summary>The time of the last frame the run was decoded to. A later time is not covered.</summary>
    public long CoveredUntil { get; set; }

    /// <summary>Whether the next frame of the run is to be kept; call it once for every frame, in order.</summary>
    public bool ShouldKeep()
    {
        var keep = _offered % Stride == 0;
        if (keep && _kept.Count >= _capacity)
        {
            Thin();
            keep = _offered % Stride == 0;
        }

        _offered++;
        return keep;
    }

    public void Keep(long time, T frame) => _kept.Add((time, frame));

    /// <summary>The kept frame that shows at <paramref name="time"/>: the latest one at or before it.</summary>
    public bool TryFind(long time, out long frameTime, out T frame)
    {
        frameTime = 0;
        frame = null!;
        if (_kept.Count == 0 || time < _kept[0].Time || time > CoveredUntil)
        {
            return false;
        }

        var low = 0;
        var high = _kept.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_kept[middle].Time <= time)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        (frameTime, frame) = _kept[low];
        return true;
    }

    /// <summary>Drops every kept frame and starts a new run.</summary>
    public void Clear()
    {
        foreach (var (_, frame) in _kept)
        {
            _drop(frame);
        }

        _kept.Clear();
        _offered = 0;
        Stride = 1;
        CoveredUntil = 0;
    }

    private void Thin()
    {
        var write = 0;
        for (var read = 0; read < _kept.Count; read++)
        {
            if (read % 2 == 0)
            {
                _kept[write++] = _kept[read];
            }
            else
            {
                _drop(_kept[read].Frame);
            }
        }

        _kept.RemoveRange(write, _kept.Count - write);
        Stride *= 2;
    }
}

/// <summary>
/// The frames of one decode from a keyframe, kept in textures so that a backward drag can be
/// shown without decoding from that keyframe again for every step: a decoder only runs forward,
/// so reaching a frame behind the one it has just handed out costs a decode of the whole stretch
/// from the keyframe before it.
/// </summary>
/// <remarks>
/// A frame is shrunk on the GPU to the first mip level at which it is no more than
/// <see cref="MaxFrameBytes"/>, so a 1080p frame costs 2 MB (960×540), a 4K frame 2 MB too, and a
/// 720p one is kept whole at 3.5 MB. At most <see cref="BudgetBytes"/> are held, whatever the
/// frame size or the length of the keyframe interval: when the run is longer than that holds,
/// it is thinned to every second frame, every fourth, and so on. Not thread-safe; its owner
/// takes <see cref="StudioGraphicsDevice.Gate"/> around its calls, as for any use of the context.
/// A video source holds two: the run being dragged through and the one before it.
/// </remarks>
internal sealed class StudioScrubCache : IDisposable
{
    internal const int BudgetBytes = 32 * 1024 * 1024;
    internal const int MaxFrameBytes = 4 * 1024 * 1024;
    private const int MinCapacity = 8;
    private const int MaxLevel = 3;

    private readonly StudioGraphicsDevice _graphics;
    private readonly Stack<Slot> _free = new();
    private readonly StudioScrubWindow<Slot> _window;
    private readonly int _level;
    private readonly ID3D11Texture2D? _scratch;
    private readonly ID3D11ShaderResourceView? _scratchView;
    private static long _serial;
    private bool _disposed;

    private StudioScrubCache(StudioGraphicsDevice graphics, int width, int height, Format format, int level, ID3D11Texture2D? scratch, ID3D11ShaderResourceView? scratchView)
    {
        _graphics = graphics;
        Width = width;
        Height = height;
        Format = format;
        _level = level;
        _scratch = scratch;
        _scratchView = scratchView;
        CacheWidth = Math.Max(1, width >> level);
        CacheHeight = Math.Max(1, height >> level);
        Capacity = Math.Max(MinCapacity, BudgetBytes / (CacheWidth * CacheHeight * 4));
        _window = new StudioScrubWindow<Slot>(Capacity, _free.Push);
    }

    /// <summary>The size of the pictures it takes, and the format of their textures.</summary>
    public int Width { get; }

    public int Height { get; }

    public Format Format { get; }

    /// <summary>The size of a kept picture.</summary>
    public int CacheWidth { get; }

    public int CacheHeight { get; }

    /// <summary>How many halvings a kept picture has had.</summary>
    public int Level => _level;

    /// <summary>The most frames it holds at once.</summary>
    public int Capacity { get; }

    public int Count => _window.Count;

    /// <summary>The time of the first kept frame, or null when nothing is kept.</summary>
    public long? FirstTime => _window.FirstTime;

    /// <summary>The distance in frames between two kept ones in the current run.</summary>
    public int Stride => _window.Stride;

    /// <summary>Creates a cache for pictures of this size, or returns null when the device cannot shrink them.</summary>
    public static StudioScrubCache? TryCreate(StudioGraphicsDevice graphics, int width, int height, Format format)
    {
        if (width < 2 || height < 2)
        {
            return null;
        }

        var level = 0;
        while (level < MaxLevel && ((long)Math.Max(1, width >> level) * Math.Max(1, height >> level) * 4) > MaxFrameBytes)
        {
            level++;
        }

        try
        {
            if (level == 0)
            {
                return new StudioScrubCache(graphics, width, height, format, 0, null, null);
            }

            var support = graphics.Device.CheckFormatSupport(format);
            if (!support.HasFlag(FormatSupport.MipAutogen) || !support.HasFlag(FormatSupport.RenderTarget))
            {
                return null;
            }

            var scratch = graphics.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = (uint)(level + 1),
                ArraySize = 1,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            try
            {
                var view = graphics.Device.CreateShaderResourceView(scratch);
                return new StudioScrubCache(graphics, width, height, format, level, scratch, view);
            }
            catch
            {
                scratch.Dispose();
                throw;
            }
        }
        catch (SharpGenException)
        {
            return null;
        }
    }

    /// <summary>Whether it takes pictures of this size and format.</summary>
    public bool Fits(StudioGpuVideoFrame frame) =>
        frame.Width == Width && frame.Height == Height && frame.Texture.Description.Format == Format;

    /// <summary>Forgets what was kept and starts the run of a new decode.</summary>
    public void Begin() => _window.Clear();

    /// <summary>Whether the next frame of the run is to be kept. Call it once for every frame, in order.</summary>
    public bool ShouldKeep() => _window.ShouldKeep();

    /// <summary>Copies the picture of <paramref name="frame"/>, the frame that starts at <paramref name="time"/>, shrunk, into the cache.</summary>
    public void Keep(in StudioGpuVideoFrame frame, long time)
    {
        var slot = _free.Count > 0 ? _free.Pop() : new Slot(CreateTexture());
        try
        {
            lock (_graphics.Gate)
            {
                var context = _graphics.Context;
                var picture = new Box(0, 0, 0, frame.Width, frame.Height, 1);
                if (_level == 0)
                {
                    context.CopySubresourceRegion(slot.Texture, 0, 0, 0, 0, frame.Texture, frame.Subresource, picture);
                }
                else
                {
                    context.CopySubresourceRegion(_scratch!, 0, 0, 0, 0, frame.Texture, frame.Subresource, picture);
                    context.GenerateMips(_scratchView!);
                    context.CopySubresourceRegion(slot.Texture, 0, 0, 0, 0, _scratch!, (uint)_level, null);
                }
            }
        }
        catch
        {
            _free.Push(slot);
            throw;
        }

        // A texture is kept over for another picture later, so each picture gets a name of its own.
        // Negative, so that it is never taken for the stamp of a decoded frame, which is a time.
        // Shared by every cache, since a picture of one is told from a picture of another by it.
        slot.Stamp = -Interlocked.Increment(ref _serial);
        _window.Keep(time, slot);
    }

    /// <summary>States that the run was decoded up to <paramref name="time"/>, and so covers every time up to it.</summary>
    public void Cover(long time) => _window.CoveredUntil = time;

    /// <summary>The kept picture that stands in for <paramref name="time"/>: that of the latest kept frame at or before it.</summary>
    public bool TryGet(long time, out StudioGpuVideoFrame frame, out long frameTime)
    {
        frame = default;
        if (_disposed || !_window.TryFind(time, out frameTime, out var slot))
        {
            frameTime = 0;
            return false;
        }

        frame = new StudioGpuVideoFrame(slot.Texture, 0, CacheWidth, CacheHeight) { Stamp = slot.Stamp };
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.Clear();
        while (_free.Count > 0)
        {
            _free.Pop().Texture.Dispose();
        }

        _scratchView?.Dispose();
        _scratch?.Dispose();
    }

    private ID3D11Texture2D CreateTexture() => _graphics.Device.CreateTexture2D(new Texture2DDescription
    {
        Width = (uint)CacheWidth,
        Height = (uint)CacheHeight,
        MipLevels = 1,
        ArraySize = 1,
        Format = Format,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = BindFlags.ShaderResource,
        CPUAccessFlags = CpuAccessFlags.None,
        MiscFlags = ResourceOptionFlags.None,
    });

    private sealed class Slot(ID3D11Texture2D texture)
    {
        public ID3D11Texture2D Texture { get; } = texture;

        public long Stamp { get; set; }
    }
}
