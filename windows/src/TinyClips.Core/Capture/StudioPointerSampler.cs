using System.Runtime.InteropServices;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Capture;

/// <summary>
/// Samples the pointer of a Studio recording on its own thread, so a screen that does not change
/// (which makes Windows.Graphics.Capture deliver no frames once the pointer is left out of them)
/// still records where the pointer goes. When the video has no pointer it also records the image
/// the system draws for it, once for each cursor handle it sees.
/// </summary>
internal sealed partial class StudioPointerSampler : IDisposable
{
    // Polled faster than samples are kept, so the kept ones lie close to 1/60 s apart and the
    // events file keeps to its 60 samples a second however the timer wakes.
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1.0 / 240);
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1.0 / 60);

    private const int CursorShowing = 0x00000001;

    // As on macOS: an app that keeps making new cursors must not grow events.json without bound.
    internal const int MaximumShapes = 64;

    private readonly RecordingTimeline _timeline;
    private readonly Func<bool> _isPaused;
    private readonly Func<TimeSpan, int, int, StudioPointSample?> _map;
    private readonly Action<StudioPointSample> _add;
    private readonly bool _recordShapes;
    private readonly double _scale;
    private readonly object _shapesGate = new();
    private readonly Dictionary<nint, string?> _shapeIds = [];
    private readonly List<StudioCursorShape> _shapes = [];
    private readonly FramePacer _pacer;
    private readonly Func<nint, StudioCursorShape?> _readShape;
    private StudioPointSample? _last;
    private TimeSpan? _lastTime;

    // When a window recording starts with the pointer off the window: the time of that first tick.
    private TimeSpan? _hiddenSince;

    /// <param name="timeline">The recording's clock, paused when the recording is.</param>
    /// <param name="isPaused">True while the recording is paused.</param>
    /// <param name="map">Makes a sample of a pointer at desktop pixels, or null to leave it out.</param>
    /// <param name="add">Keeps a sample. Called on the sampler's thread.</param>
    /// <param name="recordShapes">True when the video has no pointer, so its images and visibility are recorded.</param>
    /// <param name="scale">Pixels per point of the captured screen.</param>
    public StudioPointerSampler(
        RecordingTimeline timeline,
        Func<bool> isPaused,
        Func<TimeSpan, int, int, StudioPointSample?> map,
        Action<StudioPointSample> add,
        bool recordShapes,
        double scale)
        : this(timeline, isPaused, map, add, recordShapes, scale, null)
    {
    }

    /// <param name="readShape">
    /// Reads a cursor handle's image and hotspot in points, without an id, or null when it cannot.
    /// Tests pass their own; by default the system draws it.
    /// </param>
    internal StudioPointerSampler(
        RecordingTimeline timeline,
        Func<bool> isPaused,
        Func<TimeSpan, int, int, StudioPointSample?> map,
        Action<StudioPointSample> add,
        bool recordShapes,
        double scale,
        Func<nint, StudioCursorShape?>? readShape)
    {
        _readShape = readShape ?? ReadSystemShape;
        _timeline = timeline;
        _isPaused = isPaused;
        _map = map;
        _add = add;
        _recordShapes = recordShapes;
        _scale = scale > 0 ? scale : 1;
        _pacer = new FramePacer(PollInterval, Tick, "TinyClips.StudioPointerSampler");
    }

    /// <summary>The pointer images seen so far, in the order they were first seen.</summary>
    public StudioCursorShape[] Shapes
    {
        get
        {
            lock (_shapesGate)
            {
                return [.. _shapes];
            }
        }
    }

    public void Start() => _pacer.Start();

    private void Tick()
    {
        if (_isPaused() || _timeline.IsPaused)
        {
            return;
        }

        var time = _timeline.Elapsed;
        if (time < TimeSpan.Zero)
        {
            return;
        }

        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info))
        {
            return;
        }

        Observe(time, info.ptScreenPos.X, info.ptScreenPos.Y, (info.flags & CursorShowing) != 0, info.hCursor);
    }

    /// <summary>Records what one tick saw of the pointer at a time on the recording's clock.</summary>
    internal void Observe(TimeSpan time, int x, int y, bool showing, nint cursor)
    {
        var offWindow = false;
        if (_map(time, x, y) is not { } sample)
        {
            // Off a captured window the pointer cannot be placed. Hide it there, or Studio would
            // draw it frozen at the last place it was inside the window.
            if (!_recordShapes)
            {
                return;
            }

            if (_last is not { } previous)
            {
                _hiddenSince ??= time;
                return;
            }

            if (previous.Hidden == true)
            {
                return;
            }

            sample = previous with { Time = time, Hidden = true };
            offWindow = true;
        }

        if (_recordShapes && !offWindow)
        {
            var hidden = !showing || cursor == 0;
            var shape = hidden ? _last?.Shape : ShapeId(cursor);
            sample = sample with { Shape = shape, Hidden = hidden ? true : null };
        }

        // A resting pointer adds nothing: samples are steps, so the last one still applies.
        if (_last is { } last && last.X == sample.X && last.Y == sample.Y && last.CapturePoint == sample.CapturePoint
            && string.Equals(last.Shape, sample.Shape, StringComparison.Ordinal) && last.Hidden == sample.Hidden)
        {
            return;
        }

        // Kept at most 60 a second; a change too soon after the last is kept on a later tick.
        if (_lastTime is { } lastTime && time - lastTime < SampleInterval)
        {
            return;
        }

        // A window recording that started with the pointer off the window hides it until now,
        // at the place it first appears, so zoom and smoothing see no made-up position.
        if (_hiddenSince is { } since && _last is null && sample.Hidden != true && time - since >= SampleInterval)
        {
            _add(sample with { Time = since, Hidden = true });
        }

        _hiddenSince = null;
        _last = sample;
        _lastTime = time;
        _add(sample);
    }

    private string? ShapeId(nint cursor)
    {
        if (_shapeIds.TryGetValue(cursor, out var known))
        {
            return known;
        }

        string? id = null;
        lock (_shapesGate)
        {
            if (_shapes.Count >= MaximumShapes)
            {
                // Past the cap, a new cursor reuses the last image that was recorded.
                id = _shapes[^1].Id;
            }
        }

        if (id is not null)
        {
            _shapeIds[cursor] = id;
            return id;
        }

        try
        {
            if (_readShape(cursor) is { } shape)
            {
                lock (_shapesGate)
                {
                    id = (_shapes.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    _shapes.Add(shape with { Id = id });
                }
            }
            else
            {
                CaptureFlowTrace.Mark("studio pointer: a cursor image could not be read");
            }
        }
        catch (Exception ex)
        {
            // A cursor that cannot be drawn is not worth the recording; samples with it have no shape.
            CaptureFlowTrace.Mark($"studio pointer: cursor image failed: {ex.GetType().Name}");
        }

        _shapeIds[cursor] = id;
        return id;
    }

    private StudioCursorShape? ReadSystemShape(nint cursor) =>
        TryCaptureShape(cursor, out var pixels, out var width, out var height, out var hotX, out var hotY)
        && StudioCursorImage.EncodePng(pixels, width, height) is { } image
            ? new StudioCursorShape
            {
                Image = image,
                Width = width / _scale,
                Height = height / _scale,
                HotX = hotX / _scale,
                HotY = hotY / _scale,
            }
            : null;

    /// <summary>
    /// Draws a cursor at its own size on black and on white and works out its straight-alpha
    /// pixels. An animated cursor gives its first frame.
    /// </summary>
    private static bool TryCaptureShape(nint cursor, out byte[] pixels, out int width, out int height, out int hotX, out int hotY)
    {
        pixels = [];
        width = 0;
        height = 0;
        hotX = 0;
        hotY = 0;
        if (!GetIconInfo(cursor, out var icon))
        {
            return false;
        }

        try
        {
            hotX = icon.xHotspot;
            hotY = icon.yHotspot;
            var sized = icon.hbmColor != 0 ? icon.hbmColor : icon.hbmMask;
            if (sized == 0 || GetObject(sized, Marshal.SizeOf<BITMAP>(), out var bitmap) == 0)
            {
                return false;
            }

            width = bitmap.bmWidth;

            // A monochrome cursor keeps its AND and XOR masks one above the other.
            height = icon.hbmColor != 0 ? bitmap.bmHeight : bitmap.bmHeight / 2;
        }
        finally
        {
            if (icon.hbmMask != 0)
            {
                DeleteObject(icon.hbmMask);
            }

            if (icon.hbmColor != 0)
            {
                DeleteObject(icon.hbmColor);
            }
        }

        if (width <= 0 || height <= 0 || width > StudioCursorImage.MaximumSide || height > StudioCursorImage.MaximumSide)
        {
            return false;
        }

        var onBlack = Draw(cursor, width, height, 0x00);
        var onWhite = onBlack is null ? null : Draw(cursor, width, height, 0xFF);
        if (onBlack is null || onWhite is null)
        {
            return false;
        }

        pixels = StudioCursorImage.ComposeStraightAlpha(onBlack, onWhite);
        return true;
    }

    private static byte[]? Draw(nint cursor, int width, int height, byte background)
    {
        var dc = CreateCompatibleDC(0);
        if (dc == 0)
        {
            return null;
        }

        try
        {
            var header = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
            };
            var section = CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
            if (section == 0 || bits == 0)
            {
                return null;
            }

            try
            {
                var previous = SelectObject(dc, section);
                try
                {
                    var length = width * height * 4;
                    var fill = new byte[length];
                    if (background != 0)
                    {
                        Array.Fill(fill, background);
                    }

                    Marshal.Copy(fill, 0, bits, length);
                    if (!DrawIconEx(dc, 0, 0, cursor, width, height, 0, 0, DiNormal))
                    {
                        return null;
                    }

                    GdiFlush();
                    var result = new byte[length];
                    Marshal.Copy(bits, result, 0, length);
                    return result;
                }
                finally
                {
                    SelectObject(dc, previous);
                }
            }
            finally
            {
                DeleteObject(section);
            }
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    public void Dispose() => _pacer.Dispose();

    private const int DiNormal = 0x0003;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public nint hCursor;
        public POINT ptScreenPos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public int xHotspot;
        public int yHotspot;
        public nint hbmMask;
        public nint hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorInfo(ref CURSORINFO info);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetIconInfo(nint icon, out ICONINFO info);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, int step, nint brush, int flags);

    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static partial int GetObject(nint handle, int size, out BITMAP bitmap);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER header, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint handle);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GdiFlush();
}
