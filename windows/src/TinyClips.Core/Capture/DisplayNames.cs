using System.Runtime.InteropServices;

namespace TinyClips.Core.Capture;

/// <summary>What Windows calls a display: the monitor's own name, and whether it is the computer's built-in panel.</summary>
public sealed record DisplayFriendlyName(string? FriendlyName, bool IsInternal);

/// <summary>
/// The names displays go by, for matching a Studio segment's display to one that is connected and
/// for saying which one is meant. Display numbers follow the order displays are listed in.
/// </summary>
public static partial class DisplayNames
{
    public const string BuiltIn = "Built-in Display";

    /// <summary>The name a display is best known by: its own, or "Built-in Display", or "Display N".</summary>
    public static string Label(int index, DisplayFriendlyName? name)
    {
        if (!string.IsNullOrWhiteSpace(name?.FriendlyName))
        {
            return name.FriendlyName.Trim();
        }

        return name?.IsInternal == true ? BuiltIn : $"Display {index + 1}";
    }

    /// <summary>Every name a display answers to, its best known first.</summary>
    public static IReadOnlyList<string> CandidateNames(int index, DisplayFriendlyName? name)
    {
        var names = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(name?.FriendlyName))
        {
            names.Add(name.FriendlyName.Trim());
        }

        if (name?.IsInternal == true)
        {
            names.Add(BuiltIn);
        }

        names.Add($"Display {index + 1}");
        return names;
    }

    /// <summary>
    /// The friendly names of the active displays by GDI device name (<see cref="MonitorInfo.DeviceName"/>).
    /// Empty when Windows does not say.
    /// </summary>
    public static IReadOnlyDictionary<string, DisplayFriendlyName> Query()
    {
        var names = new Dictionary<string, DisplayFriendlyName>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (QueryPaths() is not { } paths)
            {
                return names;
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
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || string.IsNullOrEmpty(source.ViewGdiDeviceName)
                    || names.ContainsKey(source.ViewGdiDeviceName))
                {
                    continue;
                }

                var target = new TargetDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetTargetName,
                        Size = (uint)Marshal.SizeOf<TargetDeviceName>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id,
                    },
                };
                if (DisplayConfigGetDeviceInfo(ref target) != 0)
                {
                    continue;
                }

                var friendly = string.IsNullOrWhiteSpace(target.MonitorFriendlyDeviceName) ? null : target.MonitorFriendlyDeviceName.Trim();
                names[source.ViewGdiDeviceName] = new DisplayFriendlyName(friendly, IsInternalTechnology(target.OutputTechnology));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            names.Clear();
        }

        return names;
    }

    private static PathInfo[]? QueryPaths()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out var pathCount, out var modeCount) != 0)
            {
                return null;
            }

            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            var result = QueryDisplayConfig(OnlyActivePaths, ref pathCount, paths, ref modeCount, modes, nint.Zero);
            if (result == 0)
            {
                return paths.AsSpan(0, (int)pathCount).ToArray();
            }

            // The displays changed between the two calls: ask again.
            if (result != ErrorInsufficientBuffer)
            {
                return null;
            }
        }

        return null;
    }

    private static bool IsInternalTechnology(uint technology) =>
        technology is TechnologyInternal or TechnologyDisplayPortEmbedded or TechnologyUdiEmbedded;

    private const uint OnlyActivePaths = 0x00000002;
    private const int ErrorInsufficientBuffer = 122;
    private const uint GetSourceName = 1;
    private const uint GetTargetName = 2;
    private const uint TechnologyDisplayPortEmbedded = 11;
    private const uint TechnologyUdiEmbedded = 13;
    private const uint TechnologyInternal = 0x80000000;

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        [Out] PathInfo[] paths,
        ref uint modeCount,
        [Out] ModeInfo[] modes,
        nint currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName request);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIndex;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSourceInfo SourceInfo;
        public PathTargetInfo TargetInfo;
        public uint Flags;
    }

    // Only allocated for QueryDisplayConfig to fill; never read.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo
    {
        public uint InfoType;
        public uint Id;
        public Luid AdapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public DeviceInfoHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetDeviceName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string MonitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string MonitorDevicePath;
    }
}
