using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using JoJot.AvaloniaExperiment.Platform;
using JoJot.Resources;

namespace JoJot.AvaloniaExperiment;

// One native registration is shared by every desktop window. Only one panel can capture at a time.
internal sealed class HotkeySession(Func<ShortcutKeys> current, Func<Key, KeyModifiers, Task<bool>>? record = null,
    Action<bool>? pause = null)
{
    private sealed record Idle;
    private sealed record Recording(HotkeyRecorder Owner);
    private sealed record Saving;
    private union SessionState(Idle, Recording, Saving);

    private SessionState _state = new Idle();
    internal event Action? Changed;
    internal ShortcutKeys Current => current();
    internal bool Available => record is not null;
    internal bool IsRecording(HotkeyRecorder recorder) => _state is Recording capture && capture.Owner == recorder;
    internal bool CanRecord(HotkeyRecorder recorder) => _state switch
    {
        Idle => Available,
        Recording capture => capture.Owner == recorder,
        Saving => false,
    };

    internal void Refresh() => Changed?.Invoke();

    internal void Start(HotkeyRecorder recorder)
    {
        if (!Available || _state is not Idle) return;
        _state = new Recording(recorder);
        pause?.Invoke(true);
        Refresh();
    }

    internal void Cancel(HotkeyRecorder recorder)
    {
        if (!IsRecording(recorder)) return;
        _state = new Idle();
        pause?.Invoke(false);
        Refresh();
    }

    internal async Task<bool> SaveAsync(HotkeyRecorder recorder, Key key, KeyModifiers modifiers)
    {
        if (!IsRecording(recorder) || record is null) return false;
        // Go directly to Saving before unpausing or notifying any window.
        _state = new Saving();
        try
        {
            pause?.Invoke(false);
            Refresh();
            return await record(key, modifiers);
        }
        finally
        {
            _state = new Idle();
            Refresh();
        }
    }
}

internal sealed class HotkeyRecorder : Grid
{
    private readonly HotkeySession _session;
    private readonly WrapPanel _display = new() { VerticalAlignment = VerticalAlignment.Center, LineSpacing = 4 };
    private readonly Button _button = new() { Classes = { "panelButton", "recordShortcut" } };
    private readonly Func<Func<Task>, Task> _run;
    private readonly Action _conflict;

    internal HotkeyRecorder(HotkeySession session, Func<Func<Task>, Task> run, Action conflict)
    {
        _session = session;
        _run = run;
        _conflict = conflict;
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        ColumnSpacing = 8;
        SetColumn(_button, 1);
        Children.Add(_display);
        Children.Add(_button);
        _button.Click += (_, _) =>
        {
            if (IsRecording)
                _session.Cancel(this);
            else
            {
                _session.Start(this);
                _button.Focus();
            }
        };
        AttachedToVisualTree += (_, _) =>
        {
            _session.Changed += Refresh;
            Refresh();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _session.Changed -= Refresh;
            _session.Cancel(this);
        };
    }

    internal bool IsRecording => _session.IsRecording(this);

    private void Refresh()
    {
        var recording = IsRecording;
        _button.IsEnabled = _session.CanRecord(this);
        _button.Classes.Set("panelAccent", !recording);
        _button.Content = recording ? Strings.Common_Cancel : Strings.Pref_HotkeyRecord;
        var shortcut = _session.Current;
        AutomationProperties.SetName(_display, recording ? Strings.Pref_HotkeyPressKeys : shortcut.Label);
        _display.Children.Clear();
        if (recording)
        {
            _display.Children.Add(new TextBlock { Text = Strings.Pref_HotkeyPressKeys, Classes = { "hotkeyPrompt" } });
            return;
        }

        foreach (var key in shortcut.Parts)
        {
            var cap = new Border { Classes = { "hotkeyBadge" }, Child = new TextBlock { Text = key, TextWrapping = TextWrapping.Wrap } };
            if (_display.Children.Count == 0)
                _display.Children.Add(cap);
            else
                _display.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "+", Classes = { "panelHint" }, Margin = new Thickness(6, 0, 0, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        cap,
                    },
                });
        }
    }

    internal bool HandleKey(KeyEventArgs e)
    {
        if (!IsRecording) return false;
        e.Handled = true;
        var modifiers = e.KeyModifiers;
        if (GlobalHotkey.IsWinHeld)
            modifiers |= KeyModifiers.Meta;
        if (e.Key == Key.Escape)
            _session.Cancel(this);
        else if (modifiers != KeyModifiers.None && e.Key is not (
                     Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
                     Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin))
        {
            var key = e.Key;
            _ = _run(async () =>
            {
                if (!await _session.SaveAsync(this, key, modifiers))
                    _conflict();
            });
        }
        return true;
    }
}
