using System.Runtime.Versioning;
using TinyClips.Core.Studio.Rendering;

namespace TinyClips.Core.Tests;

public sealed class StudioOverlayImageCacheTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void EvictionKeepsEveryImageInTheCurrentWorkingSetEvenWhenItExceedsEight()
    {
        var active = Enumerable.Range(0, 12).Select(index => $"active-{index}").ToArray();

        var evictions = StudioSceneRenderer.GetOverlayPictureEvictions(active, active.ToHashSet(StringComparer.OrdinalIgnoreCase));

        Assert.Empty(evictions);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void EvictionTrimsInactiveImagesButRetainsTheCurrentWorkingSet()
    {
        var active = Enumerable.Range(0, 3).Select(index => $"active-{index}").ToArray();
        var cached = active.Concat(Enumerable.Range(0, 7).Select(index => $"inactive-{index}")).ToArray();

        var evictions = StudioSceneRenderer.GetOverlayPictureEvictions(cached, active.ToHashSet(StringComparer.OrdinalIgnoreCase));

        Assert.Equal(2, evictions.Length);
        Assert.All(evictions, path => Assert.StartsWith("inactive-", path, StringComparison.Ordinal));
        Assert.Empty(evictions.Intersect(active, StringComparer.OrdinalIgnoreCase));
    }
}
