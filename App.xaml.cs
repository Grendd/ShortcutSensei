using System;
using System.Drawing;
using System.Threading;
using System.Windows;
using ShortcutSensei.Catalog;
using ShortcutSensei.Windows;
using Forms = System.Windows.Forms;

namespace ShortcutSensei;

public partial class App : Application
{
    private Mutex? _instance;
    private ShortcutCatalog _catalog = null!;
    private UserState? _state;
    private ForegroundTracker? _tracker;
    private ShortcutUsageObserver? _usage;
    private GlobalHotkey? _hotkey;
    private ShortcutPanel? _panel;
    private Forms.NotifyIcon? _tray;
    private Icon? _trayIcon;
    private Forms.ContextMenuStrip? _menu;
    private Forms.ToolStripMenuItem? _panelItem;
    private Forms.ToolStripMenuItem? _pauseItem;
    private bool _paused;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instance = new Mutex(false, @"Local\ShortcutSensei", out bool firstInstance);
        if (!firstInstance)
        {
            Shutdown();
            return;
        }

        _catalog = ShortcutCatalog.Load();
        _state = new UserState(Dispatcher);
        _tracker = new ForegroundTracker(Dispatcher);
        _tracker.Changed += OnForegroundChanged;
        _usage = new ShortcutUsageObserver(_tracker, _catalog, _state);
        _hotkey = new GlobalHotkey(_state.Hotkey, TogglePanel);
        _panel = new ShortcutPanel(_hotkey, _state, _catalog.WindowsProfile);
        _hotkey.Changed += UpdateMenu;
        _panel.IsVisibleChanged += (_, _) => UpdateMenu();

        _panelItem = new Forms.ToolStripMenuItem("Показать панель");
        _panelItem.Click += (_, _) => TogglePanel();
        _pauseItem = new Forms.ToolStripMenuItem("Приостановить отслеживание");
        _pauseItem.Click += (_, _) => TogglePause();
        var exitItem = new Forms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => Shutdown();

        _menu = new Forms.ContextMenuStrip();
        _menu.Items.AddRange([_panelItem, _pauseItem, new Forms.ToolStripSeparator(), exitItem]);
        var iconResource = GetResourceStream(new Uri("pack://application:,,,/Assets/ShortcutSensei.ico"));
        using (var stream = iconResource.Stream)
            _trayIcon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
        _tray = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Shortcut Sensei",
            ContextMenuStrip = _menu,
            Visible = true
        };
        UpdateMenu();
        _tray.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                TogglePanel();
        };

        _tracker.Start();
        StartUsage();

        if (!_hotkey.IsRegistered)
        {
            _tray.ShowBalloonTip(5000, "Shortcut Sensei",
                $"Не удалось зарегистрировать {_hotkey.Binding.Label}. Панель доступна из трея.",
                Forms.ToolTipIcon.Info);
        }
    }

    private void TogglePanel()
    {
        if (_panel is null || _tracker is null)
            return;

        if (_panel.IsVisible)
        {
            if (_panel.IsCapturingHotkey)
                return;
            _panel.Dismiss();
            return;
        }

        _tracker.Refresh();
        RenderPanel(_tracker.Current);
        _panel.Show();
    }

    private void TogglePause()
    {
        if (_tracker is null)
            return;

        _paused = !_paused;
        if (_paused)
        {
            _usage?.Stop();
            _tracker.Stop();
        }
        else
        {
            _tracker.Start();
            StartUsage();
        }

        OnForegroundChanged();
        UpdateMenu();
    }

    private void StartUsage()
    {
        if (_usage is not null && !_usage.Start())
            _tray?.ShowBalloonTip(5000, "Shortcut Sensei",
                "Подсчёт сочетаний недоступен в текущей сессии Windows.", Forms.ToolTipIcon.Info);
    }

    private void OnForegroundChanged()
    {
        if (_panel?.IsVisible == true)
            RenderPanel(_tracker?.Current);
    }

    private void RenderPanel(ActiveWindow? window)
    {
        var profile = _catalog.Find(window?.ExecutableName, window?.IsWindowsShell == true);
        _panel?.Present(profile, window, _paused);
    }

    private void UpdateMenu()
    {
        if (_tray is not null)
            _tray.Text = _hotkey?.IsRegistered == true ? $"Shortcut Sensei · {_hotkey.Binding.Label}" : "Shortcut Sensei";
        if (_panelItem is not null)
            _panelItem.Text = _panel?.IsVisible == true ? "Скрыть панель" : "Показать панель";

        if (_pauseItem is not null)
            _pauseItem.Text = _paused ? "Возобновить отслеживание" : "Приостановить отслеживание";
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _trayIcon?.Dispose();
        _menu?.Dispose();
        _hotkey?.Dispose();
        _usage?.Dispose();
        _tracker?.Stop();
        _state?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
