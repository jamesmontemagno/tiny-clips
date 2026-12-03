using System.Runtime.InteropServices;

namespace TinyClips.Core.Capture;

/// <summary>Chooses how a capture target is read so HDR displays give correct SDR pixels.</summary>
internal static class HdrCaptureFormat
{
    /// <summary>
    /// The SDR white scale of the display the target is on (a window's nearest display) when that
    /// display is in HDR mode, so the capture should be read as FP16 and converted with
    /// <see cref="ScRgbConverter"/>; <see langword="null"/> to keep the 8-bit capture.
    /// </summary>
    public static float? SdrWhiteScaleFor(CaptureTarget target)
    {
        var monitor = target.IsWindow ? MonitorFromWindow(target.Hwnd, MonitorDefaultToNearest) : target.HMonitor;
        if (monitor == 0)
        {
            return null;
        }

        var info = new MonitorInfoEx { CbSize = Marshal.SizeOf<MonitorInfoEx>() };
        return GetMonitorInfo(monitor, ref info) ? DisplayNames.QueryHdrSdrWhiteScale(info.SzDevice) : null;
    }

    private const uint MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MonitorInfoEx info);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int CbSize;
        public Rect RcMonitor;
        public Rect RcWork;
        public uint DwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string SzDevice;
    }
}
