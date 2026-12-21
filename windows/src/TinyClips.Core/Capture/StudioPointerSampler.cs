using System.Runtime.InteropServices;
using Microsoft.Win32;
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

    // The pointer size in Accessibility settings is CursorBaseSize: 32 pixels at size 1, 16 more
    // for each step up to size 15.
    private const int MinimumCursorBaseSize = 32;
    private const int MaximumCursorBaseSize = 256;

    // A system cursor is read at least this large, the largest image its resource has.
    private const int SystemCursorImageSide = 256;

    // The IDC_ values of the cursors Windows supplies, such as the arrow, the I-beam and the hand.
    private static readonly int[] SystemCursorIds =
        [32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651, 32671, 32672];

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
    private readonly HashSet<nint> _systemCursors = LoadSystemCursors();
    private int? _cursorBaseSize;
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
        ReadShape(cursor, IsSystemCursor(cursor), CursorBaseSize, _scale);

    /// <summary>
    /// A cursor's image and its size and hotspot in points. Windows draws a system cursor at the
    /// user's pointer size and the display's scale, but its handle holds the 32-pixel base art,
    /// so that size is worked out and the image read larger than it, which keeps a pointer that
    /// Studio draws many times larger sharp. Any other cursor is drawn at its own size.
    /// </summary>
    internal static StudioCursorShape? ReadShape(nint cursor, bool isSystemCursor, int cursorBaseSize, double scale)
    {
        scale = scale > 0 ? scale : 1;
        var side = isSystemCursor ? SystemCursorSide(cursorBaseSize, scale) : 0;
        var imageSide = side > 0 ? Math.Min(StudioCursorImage.MaximumSide, Math.Max(side, SystemCursorImageSide)) : 0;
        if (!TryCaptureShape(cursor, imageSide, out var pixels, out var width, out var height, out var hotX, out var hotY)
            || StudioCursorImage.EncodePng(pixels, width, height) is not { } image)
        {
            return null;
        }

        var unit = (side > 0 ? side / (double)Math.Max(width, height) : 1) / scale;
        return new StudioCursorShape
        {
            Image = image,
            Width = width * unit,
            Height = height * unit,
            HotX = hotX * unit,
            HotY = hotY * unit,
        };
    }

    private int CursorBaseSize => _cursorBaseSize ??= ReadCursorBaseSize();

    private bool IsSystemCursor(nint cursor) => _systemCursors.Contains(cursor);

    /// <summary>
    /// The pixels a system cursor is drawn at: 32 at pointer size 1 and 16 more for each step
    /// (<c>CursorBaseSize</c>), times the display's scale. Pointer size 3 on a 200% display is 128.
    /// </summary>
    internal static int SystemCursorSide(int cursorBaseSize, double scale) =>
        (int)Math.Min(
            StudioCursorImage.MaximumSide,
            Math.Round(Math.Clamp(cursorBaseSize, MinimumCursorBaseSize, MaximumCursorBaseSize) * (scale > 0 ? scale : 1)));

    /// <summary>The user's pointer size in Accessibility settings, as <c>CursorBaseSize</c>: 32 unless they have enlarged it.</summary>
    private static int ReadCursorBaseSize()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors");
            return key?.GetValue("CursorBaseSize") is int size ? Math.Clamp(size, MinimumCursorBaseSize, MaximumCursorBaseSize) : MinimumCursorBaseSize;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return MinimumCursorBaseSize;
        }
    }

    // The handles Windows gives for its own cursors are shared by every process, so a pointer
    // that an app set with LoadCursor(NULL, IDC_...) is one of these. An app's own cursor is not,
    // and Windows draws it at its own size.
    private static HashSet<nint> LoadSystemCursors()
    {
        var handles = new HashSet<nint>();
        foreach (var id in SystemCursorIds)
        {
            var handle = LoadCursorW(0, id);
            if (handle != 0)
            {
                handles.Add(handle);
            }
        }

        return handles;
    }

    /// <summary>
    /// Draws a cursor on black and on white and works out its straight-alpha pixels. An animated
    /// cursor gives its first frame. With <paramref name="side"/> above zero the cursor is read
    /// at that many pixels, from its resource where Windows can read it again at that size, and
    /// stretched where it cannot. Otherwise it is read at its own size.
    /// </summary>
    internal static bool TryCaptureShape(nint cursor, int side, out byte[] pixels, out int width, out int height, out int hotX, out int hotY)
    {
        pixels = [];
        width = 0;
        height = 0;
        hotX = 0;
        hotY = 0;
        var copy = side > 0 ? CopyImage(cursor, ImageCursor, side, side, LrCopyFromResource) : 0;
        var source = copy != 0 ? copy : cursor;
        try
        {
            if (!TryReadFrame(source, out width, out height, out hotX, out hotY))
            {
                return false;
            }

            if (side > 0 && copy == 0)
            {
                // The resource could not be read again at that size, so the image is stretched.
                var factor = side / (double)Math.Max(width, height);
                width = Math.Max(1, (int)Math.Round(width * factor));
                height = Math.Max(1, (int)Math.Round(height * factor));
                hotX = (int)Math.Round(hotX * factor);
                hotY = (int)Math.Round(hotY * factor);
            }

            if (width <= 0 || height <= 0 || width > StudioCursorImage.MaximumSide || height > StudioCursorImage.MaximumSide)
            {
                return false;
            }

            var onBlack = Draw(source, width, height, 0x00);
            var onWhite = onBlack is null ? null : Draw(source, width, height, 0xFF);
            if (onBlack is null || onWhite is null)
            {
                return false;
            }

            pixels = StudioCursorImage.ComposeStraightAlpha(onBlack, onWhite);
            return true;
        }
        finally
        {
            if (copy != 0)
            {
                DestroyCursor(copy);
            }
        }
    }

    // The size of a cursor's image and its hotspot, in pixels.
    private static bool TryReadFrame(nint cursor, out int width, out int height, out int hotX, out int hotY)
    {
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
            return true;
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
    private const uint ImageCursor = 2;
    private const uint LrCopyFromResource = 0x4000;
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

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW")]
    private static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport("user32.dll")]
    private static partial nint CopyImage(nint handle, uint type, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyCursor(nint cursor);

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
