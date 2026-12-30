using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShortcutSensei.Catalog;
using ShortcutSensei.Windows;
using Forms = System.Windows.Forms;

namespace ShortcutSensei;

public partial class ShortcutPanel : Window
{
    [Flags]
    private enum ResizeEdge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    private sealed record DragOrigin(NativeMethods.Point Cursor, NativeMethods.Rectangle Window,
        ResizeEdge Edges, double Scale);
    private sealed record ResultViewport(ScrollViewer Scroll, UIElement Viewport, VirtualizingPanel Items);
    private sealed record VisibleRow(ShortcutRow Row, int Index, ListBoxItem Container, double Top);
    private sealed record SectionScroll(int Index, double Duration, double Elapsed, long LastFrame);

    private const int EdgeMargin = 18;
    private const double PreferredWidth = 620;
    private const double MinimumWidth = 360;
    private const double MinimumHeight = 190;
    private readonly DispatcherTimer _keyTimer;
    private readonly DispatcherTimer _contextTimer;
    private readonly DispatcherTimer _dragTimer;
    private readonly UserState _state;
    private readonly ShortcutProfile? _windowsProfile;
    private readonly GlobalHotkey _hotkey;
    private readonly ShortcutContextReader _contextReader = new();
    private HotkeyBinding _pendingHotkey = HotkeyBinding.Default;
    private ShortcutProfile? _profile;
    private ShortcutProfile? _activeProfile;
    private ActiveWindow? _activeWindow;
    private ShortcutContext _context;
    private bool _readingContext;
    private bool _paused;
    private ShortcutIndex? _index;
    private HashSet<int> _held = [];
    private HashSet<int> _sample = [];
    private nint _anchor;
    private DragOrigin? _drag;
    private NativeMethods.Rectangle _dragRectangle;
    private bool _dragMoved;
    private readonly Border _sectionScrollSpace = new() { Height = 0, IsHitTestVisible = false };
    private List<ShortcutRow> _rows = [];
    private List<string> _sections = [];
    private SectionScroll? _sectionScroll;
    private bool _sectionUpdatePending;

    internal ShortcutPanel(GlobalHotkey hotkey, UserState state, ShortcutProfile? windowsProfile)
    {
        InitializeComponent();
        _state = state;
        SidebarToggle.IsChecked = !state.SidebarCollapsed;
        SidebarToggle.Checked += ChangeSidebar;
        SidebarToggle.Unchecked += ChangeSidebar;
        _windowsProfile = windowsProfile;
        WindowsMode.Visibility = windowsProfile is null ? Visibility.Collapsed : Visibility.Visible;
        _hotkey = hotkey;
        _hotkey.Changed += UpdateHotkeyHint;
        LoadSettingsFields();
        UpdateHotkeyHint();
        _keyTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _keyTimer.Tick += (_, _) => ReadHeldKeys();
        _contextTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        _contextTimer.Tick += (_, _) => ReadActiveContext();
        _dragTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _dragTimer.Tick += (_, _) => MoveWithCursor();
        _state.CountsChanged += OnCountsChanged;
        IsVisibleChanged += (_, _) =>
        {
            UpdateMonitoring();
            if (!IsVisible)
            {
                _context = ShortcutContext.None;
                FinishDrag();
                StopSectionScroll();
            }
        };
    }

    internal bool IsCapturingHotkey => HotkeyCapture.IsKeyboardFocused;

    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        bool settings = SettingsToggle.IsChecked == true;
        SettingsView.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        ListArea.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        if (settings)
        {
            LoadSettingsFields();
            SettingsStatus.Text = "";
        }
        else
            ReturnFocus();

        UpdateSidebar();
        PresentSelectedProfile(refreshResults: true);
    }

    private void LoadSettingsFields()
    {
        _pendingHotkey = _state.Hotkey;
        HotkeyCapture.Text = _pendingHotkey.Label;
        LearningTargetInput.Text = _state.LearningTarget.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void ActivateSettingsInput(object sender, MouseButtonEventArgs e)
    {
        if (!IsActive)
            Activate();
        if (sender is Control control)
            control.Focus();
    }

    private void CaptureHotkey(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        var binding = new HotkeyBinding((uint)Keyboard.Modifiers, KeyInterop.VirtualKeyFromKey(key));
        if (!binding.IsValid)
        {
            SettingsStatus.Text = "Добавь клавишу и хотя бы один модификатор.";
            return;
        }

        _pendingHotkey = binding;
        HotkeyCapture.Text = binding.Label;
        SettingsStatus.Text = "";
    }

    private void SaveSettings(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(LearningTargetInput.Text, out int target) || target <= 0)
        {
            SettingsStatus.Text = "Укажи целое число нажатий больше нуля.";
            return;
        }
        if (!_hotkey.TryChange(_pendingHotkey))
        {
            SettingsStatus.Text = "Сочетание занято или зарезервировано Windows. Выбери другое.";
            return;
        }

        _state.SetLearningSettings(_pendingHotkey, target);
        UpdateHotkeyHint();
        SettingsStatus.Text = "Настройки сохранены.";
    }

    private void ResetSettings(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Сбросить счётчики, отметки «На изучение», скрытые сочетания, горячую клавишу, порог и расположение панели?",
            "Сброс настроек Shortcut Sensei", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _hotkey.Reset();
        _state.Reset();
        SidebarToggle.IsChecked = true;
        HiddenView.IsChecked = false;
        LearnedView.IsChecked = false;
        SearchBox.Clear();
        LoadSettingsFields();
        PositionPanel();
        SettingsStatus.Text = _hotkey.IsRegistered ? "Настройки и прогресс сброшены."
            : "Настройки и прогресс сброшены. Ctrl + Alt + K занято. Панель доступна из трея.";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint handle = new WindowInteropHelper(this).Handle;
        int style = NativeMethods.GetWindowLong(handle, NativeMethods.ExtendedStyle);
        NativeMethods.SetWindowLong(handle, NativeMethods.ExtendedStyle,
            style | NativeMethods.ExNoActivate | NativeMethods.ExToolWindow);
        HwndSource.FromHwnd(handle).AddHook(HandleMessage);
    }

    internal void Present(ShortcutProfile? profile, ActiveWindow? window, bool paused)
    {
        bool contextChanged = _context != ShortcutContext.None && (_activeWindow != window || _paused != paused);
        if (contextChanged)
            _context = ShortcutContext.None;

        _activeProfile = profile;
        _activeWindow = window;
        _paused = paused;
        if (window is not null)
            _anchor = window.Handle;
        PresentSelectedProfile(refreshResults: contextChanged);
    }

    private void ChangeProfile(object sender, RoutedEventArgs e) => PresentSelectedProfile();

    private void PresentSelectedProfile(bool refreshResults = false)
    {
        var profile = WindowsMode.IsChecked == true ? _windowsProfile : _activeProfile;
        AppName.Text = profile?.Name ?? (_paused ? "Пауза"
            : Path.GetFileNameWithoutExtension(_activeWindow?.ExecutableName) ?? "Активное приложение");

        if (profile is null)
        {
            StatusText.Text = _paused ? "Возобновить отслеживание можно из трея."
                : _activeWindow?.ExecutableName is null ? "Не удалось определить активное приложение."
                : "Для этого приложения пока нет сочетаний в каталоге.";
        }

        bool profileChanged = !ReferenceEquals(_profile, profile);
        if (profileChanged)
        {
            _profile = profile;
            _index = profile is null ? null : new ShortcutIndex(profile);
            _held.Clear();
        }

        SearchBar.Visibility = profile is null || SettingsToggle.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        if (refreshResults || profileChanged || profile is null || !IsVisible)
            RefreshResults(resetScroll: profileChanged);
        PositionPanel();
        UpdateMonitoring();
    }

    internal void Dismiss()
    {
        ReturnFocus();
        Hide();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && (SearchBox.IsKeyboardFocusWithin ||
            SettingsView.IsKeyboardFocusWithin) && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            ReturnFocus();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        FinishDrag();
        StopSectionScroll();
        _keyTimer.Stop();
        _contextTimer.Stop();
        _hotkey.Changed -= UpdateHotkeyHint;
        _state.CountsChanged -= OnCountsChanged;
        base.OnClosed(e);
    }

    private void OnCountsChanged(string profile)
    {
        if (IsVisible && _profile?.UsageId == profile)
            RefreshResults();
    }

    private void ChangeListView(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, HiddenView))
            LearnedView.IsChecked = false;
        else
            HiddenView.IsChecked = false;

        RefreshResults(resetScroll: true);
    }

    private void ChangeStudyMark(object sender, RoutedEventArgs e)
    {
        if (_profile is { } profile && sender is FrameworkElement { DataContext: ShortcutRow { CanMarkForStudy: true } row })
        {
            _state.SetStudy(profile.UsageId, row.Id, !row.IsMarkedForStudy);
            RefreshResults();
        }
    }

    private void ChangeShortcutVisibility(object sender, RoutedEventArgs e)
    {
        if (_profile is { } profile && sender is FrameworkElement { DataContext: ShortcutRow row })
        {
            _state.SetHidden(profile.UsageId, row.Id, !row.IsHidden);
            RefreshResults();
        }
    }

    private ShortcutContext SupportedContext => IsVisible && !_paused && _index is not null &&
        SettingsToggle.IsChecked != true && WindowsMode.IsChecked != true
            ? ShortcutContextReader.SupportedContext(_activeWindow?.ExecutableName) : ShortcutContext.None;

    private void UpdateMonitoring()
    {
        if (IsVisible && _index is not null && SettingsToggle.IsChecked != true)
            _keyTimer.Start();
        else
        {
            _keyTimer.Stop();
            _held.Clear();
        }
        if (SupportedContext == ShortcutContext.None)
            _contextTimer.Stop();
        else if (!_contextTimer.IsEnabled)
        {
            _contextTimer.Start();
            ReadActiveContext();
        }
    }

    private async void ReadActiveContext()
    {
        var supported = SupportedContext;
        if (_readingContext || supported == ShortcutContext.None || _activeWindow is not { } window ||
            NativeMethods.GetForegroundWindow() != window.Handle)
            return;

        _readingContext = true;
        try
        {
            var context = await Task.Run(() => _contextReader.Read(window.Handle, supported));
            if (context == _context || SupportedContext != supported || _activeWindow != window ||
                NativeMethods.GetForegroundWindow() != window.Handle)
                return;

            _context = context;
            RefreshResults();
        }
        finally
        {
            _readingContext = false;
        }
    }

    private void ReadHeldKeys()
    {
        if (_index is null)
            return;

        _sample.Clear();
        if (!_hotkey.IsChordDown())
        {
            foreach (int key in _index.TrackedKeys)
            {
                if (NativeMethods.IsKeyDown(key))
                    _sample.Add(key);
            }
        }

        if (_sample.SetEquals(_held))
            return;

        (_held, _sample) = (_sample, _held);
        RefreshResults();
    }

    private void RefreshResults(bool resetScroll = false)
    {
        bool settings = SettingsToggle.IsChecked == true;
        bool learned = LearnedView.IsChecked == true;
        var viewButtons = !settings && _index is not null ? Visibility.Visible : Visibility.Collapsed;
        HiddenView.Visibility = viewButtons;
        LearnedView.Visibility = viewButtons;
        if (_index is null || _profile is not { } profile)
        {
            StopSectionScroll();
            _rows = [];
            _sections = [];
            Results.ItemsSource = null;
            SectionLinks.ItemsSource = null;
            StudyList.ItemsSource = null;
            SetCurrentSection(null);
            UpdateSidebar();
            Results.Visibility = Visibility.Collapsed;
            StatusText.Visibility = Visibility.Visible;
            ResultCount.Text = "";
            return;
        }

        var hidden = _state.HiddenFor(profile.UsageId);
        int hiddenCount = _index.CountHidden(hidden);
        bool showHidden = !learned && HiddenView.IsChecked == true;
        HiddenView.Content = $"Скрытые ({hiddenCount})";
        var context = WindowsMode.IsChecked == true ? ShortcutContext.None : _context;
        var matches = _index.Find(SearchBox.Text, _held, _state.CountsFor(profile.UsageId), hidden, _state.StudyFor(profile.UsageId),
            showHidden, learned, _state.LearningTarget, context, out int total);
        int studyCount = SidebarToggle.IsChecked == true ? matches.TakeWhile(row => row.IsMarkedForStudy).Count() : 0;
        var rows = studyCount == 0 ? matches : matches.GetRange(studyCount, matches.Count - studyCount);
        bool changed = !_rows.SequenceEqual(rows);
        var viewport = GetResultViewport();
        var anchor = changed && !resetScroll && viewport is { Scroll.VerticalOffset: > 0.75 }
            ? FirstVisibleRow(viewport) : null;
        double? bodyOffset = anchor is not null && viewport is not null
            ? FindRowElement(anchor.Container, "ShortcutBody")?.TranslatePoint(new Point(), viewport.Viewport).Y
            : null;
        if (bodyOffset > 0)
            bodyOffset = null;
        var previousRows = _rows;
        if (changed || resetScroll)
            StopSectionScroll();
        if (changed)
        {
            _rows = rows;
            _sectionScrollSpace.Height = 0;
            Results.ItemsSource = rows.Count == 0 ? null : new CompositeCollection
            {
                new CollectionContainer { Collection = rows },
                _sectionScrollSpace
            };
            var sections = rows.Where(row => row.Heading is not null).Select(row => row.Section).Distinct().ToList();
            if (!_sections.SequenceEqual(sections))
            {
                _sections = sections;
                SectionLinks.ItemsSource = sections;
            }
        }
        if (studyCount == 0)
            StudyList.ItemsSource = null;
        else
        {
            var studyRows = matches.GetRange(0, studyCount);
            if (StudyList.ItemsSource is not List<ShortcutRow> previousStudy || !previousStudy.SequenceEqual(studyRows))
                StudyList.ItemsSource = studyRows;
        }
        UpdateSidebar();
        Results.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        StatusText.Text = studyCount > 0 ? "Все найденные сочетания в разделе «На изучение»."
            : learned && total == 0 ? $"Здесь появятся сочетания после {_state.LearningTarget} нажатий."
            : showHidden && hiddenCount == 0 ? "В этом профиле пока нет скрытых сочетаний."
            : !showHidden && total == 0 ? "Здесь больше нет сочетаний для изучения. Проверь вкладку «Выученные» или скрытые сочетания."
            : "По вашему запросу ничего не найдено.";
        StatusText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultCount.Text = settings ? "" : $"{matches.Count} из {total}";
        if (rows.Count == 0)
            SetCurrentSection(null);
        else if (resetScroll || changed && anchor is null)
        {
            viewport?.Scroll.ScrollToTop();
            SetCurrentSection(rows[0].Section);
        }
        else if (anchor is not null && viewport is not null)
            RestoreScroll(viewport, previousRows, anchor, bodyOffset);
        QueueCurrentSectionUpdate();
    }

    private ResultViewport? GetResultViewport()
    {
        if (!Results.IsVisible ||
            Results.Template.FindName("ResultScroller", Results) is not ScrollViewer scroll ||
            Results.Template.FindName("ResultItems", Results) is not ItemsPresenter presenter ||
            VisualTreeHelper.GetChildrenCount(presenter) == 0 ||
            VisualTreeHelper.GetChild(presenter, 0) is not VirtualizingPanel items)
            return null;

        var viewport = scroll.Template.FindName("PART_ScrollContentPresenter", scroll) as UIElement ?? scroll;
        return new ResultViewport(scroll, viewport, items);
    }

    private VisibleRow? FirstVisibleRow(ResultViewport viewport)
    {
        VisibleRow? first = null;
        foreach (UIElement child in viewport.Items.Children)
        {
            if (child is not ListBoxItem { Content: ShortcutRow row } container)
                continue;

            double top = container.TranslatePoint(new Point(), viewport.Viewport).Y;
            if (top + container.ActualHeight <= 0.75 || top >= viewport.Scroll.ViewportHeight ||
                first is not null && top >= first.Top)
                continue;

            int index = Results.ItemContainerGenerator.IndexFromContainer(container);
            if (index >= 0)
                first = new VisibleRow(row, index, container, top);
        }
        return first;
    }

    private void RestoreScroll(ResultViewport viewport, List<ShortcutRow> previousRows, VisibleRow anchor, double? bodyOffset)
    {
        // If a filter removes the anchor, use the nearest surviving row from the old order.
        var positions = _rows.Select((row, index) => (row.Id, Index: index))
            .ToLookup(item => item.Id, item => item.Index, StringComparer.Ordinal);
        int index = positions[anchor.Row.Id].FirstOrDefault(-1);
        bool originalRowSurvives = index >= 0;
        for (int distance = 1; index < 0 && distance < previousRows.Count; distance++)
        {
            int after = anchor.Index + distance;
            int before = anchor.Index - distance;
            if (after < previousRows.Count)
                index = positions[previousRows[after].Id].FirstOrDefault(-1);
            if (index < 0 && before >= 0)
                index = positions[previousRows[before].Id].FirstOrDefault(-1);
        }
        if (index < 0)
        {
            viewport.Scroll.ScrollToTop();
            return;
        }

        // Realize the new anchor before rendering the new list.
        Results.UpdateLayout();
        viewport.Items.BringIndexIntoViewPublic(index);
        Results.UpdateLayout();
        if (Results.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
        {
            double top = container.TranslatePoint(new Point(), viewport.Viewport).Y;
            double position = originalRowSurvives ? Math.Max(anchor.Top, 1 - container.ActualHeight) : 0;
            if (originalRowSurvives && bodyOffset is double bodyTop &&
                FindRowElement(container, "ShortcutBody") is { } body)
            {
                top = body.TranslatePoint(new Point(), viewport.Viewport).Y;
                position = Math.Max(bodyTop, 1 - body.ActualHeight);
            }
            double offset = viewport.Scroll.VerticalOffset + top - position;
            if (offset > viewport.Scroll.ScrollableHeight)
            {
                _sectionScrollSpace.Height += Math.Ceiling(offset - viewport.Scroll.ScrollableHeight);
                Results.UpdateLayout();
            }
            viewport.Scroll.ScrollToVerticalOffset(Math.Max(0, offset));
            Results.UpdateLayout();
        }
    }

    private void JumpToSection(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: string section } || GetResultViewport() is not { } viewport)
            return;

        int index = _rows.FindIndex(row => row.Heading == section);
        if (index < 0)
            return;

        StopSectionScroll();
        int rowsAway = Math.Abs(index - (FirstVisibleRow(viewport)?.Index ?? index));
        double duration = Math.Clamp(240 + rowsAway * 3.0, 240, 650);
        _sectionScroll = new SectionScroll(index, duration, 0, Stopwatch.GetTimestamp());
        CompositionTarget.Rendering += AnimateSectionScroll;
    }

    private void StopSectionScroll()
    {
        if (_sectionScroll is null)
            return;

        CompositionTarget.Rendering -= AnimateSectionScroll;
        _sectionScroll = null;
    }

    private void AnimateSectionScroll(object? sender, EventArgs e)
    {
        if (_sectionScroll is not { } target || GetResultViewport() is not { } viewport ||
            viewport.Scroll.ViewportHeight <= 0)
        {
            StopSectionScroll();
            return;
        }

        var scroll = viewport.Scroll;
        long now = Stopwatch.GetTimestamp();
        // A slow frame should extend the transition instead of skipping ahead.
        double frame = Math.Min(25, Stopwatch.GetElapsedTime(target.LastFrame, now).TotalMilliseconds);
        double elapsed = target.Elapsed + frame;
        _sectionScroll = target with { Elapsed = elapsed, LastFrame = now };

        double distance;
        var container = Results.ItemContainerGenerator.ContainerFromIndex(target.Index) as FrameworkElement;
        if (container is not null)
        {
            distance = container.TranslatePoint(new Point(), viewport.Viewport).Y;
            if (Math.Abs(distance) < 0.75)
            {
                StopSectionScroll();
                return;
            }

            // Give the final section enough room to align with the top of the viewport.
            double missing = scroll.VerticalOffset + distance - scroll.ScrollableHeight;
            if (missing > 0.75)
            {
                _sectionScrollSpace.Height += Math.Ceiling(missing);
                return;
            }
        }
        else if (FirstVisibleRow(viewport) is { } first)
        {
            // The target has no measured position until virtualization realizes it.
            double averageHeight = Math.Max(1, (scroll.ExtentHeight - _sectionScrollSpace.Height) / _rows.Count);
            distance = (target.Index - first.Index) * averageHeight + first.Top;
        }
        else
        {
            StopSectionScroll();
            return;
        }

        double before = EaseScroll(target.Elapsed / target.Duration);
        double after = EaseScroll(elapsed / target.Duration);
        double fraction = before >= 1 ? 1 : (after - before) / (1 - before);
        double step = distance * fraction;
        // Approach an unmeasured target from the current direction so it can be realized.
        if (container is null)
            step = Math.CopySign(Math.Min(Math.Abs(step), Math.Max(scroll.ViewportHeight, Math.Abs(distance) * 0.8)), distance);
        if (elapsed > target.Duration + 300 && container is null)
            viewport.Items.BringIndexIntoViewPublic(target.Index);
        else
            scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset + step, 0, scroll.ScrollableHeight));
    }

    private static double EaseScroll(double fraction)
    {
        double progress = Math.Min(1, fraction);
        return progress * progress * (3 - 2 * progress);
    }

    private void CancelScrollOnWheel(object sender, MouseWheelEventArgs e) => StopSectionScroll();

    private void CancelScrollOnClick(object sender, MouseButtonEventArgs e) => StopSectionScroll();

    private void ResultsScrollChanged(object sender, ScrollChangedEventArgs e) => QueueCurrentSectionUpdate();

    private void QueueCurrentSectionUpdate()
    {
        if (_sectionUpdatePending)
            return;
        _sectionUpdatePending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _sectionUpdatePending = false;
            if (GetResultViewport() is not { } viewport || FirstVisibleRow(viewport) is not { } first)
                return;

            var heading = first.Row.Heading is null ? null : FindRowElement(first.Container, "Heading");
            bool showPinned = first.Row.Heading is null || heading is not null &&
                heading.TranslatePoint(new Point(0, heading.ActualHeight), viewport.Viewport).Y <= 0;
            SetCurrentSection(first.Row.Section, showPinned);
        }));
    }

    private static FrameworkElement? FindRowElement(DependencyObject element, string name)
    {
        if (element is FrameworkElement child && child.Name == name)
            return child;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            if (FindRowElement(VisualTreeHelper.GetChild(element, i), name) is { } match)
                return match;
        }

        return null;
    }

    private void SetCurrentSection(string? section, bool showPinned = false)
    {
        PinnedSectionTitle.Text = section ?? "";
        PinnedSection.Visibility = showPinned && section is not null ? Visibility.Visible : Visibility.Collapsed;

        if (Equals(SectionLinks.SelectedValue, section))
            return;

        SectionLinks.SelectedValue = section;
        if (SectionSidebar.IsVisible && SectionLinks.SelectedItem is { } selected)
            SectionLinks.ScrollIntoView(selected);
    }

    private void ChangeSidebar(object sender, RoutedEventArgs e)
    {
        _state.SetSidebarCollapsed(SidebarToggle.IsChecked != true);
        RefreshResults();
    }

    private void UpdateSidebar()
    {
        bool hasSections = SectionLinks.HasItems;
        bool hasStudy = StudyList.HasItems;
        bool showToggle = (hasSections || hasStudy) && SettingsToggle.IsChecked != true;
        SidebarToggle.Visibility = showToggle ? Visibility.Visible : Visibility.Collapsed;
        SectionSidebar.Visibility = showToggle && SidebarToggle.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        SectionOutline.Visibility = hasSections ? Visibility.Visible : Visibility.Collapsed;
        StudyBlock.Visibility = hasStudy ? Visibility.Visible : Visibility.Collapsed;
        UpdateStudyHeight();
    }

    private void OnSidebarSizeChanged(object sender, SizeChangedEventArgs e) => UpdateStudyHeight();

    private void UpdateStudyHeight()
    {
        double height = SectionSidebar.ActualHeight;
        StudyBlock.MaxHeight = SectionLinks.HasItems ? Math.Min(height, Math.Max(66, height * 0.45)) : height;
    }

    private void ActivateSearch(object sender, MouseButtonEventArgs e)
    {
        if (!IsActive)
            Activate();
        SearchBox.Focus();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_index is not null)
            RefreshResults();
    }

    private void OnSearchFocusChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateHotkeyHint();

    private void UpdateHotkeyHint() => HotkeyText.Text = SearchBox.IsKeyboardFocused
        ? "Esc — вернуться к приложению"
        : _hotkey.IsRegistered ? $"{_hotkey.Binding.Label} — скрыть панель" : "Панель можно открыть из трея";

    private void ClearSearch(object sender, RoutedEventArgs e) => SearchBox.Clear();

    private void ReturnFocus()
    {
        if (_anchor != 0 && NativeMethods.GetForegroundWindow() == new WindowInteropHelper(this).Handle)
            NativeMethods.SetForegroundWindow(_anchor);
    }

    private void PositionPanel()
    {
        if (_drag is not null)
            return;

        nint handle = new WindowInteropHelper(this).EnsureHandle();
        var currentScreen = Forms.Screen.FromHandle(handle);
        var location = _state.Panel;
        var targetScreen = location is null ? (_anchor == 0 ? currentScreen : Forms.Screen.FromHandle(_anchor))
            : Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == location.Monitor)
                ?? Forms.Screen.FromPoint(new System.Drawing.Point(location.X, location.Y));
        var workArea = targetScreen.WorkingArea;

        if (!currentScreen.Equals(targetScreen))
            MovePanel(handle, workArea.Left, workArea.Top);

        double scale = WindowScale(handle);
        Width = Math.Min(Math.Max(MinimumWidth, location?.Width ?? PreferredWidth),
            (workArea.Width - 2 * EdgeMargin) / scale);
        Height = Math.Min(Math.Max(MinimumHeight, location?.Height ?? (_index is null && SettingsToggle.IsChecked != true ? 225 : 640)),
            (workArea.Height - 2 * EdgeMargin) / scale);
        int widthInPixels = (int)Math.Ceiling(Width * scale);
        int heightInPixels = (int)Math.Ceiling(Height * scale);
        int left = location is null ? workArea.Right - widthInPixels - EdgeMargin
            : Math.Clamp(location.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - widthInPixels));
        int top = location is null ? workArea.Top + EdgeMargin
            : Math.Clamp(location.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - heightInPixels));
        MovePanel(handle, left, top);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e) => BeginDrag(ResizeEdge.None, e);

    private void StartResize(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: string tag } && Enum.TryParse<ResizeEdge>(tag, out var edges))
            BeginDrag(edges, e);
    }

    private void BeginDrag(ResizeEdge edges, MouseButtonEventArgs e)
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (!NativeMethods.GetCursorPos(out var cursor) || !NativeMethods.GetWindowRect(handle, out var rectangle))
            return;

        _drag = new DragOrigin(cursor, rectangle, edges, WindowScale(handle));
        _dragRectangle = rectangle;
        _dragMoved = false;
        StopSectionScroll();
        _dragTimer.Start();
        e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (_drag is not null && NativeMethods.GetCursorPos(out var cursor))
            DragTo(cursor);
    }

    private void EndDrag(object sender, MouseButtonEventArgs e) => FinishDragAtCursor();

    private void MoveWithCursor()
    {
        if (_drag is not { } origin)
            return;

        int primaryButton = NativeMethods.GetSystemMetrics(23) == 0 ? 1 : 2; // SM_SWAPBUTTON
        if (!NativeMethods.IsKeyDown(primaryButton))
        {
            FinishDragAtCursor();
            return;
        }

        if (NativeMethods.GetCursorPos(out var cursor))
            DragTo(cursor);
    }

    private void DragTo(NativeMethods.Point cursor)
    {
        if (_drag is not { } origin)
            return;
        int dx = cursor.X - origin.Cursor.X;
        int dy = cursor.Y - origin.Cursor.Y;
        if (!_dragMoved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3)
            return;

        var rect = origin.Window;
        if (origin.Edges == ResizeEdge.None)
        {
            rect.Left += dx;
            rect.Right += dx;
            rect.Top += dy;
            rect.Bottom += dy;
        }
        else
            rect = ResizeRectangle(origin, dx, dy);

        if (rect.Left == _dragRectangle.Left && rect.Top == _dragRectangle.Top &&
            rect.Right == _dragRectangle.Right && rect.Bottom == _dragRectangle.Bottom)
            return;

        nint handle = new WindowInteropHelper(this).Handle;
        if (origin.Edges == ResizeEdge.None)
            MovePanel(handle, rect.Left, rect.Top);
        else
            NativeMethods.SetWindowPos(handle, 0, rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top,
                NativeMethods.PositionWithoutActivation & ~NativeMethods.PositionNoSize);

        _dragRectangle = rect;
        _dragMoved = true;
    }

    private static NativeMethods.Rectangle ResizeRectangle(DragOrigin origin, int dx, int dy)
    {
        var rect = origin.Window;
        int minWidth = Math.Min(rect.Right - rect.Left, (int)Math.Ceiling(MinimumWidth * origin.Scale));
        int minHeight = Math.Min(rect.Bottom - rect.Top, (int)Math.Ceiling(MinimumHeight * origin.Scale));

        if (origin.Edges.HasFlag(ResizeEdge.Left))
            rect.Left = Math.Min(rect.Left + dx, rect.Right - minWidth);
        if (origin.Edges.HasFlag(ResizeEdge.Right))
            rect.Right = Math.Max(rect.Right + dx, rect.Left + minWidth);
        if (origin.Edges.HasFlag(ResizeEdge.Top))
            rect.Top = Math.Min(rect.Top + dy, rect.Bottom - minHeight);
        if (origin.Edges.HasFlag(ResizeEdge.Bottom))
            rect.Bottom = Math.Max(rect.Bottom + dy, rect.Top + minHeight);

        return rect;
    }

    private void FinishDragAtCursor()
    {
        if (_drag is not null && NativeMethods.GetCursorPos(out var cursor))
            DragTo(cursor);
        FinishDrag();
    }

    private void FinishDrag()
    {
        if (_drag is not { } origin)
            return;

        _dragTimer.Stop();
        _drag = null;
        nint handle = new WindowInteropHelper(this).Handle;
        if (!_dragMoved || handle == 0 || !NativeMethods.GetWindowRect(handle, out var rectangle))
            return;

        bool resized = origin.Edges != ResizeEdge.None;
        var screen = !resized && NativeMethods.GetCursorPos(out var cursor)
            ? Forms.Screen.FromPoint(new System.Drawing.Point(cursor.X, cursor.Y)) : Forms.Screen.FromHandle(handle);
        double scale = WindowScale(handle);
        _state.MovePanel(new PanelLocation(rectangle.Left, rectangle.Top, screen.DeviceName,
            resized ? (rectangle.Right - rectangle.Left) / scale : _state.Panel?.Width,
            resized ? (rectangle.Bottom - rectangle.Top) / scale : _state.Panel?.Height));
        if (IsVisible && !resized)
            PositionPanel();
    }

    private static double WindowScale(nint handle) => Math.Max(96u, NativeMethods.GetDpiForWindow(handle)) / 96.0;

    private static void MovePanel(nint handle, int left, int top) =>
        NativeMethods.SetWindowPos(handle, 0, left, top, 0, 0, NativeMethods.PositionWithoutActivation);

    private static nint HandleMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != NativeMethods.MouseActivateMessage)
            return 0;

        handled = true;
        return NativeMethods.MouseNoActivate;
    }

    private void HidePanel(object sender, RoutedEventArgs e) => Dismiss();
}
