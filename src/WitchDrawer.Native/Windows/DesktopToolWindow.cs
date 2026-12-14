using System.Runtime.InteropServices;

namespace WitchDrawer.Native.Windows;

/// <summary>
/// Applies the native window behavior used by desktop boxes.
/// </summary>
public sealed class DesktopToolWindow
{
    public const int SystemCommandMessage = 0x0112;

    private const uint WindowSizeMessage = 0x0005;
    private const nint SizeRestored = 0;
    private const int WindowOwnerIndex = -8;
    private const int ExtendedStyleIndex = -20;
    private const nint ExtendedStyleAppWindow = 0x00040000;
    private const nint ExtendedStyleToolWindow = 0x00000080;
    private const nint ExtendedStyleNoActivate = 0x08000000;
    private const uint GetWindowOwner = 4;
    private const nint SystemCommandMask = 0xFFF0;
    private const nint SystemCommandMinimize = 0xF020;

    private const uint SetWindowPositionNoSize = 0x0001;
    private const uint SetWindowPositionNoMove = 0x0002;
    private const uint SetWindowPositionNoZOrder = 0x0004;
    private const uint SetWindowPositionNoActivate = 0x0010;
    private const uint SetWindowPositionFrameChanged = 0x0020;
    private const uint SetWindowPositionNoOwnerZOrder = 0x0200;
    private const int ShowWithoutActivation = 4;

    internal const uint SendToBottomFlags =
        SetWindowPositionNoMove
        | SetWindowPositionNoSize
        | SetWindowPositionNoActivate
        | SetWindowPositionNoOwnerZOrder;

    private static readonly nint WindowPositionTopMost = -1;
    private static readonly nint WindowPositionNotTopMost = -2;
    private static readonly nint WindowPositionBottom = 1;

    private readonly nint _handle;
    private nint _originalOwner;
    private nint _desktopOwner;

    public DesktopToolWindow(nint handle)
    {
        if (handle == nint.Zero)
        {
            throw new ArgumentException("A valid window handle is required.", nameof(handle));
        }

        _handle = handle;
    }

    public nint Handle => _handle;

    public bool IsAlive => IsWindow(_handle);

    public bool IsDesktopHosted =>
        _desktopOwner != nint.Zero
        && IsWindow(_desktopOwner)
        && GetWindow(_handle, GetWindowOwner) == _desktopOwner;

    public static int TaskbarCreatedMessage { get; } =
        unchecked((int)RegisterWindowMessageW("TaskbarCreated"));

    /// <summary>
    /// Marks the window as a tool window so Windows excludes it from Alt+Tab,
    /// attaches it to the desktop shell when available, and puts it at the
    /// bottom of the normal top-level window Z order. WS_EX_NOACTIVATE 阻止
    /// 点击激活：点击不再触发 Windows 的默认"激活并抬升"，盒子不会在点击瞬间
    /// 浮出其他窗口再被压回（消除点击闪帧）。程序化 Activate() 不受此限制。
    /// </summary>
    public void Configure()
    {
        var extendedStyle = GetWindowLongPtr(_handle, ExtendedStyleIndex);
        extendedStyle |= ExtendedStyleToolWindow | ExtendedStyleNoActivate;
        extendedStyle &= ~ExtendedStyleAppWindow;
        SetWindowLongPtr(_handle, ExtendedStyleIndex, extendedStyle);
        SetWindowPos(
            _handle,
            nint.Zero,
            0,
            0,
            0,
            0,
            SetWindowPositionNoMove
            | SetWindowPositionNoSize
            | SetWindowPositionNoZOrder
            | SetWindowPositionNoActivate
            | SetWindowPositionNoOwnerZOrder
            | SetWindowPositionFrameChanged);

        TryAttachToDesktop();
        SendToBottom();
    }

    /// <summary>
    /// Makes the Shell desktop the owner of this top-level WPF window. An owned
    /// window stays above its owner without entering the system-wide topmost
    /// band, so Show Desktop no longer requires a visible Z-order correction.
    ///
    /// A true WorkerW child is not used here: cross-process SetParent changes
    /// the WPF window's DPI hosting context and transparent WPF child windows
    /// are not composed reliably by Explorer. Ownership keeps the HWND top-level
    /// and preserves WPF rendering, input and per-monitor DPI behavior.
    /// </summary>
    public bool TryAttachToDesktop()
    {
        if (!IsAlive)
        {
            _desktopOwner = nint.Zero;
            return false;
        }

        var shellWindow = GetShellWindow();
        if (shellWindow == nint.Zero || !IsWindow(shellWindow))
        {
            RestoreOriginalOwner();
            return false;
        }

        var currentOwner = GetWindow(_handle, GetWindowOwner);
        if (currentOwner == shellWindow)
        {
            _desktopOwner = shellWindow;
            return true;
        }

        if (_originalOwner == nint.Zero
            && currentOwner != nint.Zero
            && IsWindow(currentOwner))
        {
            _originalOwner = currentOwner;
        }

        SetWindowLongPtr(_handle, WindowOwnerIndex, shellWindow);
        if (GetWindow(_handle, GetWindowOwner) != shellWindow)
        {
            RestoreOriginalOwner();
            return false;
        }

        _desktopOwner = shellWindow;
        return true;
    }

    public void SendToBottom()
    {
        if (!IsAlive)
        {
            return;
        }

        SetWindowPos(
            _handle,
            WindowPositionBottom,
            0,
            0,
            0,
            0,
            SendToBottomFlags);
    }

    /// <summary>
    /// Clears cross-process Shell desktop ownership before the HWND is destroyed,
    /// avoiding synchronous cross-process owner teardown with Explorer.
    /// </summary>
    public void DetachFromDesktop()
    {
        _desktopOwner = nint.Zero;
        if (!IsAlive)
        {
            return;
        }

        var targetOwner = _originalOwner != nint.Zero && IsWindow(_originalOwner)
            ? _originalOwner
            : nint.Zero;
        if (GetWindow(_handle, GetWindowOwner) != targetOwner)
        {
            SetWindowLongPtr(_handle, WindowOwnerIndex, targetOwner);
        }
    }

    /// <summary>
    /// Raises the box above the Shell desktop without leaving it topmost.
    /// Show Desktop puts Progman/WorkerW ahead of normal windows, so a plain
    /// HWND_TOP/NOTOPMOST request can be ignored. A synchronous topmost pulse
    /// crosses that Shell boundary, and the second call immediately returns
    /// the box to the normal band before the compositor presents a frame.
    /// </summary>
    public void BringAboveDesktop()
    {
        if (IsDesktopHosted)
        {
            return;
        }

        SetWindowPos(
            _handle,
            WindowPositionTopMost,
            0,
            0,
            0,
            0,
            SetWindowPositionNoMove | SetWindowPositionNoSize | SetWindowPositionNoActivate);

        SetWindowPos(
            _handle,
            WindowPositionNotTopMost,
            0,
            0,
            0,
            0,
            SetWindowPositionNoMove | SetWindowPositionNoSize | SetWindowPositionNoActivate);
    }

    private void RestoreOriginalOwner()
    {
        _desktopOwner = nint.Zero;
        if (_originalOwner != nint.Zero && IsWindow(_originalOwner))
        {
            SetWindowLongPtr(_handle, WindowOwnerIndex, _originalOwner);
        }
    }

    /// <summary>
    /// Restores a window minimized directly by the shell without activating it.
    /// This is the fallback for Show Desktop implementations which bypass
    /// <see cref="SystemCommandMessage"/>.
    /// </summary>
    public void RestoreWithoutActivation()
    {
        ShowWindow(_handle, ShowWithoutActivation);
    }

    /// <summary>
    /// Replays the current client size notification for a window whose HWND was
    /// hidden and shown without changing its native bounds. WPF uses WM_SIZE to
    /// arrange its root visual; an unchanged native size otherwise does not emit
    /// the notification needed to restore a manual-size layout.
    /// </summary>
    public bool SynchronizeClientSize()
    {
        if (!IsAlive || !GetClientRect(_handle, out var clientBounds))
        {
            return false;
        }

        var width = clientBounds.Right - clientBounds.Left;
        var height = clientBounds.Bottom - clientBounds.Top;
        if (width <= 0
            || height <= 0
            || width > ushort.MaxValue
            || height > ushort.MaxValue)
        {
            return false;
        }

        _ = SendMessage(
            _handle,
            WindowSizeMessage,
            SizeRestored,
            PackSize(width, height));
        return true;
    }

    public static bool IsMinimizeSystemCommand(int message, nint command)
    {
        return message == SystemCommandMessage
            && (command & SystemCommandMask) == SystemCommandMinimize;
    }

    private static nint GetWindowLongPtr(nint windowHandle, int index)
    {
        return nint.Size == 8
            ? GetWindowLongPtr64(windowHandle, index)
            : GetWindowLong32(windowHandle, index);
    }

    private static nint SetWindowLongPtr(nint windowHandle, int index, nint value)
    {
        return nint.Size == 8
            ? SetWindowLongPtr64(windowHandle, index, value)
            : SetWindowLong32(windowHandle, index, value);
    }

    private static nint PackSize(int width, int height) =>
        unchecked((nint)(uint)(width | (height << 16)));

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern nint GetWindowLong32(nint windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern nint GetWindowLongPtr64(nint windowHandle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern nint SetWindowLong32(nint windowHandle, int index, nint value);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern nint SetWindowLongPtr64(nint windowHandle, int index, nint value);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint windowHandle, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint windowHandle, out NativeRect bounds);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(
        nint windowHandle,
        uint message,
        nint wordParameter,
        nint longParameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string messageName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint windowHandle,
        nint windowInsertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint windowHandle, int command);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

}
