namespace TinyClips.Core.Capture;

/// <summary>Interaction phase for the region selector's pixel-edge selection.</summary>
public enum RegionSelectionState
{
    Aiming,
    Anchored,
    Ready,
    Complete,
    Cancelled,
}

/// <summary>
/// Deterministic keyboard-selection state in display-local capture-pixel edges. The right and
/// bottom frame edges are valid coordinates, so a one-pixel selection can span adjacent edges.
/// </summary>
public sealed class RegionSelectionInteraction
{
    private readonly int _frameWidth;
    private readonly int _frameHeight;
    private (int X, int Y)? _anchor;
    private PixelRect? _readyRegion;

    public RegionSelectionInteraction(int frameWidth, int frameHeight, int initialX, int initialY)
    {
        if (frameWidth <= 0 || frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), "Frame dimensions must be positive.");
        }

        _frameWidth = frameWidth;
        _frameHeight = frameHeight;
        Aim = Clamp(initialX, initialY);
    }

    public RegionSelectionState State { get; private set; } = RegionSelectionState.Aiming;

    public (int X, int Y) Aim { get; private set; }

    /// <summary>True after keyboard input owns the virtual point, until a deliberate mouse press.</summary>
    public bool IsKeyboardOwned { get; private set; }

    public bool IsKeyboardInitiated { get; private set; }

    public (int X, int Y)? Anchor => _anchor;

    /// <summary>The live anchored region or fixed Ready region, including a zero-area anchored region.</summary>
    public PixelRect? Region => State switch
    {
        RegionSelectionState.Anchored when _anchor is { } anchor => Between(anchor, Aim),
        RegionSelectionState.Ready or RegionSelectionState.Complete => _readyRegion,
        _ => null,
    };

    public PixelRect? MoveByKeyboard(int deltaX, int deltaY, bool shift)
    {
        if (State is not (RegionSelectionState.Aiming or RegionSelectionState.Anchored))
        {
            return Region;
        }

        IsKeyboardOwned = true;
        IsKeyboardInitiated = true;
        var amount = shift ? 10 : 1;
        Aim = Clamp(Aim.X + (deltaX * amount), Aim.Y + (deltaY * amount));
        return Region;
    }

    /// <summary>
    /// Space anchors the first corner, then finishes a non-empty opposite-corner region. Repeated
    /// keydown events are ignored here as well as by the WinUI key-status check.
    /// </summary>
    public bool HandleSpace(bool isRepeat = false, bool requireConfirmation = true)
    {
        if (isRepeat || State is not (RegionSelectionState.Aiming or RegionSelectionState.Anchored))
        {
            return false;
        }

        IsKeyboardOwned = true;
        IsKeyboardInitiated = true;
        if (State == RegionSelectionState.Aiming)
        {
            _anchor = Aim;
            State = RegionSelectionState.Anchored;
            return true;
        }

        return FinishKeyboardSelection(requireConfirmation);
    }

    /// <summary>
    /// Finishes an anchored keyboard region at the current virtual crosshair. Callers use this
    /// for either Space or a click that does not move the pointer.
    /// </summary>
    public bool FinishKeyboardSelection(bool requireConfirmation = true)
    {
        if (State != RegionSelectionState.Anchored)
        {
            return false;
        }

        var region = Between(_anchor!.Value, Aim);
        if (region.Width == 0 || region.Height == 0)
        {
            return false;
        }

        _readyRegion = region;
        State = requireConfirmation ? RegionSelectionState.Ready : RegionSelectionState.Complete;
        return true;
    }

    public bool Confirm()
    {
        if (State != RegionSelectionState.Ready || Region is not { Width: > 0, Height: > 0 })
        {
            return false;
        }

        State = RegionSelectionState.Complete;
        return true;
    }

    public bool Cancel()
    {
        if (State is RegionSelectionState.Complete or RegionSelectionState.Cancelled)
        {
            return false;
        }

        State = RegionSelectionState.Cancelled;
        return true;
    }

    /// <summary>Updates the virtual point from a genuine mouse movement, without unfreezing Ready.</summary>
    public PixelRect? MoveByMouse(int x, int y)
    {
        if (State is not (RegionSelectionState.Aiming or RegionSelectionState.Anchored))
        {
            return Region;
        }

        Aim = Clamp(x, y);
        return Region;
    }

    /// <summary>A deliberate mouse drag replaces any in-progress or reviewed selection.</summary>
    public void BeginMouseSelection(int x, int y)
    {
        Aim = Clamp(x, y);
        _anchor = null;
        _readyRegion = null;
        State = RegionSelectionState.Aiming;
        IsKeyboardOwned = false;
        IsKeyboardInitiated = false;
    }

    /// <summary>Places a freeform or snapped region into the fixed Ready/review phase.</summary>
    public bool ReviewMouseRegion(PixelRect region)
    {
        if (region.Width <= 0 || region.Height <= 0
            || region.X < 0 || region.Y < 0
            || region.X + region.Width > _frameWidth
            || region.Y + region.Height > _frameHeight
            || State is RegionSelectionState.Complete or RegionSelectionState.Cancelled)
        {
            return false;
        }

        _readyRegion = region;
        _anchor = null;
        Aim = (region.X + region.Width, region.Y + region.Height);
        State = RegionSelectionState.Ready;
        IsKeyboardOwned = false;
        IsKeyboardInitiated = false;
        return true;
    }

    private PixelRect Between((int X, int Y) first, (int X, int Y) second) =>
        new(
            Math.Min(first.X, second.X),
            Math.Min(first.Y, second.Y),
            Math.Abs(second.X - first.X),
            Math.Abs(second.Y - first.Y));

    private (int X, int Y) Clamp(int x, int y) =>
        (Math.Clamp(x, 0, _frameWidth), Math.Clamp(y, 0, _frameHeight));
}
