using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShortcutSensei.Catalog;

namespace ShortcutNinja;

public partial class MainWindow : Window
{
    private readonly ShortcutCatalog _catalog = ShortcutCatalog.Load();
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly HashSet<int> _pressed = [];
    private readonly HashSet<int> _virtualModifiers = [];
    private readonly HashSet<int> _hintedKeys = [];
    private readonly HashSet<int> _wrongKeys = [];
    private Question[] _deck = [];
    private Question[] _round = [];
    private ShortcutAttempt? _attempt;
    private int _question;
    private int _correct;
    private int _errors;
    private int _skipped;
    private int _hintsUsed;
    private bool _showHint;
    private int _soloModifier;
    private int _flashedKey;
    private long _flashUntil;
    private long _wrongUntil;

    public MainWindow()
    {
        InitializeComponent();
        KeyboardDisplay.KeyTapped += UseVirtualKey;
        _tick.Tick += (_, _) =>
        {
            ClockLabel.Text = FormatTime(_clock.Elapsed);
            long now = Environment.TickCount64;
            bool flashExpired = _flashedKey != 0 && now >= _flashUntil;
            bool errorExpired = _wrongKeys.Count != 0 && now >= _wrongUntil;
            if (flashExpired)
                _flashedKey = 0;
            if (errorExpired)
                _wrongKeys.Clear();
            if (flashExpired || errorExpired)
                RedrawKeys();
        };
        ProfilePicker.ItemsSource = _catalog.Profiles.OrderBy(profile => profile.Name).ToArray();
        ProfilePicker.SelectedItem = _catalog.Find("chrome.exe") ?? _catalog.Profiles.FirstOrDefault();
    }

    private void UpdateDeck(object sender, RoutedEventArgs e)
    {
        if (ProfilePicker is null || StartButton is null)
            return;

        bool all = AllPopularMode.IsChecked == true;
        ProfilePicker.IsEnabled = !all;
        IEnumerable<ShortcutProfile> profiles = all ? _catalog.Profiles
            : ProfilePicker.SelectedItem is ShortcutProfile profile ? [profile] : [];
        _deck = TrainingDeck.Create(profiles, AppMode.IsChecked != true);
        int questions = Math.Min(TrainingDeck.RoundSize, _deck.Length);
        RoundSizeLabel.Text = questions == 0 ? "Нет команд для тренировки" : $"Команд в раунде: {questions}";
        StartButton.IsEnabled = questions != 0;
    }

    private void StartRound(object sender, RoutedEventArgs e)
    {
        _round = TrainingDeck.Deal(_deck);
        if (_round.Length == 0)
            return;

        Setup.Visibility = Visibility.Collapsed;
        Summary.Visibility = Visibility.Collapsed;
        Play.Visibility = Visibility.Visible;
        _question = _correct = _errors = _skipped = _hintsUsed = 0;
        UpdateFeedback("");
        ClearKeys();
        ShowQuestion();
        ClockLabel.Text = FormatTime(TimeSpan.Zero);
        Keyboard.Focus(Play);
        _clock.Restart();
        _tick.Start();
    }

    private void ShowQuestion()
    {
        var question = _round[_question];
        _attempt = new ShortcutAttempt(question);
        _showHint = false;
        HintButton.IsEnabled = true;
        UpdateHint();
        RedrawKeys();
        Prompt.Text = question.Title;
        QuestionCount.Text = $"{_question + 1} / {_round.Length}";
    }

    private void ShowHint(object sender, RoutedEventArgs e)
    {
        if (_attempt is null || _showHint)
            return;

        _showHint = true;
        _hintsUsed++;
        HintButton.IsEnabled = false;
        UpdateHint();
        RedrawKeys();
        Keyboard.Focus(Play);
    }

    private void UpdateHint()
    {
        _hintedKeys.Clear();
        HintText.Text = "";
        if (!_showHint || _attempt is null)
            return;

        var stroke = _attempt.NextHint;
        _hintedKeys.UnionWith(KeyboardView.KeysFor(stroke));
        HintText.Text = $"Следующий шаг · {KeyboardDisplay.Describe(stroke)}";
    }

    private void SkipQuestion(object sender, RoutedEventArgs e)
    {
        if (_attempt is null)
            return;

        _skipped++;
        ClearKeys();
        Advance("Пропущено");
        if (_attempt is not null)
            Keyboard.Focus(Play);
    }

    private void Advance(string feedback)
    {
        UpdateFeedback(feedback);
        _question++;
        if (_question == _round.Length)
            ShowSummary();
        else
            ShowQuestion();
    }

    private void FinishRound(object sender, RoutedEventArgs e) => ShowSummary();

    private void ShowSummary()
    {
        _tick.Stop();
        _clock.Stop();
        _attempt = null;
        UpdateHint();
        ClearKeys();
        ResultTime.Text = FormatTime(_clock.Elapsed);
        ResultStats.Text = $"Верно: {_correct} из {_round.Length}   ·   Ошибок: {_errors}   ·   Пропущено: {_skipped}   ·   Подсказок: {_hintsUsed}";
        Play.Visibility = Visibility.Collapsed;
        Summary.Visibility = Visibility.Visible;
    }

    private void ShowSetup(object sender, RoutedEventArgs e)
    {
        Summary.Visibility = Visibility.Collapsed;
        Setup.Visibility = Visibility.Visible;
        StartButton.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_attempt is null)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        e.Handled = true;
        int key = ReadKey(e);
        if (e.IsRepeat || key == 0 || !_pressed.Add(key))
            return;

        if (ShortcutStroke.ModifierFor(key) == ShortcutModifiers.None)
        {
            _soloModifier = 0;
            UseStroke(key);
        }
        else
        {
            _soloModifier = _pressed.Count == 1 && _virtualModifiers.Count == 0 ? key : 0;
        }
        RedrawKeys();
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        if (_attempt is null)
        {
            base.OnPreviewKeyUp(e);
            return;
        }

        e.Handled = true;
        int key = ReadKey(e);
        _pressed.Remove(key);
        var stroke = new ShortcutStroke(ShortcutModifiers.None, key);
        if (_soloModifier == key && _attempt.Expects(stroke))
            Submit(stroke);
        if (_soloModifier == key)
            _soloModifier = 0;
        RedrawKeys();
    }

    private void UseVirtualKey(int key)
    {
        if (_attempt is null)
            return;

        _soloModifier = 0;
        if (ShortcutStroke.ModifierFor(key) == ShortcutModifiers.None)
        {
            _flashedKey = key;
            _flashUntil = Environment.TickCount64 + 150;
            UseStroke(key);
        }
        else if (!_virtualModifiers.Remove(key))
        {
            var stroke = new ShortcutStroke(ShortcutModifiers.None, key);
            if (_pressed.Count == 0 && _virtualModifiers.Count == 0 && _attempt.Expects(stroke))
                Submit(stroke);
            else
                _virtualModifiers.Add(key);
        }
        RedrawKeys();
    }

    private void UseStroke(int key)
    {
        var modifiers = ShortcutModifiers.None;
        foreach (int pressed in _pressed.Concat(_virtualModifiers))
            modifiers |= ShortcutStroke.ModifierFor(pressed);

        Submit(new ShortcutStroke(modifiers, key));
        _virtualModifiers.Clear();
    }

    private void Submit(ShortcutStroke stroke)
    {
        _wrongKeys.Clear();
        switch (_attempt!.Press(stroke))
        {
            case AttemptResult.Correct:
                _correct++;
                Advance("Верно");
                break;
            case AttemptResult.Continue:
                UpdateFeedback("Продолжай");
                UpdateHint();
                break;
            case AttemptResult.Wrong:
                _errors++;
                _wrongKeys.Add(stroke.Key);
                _wrongKeys.UnionWith(_pressed.Concat(_virtualModifiers)
                    .Where(key => (ShortcutStroke.ModifierFor(key) & stroke.Modifiers) != 0));
                _wrongUntil = Environment.TickCount64 + 750;
                UpdateFeedback($"Не подходит · {KeyboardDisplay.Describe(stroke)}", error: true);
                UpdateHint();
                break;
        }
    }

    private void UpdateFeedback(string text, bool error = false)
    {
        Feedback.Foreground = (Brush)FindResource(error ? "Error" : "Accent");
        Feedback.Text = text;
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_attempt is null)
            return;

        _clock.Stop();
        _attempt.Reset();
        UpdateFeedback("Пауза");
        UpdateHint();
        ClearKeys();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_attempt is null)
            return;

        UpdateFeedback("");
        _clock.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        base.OnClosed(e);
    }

    private void ClearKeys()
    {
        _pressed.Clear();
        _virtualModifiers.Clear();
        _wrongKeys.Clear();
        _soloModifier = _flashedKey = 0;
        RedrawKeys();
    }

    private void RedrawKeys() =>
        KeyboardDisplay.ShowKeys(_pressed, _virtualModifiers, _flashedKey, _hintedKeys, _wrongKeys);

    private static int ReadKey(KeyEventArgs e) => KeyInterop.VirtualKeyFromKey(e.Key == Key.System ? e.SystemKey : e.Key);

    private static string FormatTime(TimeSpan time) => $"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}";
}
