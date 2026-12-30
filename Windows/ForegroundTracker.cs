using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Threading;

namespace ShortcutSensei.Windows;

internal sealed record ActiveWindow(nint Handle, string? ExecutableName, bool IsWindowsShell = false);

internal sealed class ForegroundTracker
{
    private static readonly HashSet<string> ShellExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe", "ShellHost.exe"
    };

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _fallbackTimer;
    private readonly NativeMethods.WinEventCallback _onWinEvent;
    private nint _hook;
    private uint _currentProcessId;
    private bool _running;
    private bool _refreshPending;

    public ForegroundTracker(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _fallbackTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _fallbackTimer.Tick += (_, _) => Refresh();
        _onWinEvent = OnWinEvent;
    }

    public ActiveWindow? Current { get; private set; }
    public event Action? Changed;

    public void Start()
    {
        if (_running)
            return;

        _running = true;
        _hook = NativeMethods.SetWinEventHook(NativeMethods.ForegroundEvent, NativeMethods.ForegroundEvent,
            0, _onWinEvent, 0, 0, NativeMethods.SkipOwnProcess);
        if (_hook == 0)
            _fallbackTimer.Start();

        Refresh();
    }

    public void Stop()
    {
        _running = false;
        _fallbackTimer.Stop();
        if (_hook != 0)
        {
            NativeMethods.UnhookWinEvent(_hook);
            _hook = 0;
        }

        Current = null;
        _currentProcessId = 0;
    }

    public void Refresh()
    {
        if (!_running)
            return;

        nint window = NativeMethods.GetForegroundWindow();
        if (window == 0 || NativeMethods.GetWindowThreadProcessId(window, out uint processId) == 0)
        {
            SetCurrent(null, 0);
            return;
        }

        if (processId == Environment.ProcessId ||
            (Current?.Handle == window && _currentProcessId == processId))
            return;

        var className = new StringBuilder(256);
        NativeMethods.GetClassName(window, className, className.Capacity);
        string windowClass = className.ToString();

        // Opening the tray menu should leave the last application's shortcuts available.
        if (windowClass is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return;

        string? executable = GetExecutableName(processId);
        bool isDesktop = windowClass is "Progman" or "WorkerW"
            && string.Equals(executable, "explorer.exe", StringComparison.OrdinalIgnoreCase);
        bool isWindowsShell = isDesktop || (executable is not null && ShellExecutables.Contains(executable));

        SetCurrent(new ActiveWindow(window, executable, isWindowsShell), processId);
    }

    private void OnWinEvent(nint hook, uint type, nint window,
        int objectId, int childId, uint eventThread, uint eventTime)
    {
        if (!_running || _refreshPending)
            return;

        _refreshPending = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _refreshPending = false;
            Refresh();
        }));
    }

    private void SetCurrent(ActiveWindow? window, uint processId)
    {
        if (Current == window && _currentProcessId == processId)
            return;

        Current = window;
        _currentProcessId = processId;
        Changed?.Invoke();
    }

    private static string? GetExecutableName(uint processId)
    {
        using var process = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid)
            return null;

        var path = new StringBuilder(1024);
        uint length = (uint)path.Capacity;
        return NativeMethods.QueryFullProcessImageName(process, 0, path, ref length)
            ? Path.GetFileName(path.ToString())
            : null;
    }
}
