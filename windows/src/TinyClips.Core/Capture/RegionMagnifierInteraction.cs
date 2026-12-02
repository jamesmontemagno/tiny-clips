namespace TinyClips.Core.Capture;

public static class RegionMagnifierInteraction
{
    public static bool ActiveAfterKeyDown(bool active, bool isRepeat) => isRepeat ? active : !active;
}
