using TinyClips.Core.Capture;

namespace TinyClips.App;

internal sealed class RegionSnapSelection
{
    private RegionSnapTarget? _target;
    private int _level = -1;
    private PixelRect? _manualBounds;

    public RegionSnapElement? Selected =>
        _target is { } target && _level >= 0 && _level < target.Levels.Count
            ? target.Levels[_level]
            : null;

    public void Move(int x, int y)
    {
        if (_manualBounds is { } bounds && !WindowPickerGeometry.Contains(bounds, x, y))
        {
            _manualBounds = null;
        }
    }

    public void Update(RegionSnapTarget? target)
    {
        _target = target;
        if (target is null)
        {
            _level = -1;
            _manualBounds = null;
            return;
        }

        _level = RegionSnapGeometry.Retain(target, _manualBounds);
        if (_manualBounds is { } bounds && target.Levels[_level].Bounds != bounds)
        {
            _manualBounds = null;
        }
    }

    public void Step(int delta)
    {
        if (_target is not { } target)
        {
            return;
        }

        var next = RegionSnapGeometry.Step(_level, delta, target.Levels.Count);
        if (next != _level)
        {
            _level = next;
            _manualBounds = target.Levels[next].Bounds;
        }
    }
}
