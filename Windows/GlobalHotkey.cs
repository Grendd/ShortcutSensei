using System;
using System.Windows.Input;
using System.Windows.Interop;

namespace ShortcutSensei.Windows;

internal sealed record HotkeyBinding(uint Modifiers, int VirtualKey)
{
    public static HotkeyBinding Default { get; } = new(3, 'K');
    public bool IsValid => Modifiers is > 0 and <= 15 && VirtualKey is > 0 and < 255;
    public string Label => ((Modifiers & 2) != 0 ? "Ctrl + " : "")
        + ((Modifiers & 1) != 0 ? "Alt + " : "")
        + ((Modifiers & 4) != 0 ? "Shift + " : "")
        + ((Modifiers & 8) != 0 ? "Win + " : "")
        + new KeyConverter().ConvertToInvariantString(KeyInterop.KeyFromVirtualKey(VirtualKey));
}

internal sealed class GlobalHotkey : IDisposable
{
    private int _id = 1;
    private readonly HwndSource _source;
    private readonly Action _onPressed;
    private bool _disposed;

    public HotkeyBinding Binding { get; private set; }
    public bool IsRegistered { get; private set; }
    public event Action? Changed;

    public GlobalHotkey(HotkeyBinding binding, Action onPressed)
    {
        Binding = binding;
        _onPressed = onPressed;
        _source = new HwndSource(new HwndSourceParameters("Shortcut Sensei hotkey")
        {
            ParentWindow = new nint(-3), // HWND_MESSAGE
            WindowStyle = 0
        });
        _source.AddHook(HandleMessage);
        IsRegistered = Register(_id, binding);
    }

    public bool TryChange(HotkeyBinding binding)
    {
        if (IsRegistered && Binding == binding)
            return true;

        int nextId = _id == 1 ? 2 : 1;
        if (!binding.IsValid || !Register(nextId, binding))
            return false;

        if (IsRegistered)
            NativeMethods.UnregisterHotKey(_source.Handle, _id);
        _id = nextId;
        Binding = binding;
        IsRegistered = true;
        Changed?.Invoke();
        return true;
    }

    private bool Register(int id, HotkeyBinding binding) => NativeMethods.RegisterHotKey(
        _source.Handle, id, binding.Modifiers | NativeMethods.ModNoRepeat, (uint)binding.VirtualKey);

    public void Reset()
    {
        if (TryChange(HotkeyBinding.Default))
            return;

        if (IsRegistered)
            NativeMethods.UnregisterHotKey(_source.Handle, _id);
        IsRegistered = false;
        Binding = HotkeyBinding.Default;
        Changed?.Invoke();
    }

    public bool IsChordDown() => IsRegistered && NativeMethods.IsKeyDown(Binding.VirtualKey)
        && ((Binding.Modifiers & 1) == 0 || NativeMethods.IsKeyDown(0x12))
        && ((Binding.Modifiers & 2) == 0 || NativeMethods.IsKeyDown(0x11))
        && ((Binding.Modifiers & 4) == 0 || NativeMethods.IsKeyDown(0x10))
        && ((Binding.Modifiers & 8) == 0 || NativeMethods.IsKeyDown(0x5B) || NativeMethods.IsKeyDown(0x5C));

    private nint HandleMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.HotkeyMessage && IsRegistered && wParam == _id)
        {
            handled = true;
            _onPressed();
        }

        return 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        if (IsRegistered)
            NativeMethods.UnregisterHotKey(_source.Handle, _id);
        _source.Dispose();
        _disposed = true;
    }
}
