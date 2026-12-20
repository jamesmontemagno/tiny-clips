using System.Diagnostics;
using System.Runtime.InteropServices;
using TinyClips.Core.Studio;

namespace TinyClips.Core.Capture;

internal readonly record struct StudioShortcutSample(double Time, string Label);

internal sealed class StudioShortcutMonitor(Func<double?> activeTime) : IDisposable
{
    private const int KeyboardHook = 13;
    private const int KeyDown = 0x0100;
    private const int SystemKeyDown = 0x0104;
    private const uint Quit = 0x0012;
    private const uint Injected = 0x10;
    private readonly List<StudioShortcutSample> _samples = [];
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Thread? _thread;
    private uint _threadId;
    private bool _stopping;

    public Task<bool> StartAsync()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "TinyClips.StudioShortcutMonitor" };
        _thread.Start();
        return _ready.Task;
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        // Create this thread's message queue before allowing Stop to post to it.
        PeekMessage(out _, 0, 0, 0, 0);
        KeyboardProc callback = OnKey;
        var hook = SetWindowsHookEx(KeyboardHook, callback, GetModuleHandle(null), 0);
        if (hook == 0)
        {
            Debug.WriteLine($"Studio shortcut capture could not start: {Marshal.GetLastPInvokeError()}");
            _ready.SetResult(false);
            return;
        }

        _ready.SetResult(true);
        try
        {
            if (GetMessage(out _, 0, Quit, Quit) < 0)
                Debug.WriteLine($"Studio shortcut capture stopped: {Marshal.GetLastPInvokeError()}");
        }
        finally
        {
            UnhookWindowsHookEx(hook);
            GC.KeepAlive(callback);
        }
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code >= 0 && ((int)message is KeyDown or SystemKeyDown))
        {
            var key = Marshal.PtrToStructure<KeyboardData>(data);
            // Low-level hooks run before the new key state is applied.
            if ((key.Flags & Injected) == 0 && !IsDown((int)key.VirtualKey)
                && FormatLabel(key.VirtualKey, IsDown(0x11), IsDown(0x12), IsDown(0x10),
                    IsDown(0x5B) || IsDown(0x5C), IsDown(0xA5)) is { } label)
            {
                lock (_gate)
                {
                    if (!_stopping && activeTime() is { } time)
                        _samples.Add(new StudioShortcutSample(time, label));
                }
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static bool IsDown(int key) => GetAsyncKeyState(key) < 0;

    internal static string? FormatLabel(uint key, bool control, bool alt, bool shift, bool windows, bool rightAlt)
    {
        // AltGr can produce typed text and is often reported as Ctrl+Alt.
        if (rightAlt)
            return null;

        var label = key switch
        {
            0x1B => "Esc",
            0x0D => "Enter",
            0x09 => "Tab",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            _ when !(control || alt || windows) => null,
            >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)key).ToString(),
            0x20 => "Space",
            >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
            _ => null,
        };
        if (label is null)
            return null;
        return (control ? "Ctrl+" : "") + (alt ? "Alt+" : "") + (shift ? "Shift+" : "")
            + (windows ? "Win+" : "") + label;
    }

    internal static StudioAnnotation[] BuildAnnotations(IReadOnlyList<StudioShortcutSample> samples, double duration)
    {
        if (!double.IsFinite(duration) || duration <= 0)
            return [];

        var visible = samples.Where(sample => double.IsFinite(sample.Time) && sample.Time >= 0 && sample.Time < duration).ToArray();
        var annotations = new List<StudioAnnotation>(visible.Length);
        for (var i = 0; i < visible.Length; i++)
        {
            var sample = visible[i];
            var next = i + 1 < visible.Length ? visible[i + 1].Time : duration;
            var end = Math.Min(Math.Min(duration, next), sample.Time + 1.5);
            if (end > sample.Time)
            {
                annotations.Add(new StudioAnnotation
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Kind = StudioAnnotationKinds.Text,
                    Attach = StudioAnnotationAttach.Frame,
                    Start = sample.Time,
                    End = end,
                    X = 0.5,
                    Y = 0.12,
                    Text = sample.Label,
                    Style = StudioAnnotationStyle.Dark,
                });
            }
        }
        return annotations.ToArray();
    }

    public IReadOnlyList<StudioShortcutSample> Stop()
    {
        IReadOnlyList<StudioShortcutSample> result;
        lock (_gate)
        {
            _stopping = true;
            result = _samples.ToArray();
            _samples.Clear();
        }
        if (_thread is { IsAlive: true } thread)
        {
            if (PostThreadMessage(_threadId, Quit, 0, 0))
                thread.Join();
            else if (thread.IsAlive)
                Debug.WriteLine($"Studio shortcut monitor could not close its message queue: {Marshal.GetLastPInvokeError()}");
        }
        _thread = null;
        return result;
    }

    public void Dispose() => Stop();

    private delegate nint KeyboardProc(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int id, KeyboardProc callback, nint module, uint threadId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint thread, uint message, nuint wParam, nint lParam);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);
}
