using System.Runtime.InteropServices;

namespace TinyClips.Core.Capture;

public static partial class DisplayNames
{
    /// <summary>
    /// The SDR white level of the display with this GDI device name (<see cref="MonitorInfo.DeviceName"/>),
    /// in units of 80 nits (scRGB 1.0), when that display is in HDR mode; otherwise <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// HDR mode is advanced color enabled without wide color enforced. Auto Color Management on an
    /// SDR display also enables advanced color but enforces wide color; those displays keep the
    /// 8-bit capture path, as before.
    /// </remarks>
    internal static float? QueryHdrSdrWhiteScale(string gdiDeviceName)
    {
        try
        {
            if (string.IsNullOrEmpty(gdiDeviceName) || QueryPaths() is not { } paths)
            {
                return null;
            }

            foreach (var path in paths)
            {
                var source = new SourceDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetSourceName,
                        Size = (uint)Marshal.SizeOf<SourceDeviceName>(),
                        AdapterId = path.SourceInfo.AdapterId,
                        Id = path.SourceInfo.Id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0
                    || !string.Equals(source.ViewGdiDeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var color = new AdvancedColorInfo
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetAdvancedColorInfo,
                        Size = (uint)Marshal.SizeOf<AdvancedColorInfo>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref color) != 0
                    || (color.Value & AdvancedColorEnabled) == 0
                    || (color.Value & WideColorEnforced) != 0)
                {
                    return null;
                }

                var white = new SdrWhiteLevel
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetSdrWhiteLevel,
                        Size = (uint)Marshal.SizeOf<SdrWhiteLevel>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id,
                    },
                };

                // SDRWhiteLevel is in thousandths of 80 nits: 1000 = 80 nits = scRGB 1.0.
                return DisplayConfigGetDeviceInfo(ref white) == 0 && white.Level > 0 ? white.Level / 1000f : null;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
        }

        return null;
    }

    private const uint GetAdvancedColorInfo = 9;
    private const uint GetSdrWhiteLevel = 11;
    private const uint AdvancedColorEnabled = 0x2;
    private const uint WideColorEnforced = 0x4;

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColorInfo request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SdrWhiteLevel request);

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdrWhiteLevel
    {
        public DeviceInfoHeader Header;
        public uint Level;
    }
}
