namespace TinyClips.App;

internal static class BuildFlavor
{
#if TINYCLIPS_STORE_BUILD
    public const bool IsStoreBuild = true;
#else
    public const bool IsStoreBuild = false;
#endif

    public const bool IsDirectBuild = !IsStoreBuild;

#if TINYCLIPS_NIGHTLY_BUILD
    /// <summary>The side-by-side Tiny Clips - Nightly package, updated from the nightly App Installer feed.</summary>
    public const bool IsNightlyBuild = true;
#else
    public const bool IsNightlyBuild = false;
#endif

    public const string DisplayName = IsNightlyBuild ? "Tiny Clips - Nightly" : "Tiny Clips";

    /// <summary>The commit a nightly was built from, or an empty string for any other build.</summary>
    public static string CommitSha { get; } = ReadCommit();

    /// <summary>The first seven characters of <see cref="CommitSha"/>.</summary>
    public static string ShortCommitSha => CommitSha.Length > 7 ? CommitSha[..7] : CommitSha;

    private static string ReadCommit()
    {
        return typeof(BuildFlavor).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "TinyClipsCommit")?.Value ?? string.Empty;
    }
}
