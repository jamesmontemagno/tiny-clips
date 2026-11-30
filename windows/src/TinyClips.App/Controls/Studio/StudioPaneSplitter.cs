using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace TinyClips.App.Controls.Studio;

/// <summary>
/// The handle on the edge of a pane that sets how wide the pane is. A pointer drags it, the arrow
/// keys move it, and to a screen reader it is a slider whose value is the width.
/// </summary>
/// <remarks>
/// The handle does not resize anything itself. It asks for a width through
/// <see cref="ValueRequested"/>, and the owner gives it back what the pane ended up with through
/// <see cref="Update"/>. <see cref="Committed"/> comes when a drag or a key press is over, which
/// is when the width is worth keeping.
/// </remarks>
public sealed partial class StudioPaneSplitter : ContentControl
{
    private const double SmallChangeDip = 16;
    private const double LargeChangeDip = 64;

    private readonly Border _line;
    private double _dragStartX;
    private double _dragStartValue;
    private bool _isDragging;
    private bool _isPointerOver;

    public StudioPaneSplitter()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);

        _line = new Border
        {
            Width = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
            Opacity = 0,
            IsHitTestVisible = false,
        };
        Content = _line;

        PointerEntered += (_, _) =>
        {
            _isPointerOver = true;
            ShowLine();
        };
        PointerExited += (_, _) =>
        {
            _isPointerOver = false;
            ShowLine();
        };
        GotFocus += (_, _) => ShowLine();
        LostFocus += (_, _) => ShowLine();
    }

    /// <summary>Raised with the width, in pixels, that the pointer or the keyboard asked for.</summary>
    public event EventHandler<double>? ValueRequested;

    /// <summary>Raised when a drag has ended or a key has moved the handle.</summary>
    public event EventHandler? Committed;

    public double Minimum { get; private set; }

    public double Maximum { get; private set; }

    /// <summary>The width of the pane, as the owner last said.</summary>
    public double Value { get; private set; }

    /// <summary>Sets the range and the width the handle reports, and tells screen readers what changed.</summary>
    public void Update(double minimum, double maximum, double value)
    {
        var oldValue = Value;
        Minimum = minimum;
        Maximum = Math.Max(minimum, maximum);
        Value = Math.Min(Math.Max(value, Minimum), Maximum);

        if (oldValue == Value
            || !AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged)
            || FrameworkElementAutomationPeer.FromElement(this) is not { } peer)
        {
            return;
        }

        peer.RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, oldValue, Value);
    }

    /// <summary>Asks for a width, kept inside the range. Does nothing while the handle is disabled.</summary>
    public void RequestValue(double value)
    {
        if (IsEnabled && double.IsFinite(value))
        {
            ValueRequested?.Invoke(this, Math.Min(Math.Max(value, Minimum), Maximum));
        }
    }

    internal void RequestAndCommit(double value)
    {
        RequestValue(value);
        Committed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer))
        {
            return;
        }

        _isDragging = true;
        _dragStartX = e.GetCurrentPoint(null).Position.X;
        _dragStartValue = Value;
        e.Handled = true;
        ShowLine();
    }

    protected override void OnPointerMoved(PointerRoutedEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging)
        {
            return;
        }

        // Measured against the window and not against the handle, which moves as the pane does.
        var direction = FlowDirection == FlowDirection.RightToLeft ? -1 : 1;
        RequestValue(_dragStartValue + (direction * (e.GetCurrentPoint(null).Position.X - _dragStartX)));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerRoutedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag(e.Pointer);
    }

    protected override void OnPointerCanceled(PointerRoutedEventArgs e)
    {
        base.OnPointerCanceled(e);
        EndDrag(e.Pointer);
    }

    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag(null);
    }

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyStatus.IsMenuKeyDown)
        {
            return;
        }

        // A wider pane is to the right of where it was, which in a right-to-left layout is the other arrow.
        var direction = FlowDirection == FlowDirection.RightToLeft ? -1 : 1;
        double? target = e.Key switch
        {
            VirtualKey.Left => Value - (direction * SmallChangeDip),
            VirtualKey.Right => Value + (direction * SmallChangeDip),
            VirtualKey.Down => Value - SmallChangeDip,
            VirtualKey.Up => Value + SmallChangeDip,
            VirtualKey.PageDown => Value - LargeChangeDip,
            VirtualKey.PageUp => Value + LargeChangeDip,
            VirtualKey.Home => Minimum,
            VirtualKey.End => Maximum,
            _ => null,
        };

        if (target is { } value)
        {
            RequestAndCommit(value);
            e.Handled = true;
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new StudioPaneSplitterAutomationPeer(this);

    private void EndDrag(Pointer? pointer)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        if (pointer is not null)
        {
            ReleasePointerCapture(pointer);
        }

        ShowLine();
        Committed?.Invoke(this, EventArgs.Empty);
    }

    private void ShowLine() =>
        _line.Opacity = _isDragging ? 1
            : FocusState != FocusState.Unfocused ? 0.8
            : _isPointerOver ? 0.5
            : 0;
}

/// <summary>Makes a <see cref="StudioPaneSplitter"/> a slider to screen readers, with the width as its value.</summary>
public sealed partial class StudioPaneSplitterAutomationPeer(StudioPaneSplitter owner)
    : FrameworkElementAutomationPeer(owner), IRangeValueProvider
{
    private StudioPaneSplitter Splitter => (StudioPaneSplitter)Owner;

    bool IRangeValueProvider.IsReadOnly => !Splitter.IsEnabled;

    double IRangeValueProvider.Minimum => Splitter.Minimum;

    double IRangeValueProvider.Maximum => Splitter.Maximum;

    double IRangeValueProvider.Value => Splitter.Value;

    double IRangeValueProvider.SmallChange => 16;

    double IRangeValueProvider.LargeChange => 64;

    void IRangeValueProvider.SetValue(double value)
    {
        if (!Splitter.IsEnabled)
        {
            throw new ElementNotEnabledException();
        }

        Splitter.RequestAndCommit(value);
    }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

    protected override string GetClassNameCore() => nameof(StudioPaneSplitter);

    protected override object GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.RangeValue ? this : base.GetPatternCore(patternInterface);

    protected override bool IsContentElementCore() => true;

    protected override bool IsControlElementCore() => true;
}
