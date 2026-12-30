using System;
using System.Collections.Generic;
using System.Windows.Interop;
using ShortcutSensei.Catalog;

namespace ShortcutSensei.Windows;

internal sealed class ShortcutUsageObserver : IDisposable
{
    private static readonly int[] ModifierKeys = [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    private readonly HwndSource _source;
    private readonly ForegroundTracker _tracker;
    private readonly ShortcutCatalog _catalog;
    private readonly UserState _state;
    private readonly ShortcutMatcher? _windowsMatcher;
    private readonly Dictionary<ShortcutProfile, ShortcutMatcher> _matchers = [];
    private readonly HashSet<int> _down = [];
    private bool _listening;
    private bool _canObserveWindow;
    private nint _window;
    private ShortcutProfile? _profile;
    private ShortcutMatcher? _matcher;

    public ShortcutUsageObserver(ForegroundTracker tracker, ShortcutCatalog catalog, UserState state)
    {
        _tracker = tracker;
        _catalog = catalog;
        _state = state;
        if (catalog.WindowsProfile is { } system)
            _windowsMatcher = new ShortcutMatcher(system);
        _source = new HwndSource(new HwndSourceParameters("Shortcut Sensei usage")
        {
            ParentWindow = new nint(-3), // HWND_MESSAGE
            WindowStyle = 0
        });
        _source.AddHook(HandleMessage);
    }

    public bool Start()
    {
        _listening = NativeMethods.ListenToKeyboard(_source.Handle, listen: true);
        return _listening;
    }

    public void Stop()
    {
        if (_listening)
            NativeMethods.ListenToKeyboard(_source.Handle, listen: false);
        _listening = false;
        ChangeWindow(0);
    }

    private nint HandleMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (!_listening || message != NativeMethods.RawInputMessage)
            return 0;

        nint foreground = NativeMethods.GetForegroundWindow();
        if (_window != foreground)
            ChangeWindow(foreground);

        if (_canObserveWindow && NativeMethods.TryReadKeyboard(lParam, out var keyboard))
            ReadKey(keyboard);

        // Keep default WM_INPUT handling so Windows can release its input data.
        return 0;
    }

    private void ChangeWindow(nint window)
    {
        _window = window;
        _matcher?.Reset();
        _windowsMatcher?.Reset();
        _matcher = null;
        _profile = null;
        _canObserveWindow = false;
        _down.Clear();
        if (window == 0)
            return;

        _tracker.Refresh();
        if (_tracker.Current is not { } current || current.Handle != window)
            return;

        _profile = _catalog.Find(current.ExecutableName, current.IsWindowsShell);
        if (_profile is { IsWindows: false } && !_matchers.TryGetValue(_profile, out _matcher))
            _matchers.Add(_profile, _matcher = new ShortcutMatcher(_profile));

        _canObserveWindow = _matcher is not null || _windowsMatcher is not null;
        if (!_canObserveWindow)
            return;

        foreach (int key in ModifierKeys)
        {
            if (NativeMethods.IsKeyDown(key))
                _down.Add(key);
        }
    }

    private void ReadKey(NativeMethods.RawKeyboard keyboard)
    {
        if (keyboard.VirtualKey is 0 or 0xFF || keyboard.ScanCode == 0xFF)
            return;

        bool extended = (keyboard.Flags & 2) != 0;
        int key = keyboard.VirtualKey switch
        {
            0x10 => keyboard.ScanCode == 0x36 ? 0xA1 : 0xA0,
            0x11 => extended ? 0xA3 : 0xA2,
            0x12 => extended ? 0xA5 : 0xA4,
            _ => keyboard.VirtualKey
        };

        if ((keyboard.Flags & 1) != 0)
        {
            _down.Remove(key);
            return;
        }

        if (!_down.Add(key) || ShortcutStroke.ModifierFor(key) != ShortcutModifiers.None)
            return;

        var modifiers = ShortcutModifiers.None;
        foreach (int held in _down)
            modifiers |= ShortcutStroke.ModifierFor(held);

        if (_down.Contains(0xA5) && modifiers.HasFlag(ShortcutModifiers.Control))
        {
            _matcher?.Reset(); // AltGr can look like Ctrl+Alt while entering text.
            _windowsMatcher?.Reset();
            return;
        }

        bool windows = _profile?.IsWindows == true || modifiers.HasFlag(ShortcutModifiers.Windows);
        var stroke = new ShortcutStroke(modifiers, key);
        long now = Environment.TickCount64;

        if (windows && _catalog.WindowsProfile is { } system && _windowsMatcher?.Press(stroke, now) is { } systemCommand)
        {
            _matcher?.Reset();
            _state.Record(system.UsageId, systemCommand);
            return;
        }

        if (!windows)
            _windowsMatcher?.Reset();

        if (_profile is { IsWindows: false } profile && _matcher?.Press(stroke, now) is { } command)
            _state.Record(profile.UsageId, command);
    }

    public void Dispose()
    {
        Stop();
        _source.Dispose();
    }
}
