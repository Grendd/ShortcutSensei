using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ShortcutSensei.Windows;

internal static class NativeMethods
{
    internal const uint ForegroundEvent = 3;
    internal const uint SkipOwnProcess = 2; // The default delivery mode is WINEVENT_OUTOFCONTEXT.
    internal const uint ProcessQueryLimitedInformation = 0x1000;
    internal const int HotkeyMessage = 0x0312;
    internal const int RawInputMessage = 0x00FF;
    internal const int MouseActivateMessage = 0x0021;
    internal const int MouseNoActivate = 3;
    internal const uint ModNoRepeat = 0x4000;
    internal const int ExtendedStyle = -20;
    internal const int ExNoActivate = 0x08000000;
    internal const int ExToolWindow = 0x00000080;
    internal const uint PositionNoSize = 0x0001;
    internal const uint PositionWithoutActivation = 0x0014 | PositionNoSize; // No size, Z-order change, or activation.

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rectangle
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage, Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint Type, Size;
        public nint Device, Message;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RawKeyboard
    {
        public ushort ScanCode, Flags, Reserved, VirtualKey;
        public uint Message, ExtraInformation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboardInput
    {
        public RawInputHeader Header;
        public RawInputData Data;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RawInputData
    {
        [FieldOffset(0)]
        public RawKeyboard Keyboard;
    }

    internal delegate void WinEventCallback(nint hook, uint type, nint window,
        int objectId, int childId, uint eventThread, uint eventTime);

    [return: MarshalAs(UnmanagedType.Bool)]
    internal delegate bool EnumWindowCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    internal static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        WinEventCallback callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    internal static bool IsKeyDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(ref RawInputDevice devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint input, uint command, out RawKeyboardInput data,
        ref uint size, uint headerSize);

    internal static bool ListenToKeyboard(nint window, bool listen)
    {
        var device = new RawInputDevice
        {
            UsagePage = 1, Usage = 6, // Generic desktop keyboard.
            Flags = listen ? 0x100u : 1u, // RIDEV_INPUTSINK, RIDEV_REMOVE.
            Target = listen ? window : 0
        };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<RawInputDevice>());
    }

    internal static bool TryReadKeyboard(nint input, out RawKeyboard keyboard)
    {
        uint size = (uint)Marshal.SizeOf<RawKeyboardInput>();
        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();
        uint copied = GetRawInputData(input, 0x10000003, out var data, ref size, headerSize);
        keyboard = data.Data.Keyboard;
        return copied != uint.MaxValue && copied >= headerSize + (uint)Marshal.SizeOf<RawKeyboard>() && data.Header.Type == 1;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint window, out Rectangle rectangle);

    [DllImport("user32.dll")]
    internal static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumChildWindows(nint window, EnumWindowCallback callback, nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetClassName(nint window, StringBuilder className, int capacity);

    [DllImport("kernel32.dll")]
    internal static extern SafeProcessHandle OpenProcess(uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        StringBuilder imageName, ref uint capacity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(nint window, int id);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    internal static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    internal static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y,
        int width, int height, uint flags);
}
