using System.Runtime.InteropServices;

namespace WitchDrawer.Native.Windows;

/// <summary>
/// Reports system-wide mouse button presses via WH_MOUSE_LL without polling.
/// The hook is installed on a dedicated background message-loop thread so a
/// busy WPF UI thread can never stall system-wide mouse input. Handlers are
/// dispatched asynchronously back to the constructing synchronization context
/// (normally the UI thread).
///
/// Desktop boxes carry WS_EX_NOACTIVATE: clicking one never activates the window
/// or the app, so neither Window.Deactivated nor Application.Deactivated fires
/// when the user then clicks the desktop. A low-level mouse hook is the only
/// reliable "click landed outside this box" signal left. Cost per button press
/// is a single hit-test plus one comparison per box; there is no polling, so
/// background CPU stays at zero while the mouse is idle.
/// </summary>
public sealed class GlobalMouseButtonMonitor : IDisposable
{
    private const int LowLevelMouseHook = 14; // WH_MOUSE_LL
    private const uint WmQuit = 0x0012;

    private const int LeftButtonDown = 0x0201; // WM_LBUTTONDOWN
    private const int NonClientLeftButtonDown = 0x00A1; // WM_NCLBUTTONDOWN
    private const int RightButtonDown = 0x0204; // WM_RBUTTONDOWN
    private const int NonClientRightButtonDown = 0x00A4; // WM_NCRBUTTONDOWN
    private const int MiddleButtonDown = 0x0207; // WM_MBUTTONDOWN
    private const int NonClientMiddleButtonDown = 0x00A7; // WM_NCMBUTTONDOWN

    private readonly HookCallback _callback;
    private readonly SynchronizationContext? _callbackContext;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private nint _hook;
    private int _disposed;

    public GlobalMouseButtonMonitor()
    {
        _callback = OnHookCallback;
        _callbackContext = SynchronizationContext.Current;

        using var installed = new ManualResetEventSlim(false);
        var hookThread = new Thread(() => RunHookLoop(installed))
        {
            IsBackground = true,
            Name = "PODO.GlobalMouseHook"
        };
        _hookThread = hookThread;
        hookThread.Start();
        installed.Wait(TimeSpan.FromSeconds(2));
    }

    /// <summary>
    /// Raised asynchronously on the constructing synchronization context for every
    /// system-wide button press. Parameters are screen coordinates in physical pixels.
    /// </summary>
    public event Action<int, int>? MouseButtonDown;

    public bool IsActive => Volatile.Read(ref _hook) != nint.Zero;

    /// <summary>
    /// Returns the handle of the window under the given screen point
    /// (physical pixels), or zero when no window is hit.
    /// </summary>
    public static nint HitTestWindowHandle(int screenX, int screenY)
    {
        return WindowFromPoint(new NativePoint { X = screenX, Y = screenY });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var hookThreadId = Volatile.Read(ref _hookThreadId);
        if (hookThreadId != 0)
        {
            _ = PostThreadMessage(hookThreadId, WmQuit, nint.Zero, nint.Zero);
        }

        var hookThread = _hookThread;
        if (hookThread is not null && hookThread != Thread.CurrentThread)
        {
            _ = hookThread.Join(500);
        }

        GC.SuppressFinalize(this);
    }

    private void RunHookLoop(ManualResetEventSlim installed)
    {
        Volatile.Write(ref _hookThreadId, GetCurrentThreadId());
        try
        {
            // Force creation of this thread's message queue before installing the hook.
            _ = PeekMessage(out _, nint.Zero, 0, 0, 0);
            var hook = SetWindowsHookEx(
                LowLevelMouseHook,
                _callback,
                GetModuleHandle(null),
                0);
            Volatile.Write(ref _hook, hook);
        }
        finally
        {
            try
            {
                installed.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (Volatile.Read(ref _hook) == nint.Zero)
        {
            return;
        }

        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            while (GetMessage(out var message, nint.Zero, 0, 0) > 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
            }
        }
        finally
        {
            var hook = Volatile.Read(ref _hook);
            if (hook != nint.Zero)
            {
                _ = UnhookWindowsHookEx(hook);
                Volatile.Write(ref _hook, nint.Zero);
            }
        }
    }

    private static bool IsButtonDownMessage(int message)
    {
        return message is LeftButtonDown
            or NonClientLeftButtonDown
            or RightButtonDown
            or NonClientRightButtonDown
            or MiddleButtonDown
            or NonClientMiddleButtonDown;
    }

    private nint OnHookCallback(int code, nint wordParameter, nint longParameter)
    {
        if (code >= 0
            && IsButtonDownMessage((int)wordParameter)
            && Volatile.Read(ref _disposed) == 0)
        {
            try
            {
                var data = Marshal.PtrToStructure<MouseHookStruct>(longParameter);
                var x = data.X;
                var y = data.Y;
                var callbackContext = _callbackContext;
                if (callbackContext is not null)
                {
                    callbackContext.Post(_ => RaiseMouseButtonDown(x, y), null);
                }
                else
                {
                    ThreadPool.QueueUserWorkItem(_ => RaiseMouseButtonDown(x, y));
                }
            }
            catch
            {
                // Exceptions must never escape a native callback boundary.
            }
        }

        return CallNextHookEx(Volatile.Read(ref _hook), code, wordParameter, longParameter);
    }

    private void RaiseMouseButtonDown(int x, int y)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            MouseButtonDown?.Invoke(x, y);
        }
        catch
        {
            // Handler exceptions must never escape posted callbacks.
        }
    }

    private delegate nint HookCallback(int code, nint wordParameter, nint longParameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookStruct
    {
        public int X;
        public int Y;
        public int MouseData;
        public int Flags;
        public int Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public NativePoint Point;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int hookType,
        HookCallback callback,
        nint module,
        uint threadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(
        nint hook,
        int code,
        nint wordParameter,
        nint longParameter);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(
        out NativeMessage message,
        nint window,
        uint messageFilterMin,
        uint messageFilterMax,
        uint removeMessage);

    [DllImport("user32.dll")]
    private static extern int GetMessage(
        out NativeMessage message,
        nint window,
        uint messageFilterMin,
        uint messageFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref NativeMessage message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(
        uint threadId,
        uint message,
        nint wParam,
        nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? moduleName);
}
