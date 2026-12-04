using System.Diagnostics;
using System.Runtime.InteropServices;
using TinyClips.Core.Capture;

namespace TinyClips.App;

/// <summary>A resolved snap hierarchy for the pointer position (<see cref="X"/>, <see cref="Y"/>) in physical pixels.</summary>
internal readonly record struct RegionSnapProbeResult(long Token, int X, int Y, RegionSnapTarget? Target);

internal interface IRegionSnapAutomationSession : IDisposable
{
    IReadOnlyList<RegionSnapElement> ChainAt(nint hwnd, int x, int y, TimeSpan budget);
}

/// <summary>
/// Finds the app content under the pointer for region-selection snapping. Windows come from a
/// front-to-back snapshot taken when snapping starts (so our own overlays never win the
/// hit-test), and the element chain inside a window comes from UI Automation on a dedicated MTA
/// thread. Discovery is read-only: it only reads bounds and control types, never invokes,
/// focuses or selects anything. Requests are coalesced to the latest pointer position, and UIA
/// timeouts plus a per-probe budget keep a slow or hung target app from stalling selection.
/// </summary>
internal sealed class RegionSnapProbe : IDisposable
{
    private const int HtCaption = 2;
    private const int WmNcHitTest = 0x0084;
    private const uint SmtoAbortIfHung = 0x0002;
    private static readonly TimeSpan ProbeBudget = TimeSpan.FromMilliseconds(250);

    private readonly WindowPickerTarget[] _targets;
    private readonly Action<RegionSnapProbeResult> _onResult;
    private readonly Func<IRegionSnapAutomationSession?> _createSession;
    private readonly Func<nint, int, int, bool> _isNonClient;
    private readonly object _gate = new();
    private readonly AutoResetEvent _signal = new(false);
    private (long Token, int X, int Y)? _pending;
    private long _token;
    private volatile bool _disposed;

    /// <param name="frontToBack">Top-level windows in z-order, excluding the selection overlays.</param>
    /// <param name="onResult">Called on the probe thread for each completed request.</param>
    public RegionSnapProbe(IReadOnlyList<WindowPickerTarget> frontToBack, Action<RegionSnapProbeResult> onResult)
        : this(frontToBack, onResult, UiaSession.TryCreate, IsNonClient)
    {
    }

    internal RegionSnapProbe(
        IReadOnlyList<WindowPickerTarget> frontToBack,
        Action<RegionSnapProbeResult> onResult,
        Func<IRegionSnapAutomationSession?> createSession,
        Func<nint, int, int, bool> isNonClient)
    {
        _targets = [.. frontToBack];
        _onResult = onResult;
        _createSession = createSession;
        _isNonClient = isNonClient;
        var thread = new Thread(Run) { IsBackground = true, Name = "TinyClips region snap probe" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>Queues a probe at a virtual-desktop physical-pixel point, replacing any pending one.</summary>
    public long Request(int x, int y)
    {
        long token;
        lock (_gate)
        {
            if (_disposed)
            {
                return 0;
            }

            token = ++_token;
            _pending = (token, x, y);
            _signal.Set();
        }

        return token;
    }

    /// <summary>Stops the probe. Does not wait for an in-flight UIA call, which may be slow.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pending = null;
            _signal.Set();
        }
    }

    private void Run()
    {
        IRegionSnapAutomationSession? uia = null;
        try
        {
            uia = _createSession();
            while (true)
            {
                _signal.WaitOne();
                (long Token, int X, int Y) request;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        break;
                    }

                    if (_pending is not { } pending)
                    {
                        continue;
                    }

                    request = pending;
                    _pending = null;
                }

                RegionSnapTarget? target = null;
                try
                {
                    target = Resolve(uia, request.X, request.Y);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Region snap probe failed: {ex}");
                }

                if (_disposed)
                {
                    break;
                }

                _onResult(new RegionSnapProbeResult(request.Token, request.X, request.Y, target));
            }
        }
        catch (Exception ex)
        {
            CaptureFlowTrace.Mark($"region: snap probe stopped ({ex.GetType().Name})");
            Debug.WriteLine($"Region snap probe stopped: {ex}");
        }
        finally
        {
            uia?.Dispose();
            lock (_gate)
            {
                _disposed = true;
                _signal.Dispose();
            }
        }
    }

    private RegionSnapTarget? Resolve(IRegionSnapAutomationSession? uia, int x, int y)
    {
        var index = WindowPickerGeometry.HitTest(_targets, x, y);
        if (index < 0)
        {
            return null;
        }

        var window = _targets[index];
        if (_isNonClient(window.Handle, x, y))
        {
            return RegionSnapGeometry.Resolve([], window.Bounds, x, y, nonClient: true);
        }

        var chain = uia?.ChainAt(window.Handle, x, y, ProbeBudget) ?? [];
        return RegionSnapGeometry.Resolve(chain, window.Bounds, x, y, nonClient: false);
    }

    /// <summary>
    /// True over the title bar or frame. The client rectangle covers standard frames; windows that
    /// draw their own title bar inside the client area (Explorer, browsers, Terminal) report it
    /// through <c>WM_NCHITTEST</c>, the same read-only query the system sends on every mouse move.
    /// </summary>
    private static bool IsNonClient(nint hwnd, int x, int y)
    {
        if (GetClientRect(hwnd, out var client))
        {
            var origin = new NativePoint { X = client.Left, Y = client.Top };
            if (ClientToScreen(hwnd, ref origin)
                && !WindowPickerGeometry.Contains(
                    new PixelRect(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top), x, y))
            {
                return true;
            }
        }

        var point = (nint)((y & 0xFFFF) << 16 | (x & 0xFFFF));
        return SendMessageTimeout(hwnd, WmNcHitTest, 0, point, SmtoAbortIfHung, 50, out var hit) != 0
            && hit == HtCaption;
    }

    /// <summary>
    /// A minimal UI Automation client. Calls go through COM vtable slots of IUIAutomation2,
    /// IUIAutomationTreeWalker, IUIAutomationCacheRequest and IUIAutomationElement, numbered as in
    /// UIAutomationClient.h (IUnknown occupies slots 0–2).
    /// </summary>
    private sealed unsafe class UiaSession : IRegionSnapAutomationSession
    {
        private const int MaxDepth = 40;
        private const int MaxSiblings = 400;
        private const int BoundingRectanglePropertyId = 30001;
        private const int ControlTypePropertyId = 30003;
        private const int IsOffscreenPropertyId = 30022;
        private const uint ClsctxInprocServer = 1;
        private const uint CoinitMultithreaded = 0;
        private const uint TimeoutMs = 1000;

        private static readonly Guid ClsidCUIAutomation8 = new("e22ad333-b25f-460c-83d0-0581107395c9");
        private static readonly Guid IidIUIAutomation2 = new("34723aff-0c9d-49d0-9896-7ab52df8cd8a");

        private readonly bool _uninitialize;
        private nint _automation;
        private nint _walker;
        private nint _cache;

        private UiaSession(bool uninitialize) => _uninitialize = uninitialize;

        public static UiaSession? TryCreate()
        {
            var session = new UiaSession(CoInitializeEx(0, CoinitMultithreaded) >= 0);
            try
            {
                var clsid = ClsidCUIAutomation8;
                var iid = IidIUIAutomation2;
                nint automation;
                Check(CoCreateInstance(&clsid, 0, ClsctxInprocServer, &iid, &automation));
                session._automation = automation;

                // IUIAutomation2::put_ConnectionTimeout (61) / put_TransactionTimeout (63).
                Call(automation, 61, TimeoutMs);
                Call(automation, 63, TimeoutMs);

                nint walker;
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(automation, 14))(automation, &walker));
                session._walker = walker;

                nint cache;
                Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(automation, 20))(automation, &cache));
                session._cache = cache;
                foreach (var property in new[] { BoundingRectanglePropertyId, ControlTypePropertyId, IsOffscreenPropertyId })
                {
                    Check(((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(cache, 3))(cache, property));
                }

                return session;
            }
            catch (Exception ex)
            {
                CaptureFlowTrace.Mark($"region: UI Automation unavailable ({ex.GetType().Name})");
                Debug.WriteLine($"Region snap UI Automation unavailable: {ex}");
                session.Dispose();
                return null;
            }
        }

        /// <summary>
        /// Walks the control view from the window down to the deepest on-screen element containing
        /// the point and returns that chain innermost first.
        /// </summary>
        public IReadOnlyList<RegionSnapElement> ChainAt(nint hwnd, int x, int y, TimeSpan budget)
        {
            var watch = Stopwatch.StartNew();
            var outermostFirst = new List<RegionSnapElement>();
            nint current;
            // IUIAutomation::ElementFromHandleBuildCache (10).
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_automation, 10))(
                    _automation, hwnd, _cache, &current) < 0 || current == 0)
            {
                return [];
            }

            try
            {
                for (var depth = 0; depth < MaxDepth && current != 0; depth++)
                {
                    if (TryRead(current, out var bounds, out var role, out _))
                    {
                        outermostFirst.Add(new RegionSnapElement(bounds, role));
                    }

                    if (watch.Elapsed > budget)
                    {
                        break;
                    }

                    var next = ChildContaining(current, x, y, watch, budget);
                    Release(current);
                    current = next;
                }
            }
            finally
            {
                Release(current);
            }

            outermostFirst.Reverse();
            return outermostFirst;
        }

        /// <summary>
        /// Returns the first on-screen child containing the point that itself has children, or
        /// else the first containing leaf. Preferring branches skips window-sized leaf surfaces
        /// such as Chromium's "Intermediate D3D Window" that sit in front of the real UI tree.
        /// </summary>
        private nint ChildContaining(nint parent, int x, int y, Stopwatch watch, TimeSpan budget)
        {
            nint child;
            // IUIAutomationTreeWalker::GetFirstChildElementBuildCache (10).
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_walker, 10))(
                    _walker, parent, _cache, &child) < 0)
            {
                return 0;
            }

            nint leaf = 0;
            for (var i = 0; child != 0 && i < MaxSiblings && watch.Elapsed <= budget; i++)
            {
                if (TryRead(child, out var bounds, out _, out var offscreen)
                    && !offscreen
                    && WindowPickerGeometry.Contains(bounds, x, y))
                {
                    if (HasChildren(child))
                    {
                        Release(leaf);
                        return child;
                    }

                    if (leaf == 0)
                    {
                        leaf = child;
                        AddRef(leaf);
                    }
                }

                nint sibling;
                // IUIAutomationTreeWalker::GetNextSiblingElementBuildCache (12).
                var hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_walker, 12))(
                    _walker, child, _cache, &sibling);
                Release(child);
                child = hr < 0 ? 0 : sibling;
            }

            Release(child);
            return leaf;
        }

        private bool HasChildren(nint element)
        {
            nint first;
            // IUIAutomationTreeWalker::GetFirstChildElement (4).
            if (((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(_walker, 4))(_walker, element, &first) < 0)
            {
                return false;
            }

            Release(first);
            return first != 0;
        }

        private static bool TryRead(nint element, out PixelRect bounds, out RegionSnapRole role, out bool offscreen)
        {
            NativeRect rect;
            int controlType;
            int isOffscreen;
            // IUIAutomationElement::get_CachedBoundingRectangle (75), get_CachedControlType (53),
            // get_CachedIsOffscreen (70).
            var ok = ((delegate* unmanaged[Stdcall]<nint, NativeRect*, int>)Slot(element, 75))(element, &rect) >= 0;
            bounds = ok ? new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top) : default;
            role = ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(element, 53))(element, &controlType) >= 0
                ? RoleFor(controlType)
                : RegionSnapRole.Other;
            offscreen = ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(element, 70))(element, &isOffscreen) >= 0
                && isOffscreen != 0;
            return ok && bounds.Width > 0 && bounds.Height > 0;
        }

        private static RegionSnapRole RoleFor(int controlType) => controlType switch
        {
            50037 => RegionSnapRole.TitleBar,
            50010 => RegionSnapRole.MenuBar,
            50018 or 50019 => RegionSnapRole.Tab,
            50021 => RegionSnapRole.ToolBar,
            50030 => RegionSnapRole.Document,
            50032 or 50033 => RegionSnapRole.Pane,
            50026 => RegionSnapRole.Group,
            50008 => RegionSnapRole.List,
            50023 => RegionSnapRole.Tree,
            50028 or 50036 => RegionSnapRole.Table,
            _ => RegionSnapRole.Other,
        };

        public void Dispose()
        {
            Release(_cache);
            Release(_walker);
            Release(_automation);
            _cache = _walker = _automation = 0;
            if (_uninitialize)
            {
                CoUninitialize();
            }
        }

        private static void* Slot(nint instance, int index) => (*(void***)instance)[index];

        private static void Call(nint instance, int slot, uint value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(instance, slot))(instance, value));

        private static void AddRef(nint instance) =>
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 1))(instance);

        private static void Release(nint instance)
        {
            if (instance != 0)
            {
                ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
            }
        }

        private static void Check(int hr)
        {
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
        }

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(nint reserved, uint coInit);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* instance);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint hwnd, ref NativePoint point);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(
        nint hwnd, int message, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
}
