using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using JoJot.Resources;
using JoJot.ViewModels;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class PreferenceControlTests
{
    [Fact]
    public async Task ShortcutRegistrationRollsBackOnConflictOrStorageFailure()
    {
        var previous = ShortcutBinding.Default;
        var next = ShortcutBinding.FromKey(Key.F9, KeyModifiers.Control | KeyModifiers.Shift);
        Assert.Equal(new ShortcutBinding(6, 0x78), next);
        Assert.Equal(new[] { "Ctrl", "Shift", "F9" }, next.Display.Parts);
        Assert.Equal("Ctrl + Shift + F9", next.Display.Label);
        var registrations = new List<ShortcutBinding>();
        var writes = new List<ShortcutBinding>();
        Task Write(uint modifiers, uint key)
        {
            writes.Add(new(modifiers, key));
            return Task.CompletedTask;
        }

        Assert.False(await next.TryApplyAsync(previous, binding =>
        {
            registrations.Add(binding);
            return binding == previous;
        }, Write));
        Assert.Equal(new[] { next, previous }, registrations);
        Assert.Empty(writes);

        registrations.Clear();
        bool Register(ShortcutBinding binding)
        {
            registrations.Add(binding);
            return true;
        }
        await Assert.ThrowsAsync<IOException>(() => next.TryApplyAsync(previous, Register,
            (_, _) => Task.FromException(new IOException("simulated write failure"))));
        Assert.Equal(new[] { next, previous }, registrations);

        registrations.Clear();
        Assert.True(await next.TryApplyAsync(previous, Register, Write));
        Assert.Equal(next, Assert.Single(writes));
        Assert.Equal(next, Assert.Single(registrations));
    }

    [Theory]
    [InlineData(Key.N, 0x4E)]
    [InlineData(Key.NumPad7, 0x67)]
    [InlineData(Key.D3, 0x33)]
    [InlineData(Key.OemPlus, 0xBB)]
    [InlineData(Key.Space, 0x20)]
    [InlineData(Key.None, 0)]
    public void KeyMappingPreservesModifierFlagsAndVirtualKeys(Key key, int vk)
    {
        var binding = ShortcutBinding.FromKey(key, KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Control);
        Assert.Equal(new ShortcutBinding(15, (uint)vk), binding);
    }

    [AvaloniaFact]
    public async Task TwoOpenRecordersShareCaptureAndRefreshAfterSavingEvenWhenOwnerCloses()
    {
        var current = new ShortcutKeys("Win", "Shift", "N");
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauses = new List<bool>();
        var session = new HotkeySession(() => current, async (key, modifiers) =>
        {
            Assert.Equal(Key.F9, key);
            Assert.Equal(KeyModifiers.Control, modifiers);
            await gate.Task;
            current = new ShortcutKeys("Ctrl", "F9");
            return true;
        }, pauses.Add);
        Task? saving = null;
        HotkeyRecorder Recorder() => new(session, action => saving = action(), () => Assert.Fail("Unexpected conflict"));
        var first = Recorder();
        var second = Recorder();
        var left = new Window { Content = first };
        var right = new Window { Content = second };
        try
        {
            left.Show();
            right.Show();
            var record = first.Children.OfType<Button>().Single();
            var observer = second.Children.OfType<Button>().Single();
            string? Label() => AutomationProperties.GetName(second.Children.OfType<WrapPanel>().Single());
            Assert.Equal("Win + Shift + N", Label());
            Click(record);
            Assert.True(first.IsRecording);
            Assert.False(observer.IsEnabled);
            Assert.True(first.HandleKey(new KeyEventArgs { Key = Key.F9, KeyModifiers = KeyModifiers.Control }));
            Assert.False(first.IsRecording);
            Assert.False(observer.IsEnabled);
            Assert.False(record.IsEnabled);
            left.Close();
            gate.SetResult(true);
            await saving!;
            Assert.True(observer.IsEnabled);
            Assert.Equal("Ctrl + F9", Label());
            Assert.Equal(new[] { "Ctrl", "F9" }, second.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Classes.Contains("hotkeyBadge")).Select(b => Assert.IsType<TextBlock>(b.Child).Text));
            Click(observer);
            Assert.True(second.IsRecording);
            right.Content = null;
            Assert.False(second.IsRecording);
            Assert.Equal(new[] { true, false, true, false }, pauses);
        }
        finally
        {
            gate.TrySetResult(true);
            if (left.IsVisible) left.Close();
            right.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSaveReleasesBothWindowsWithoutAllowingAnotherCaptureMidSave(bool throws)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauses = new List<bool>();
        var attempts = 0;
        var session = new HotkeySession(() => new ShortcutKeys("Ctrl", "K"), (_, _) =>
        {
            attempts++;
            return result.Task;
        }, pauses.Add);
        var conflicts = 0;
        Task? save = null;
        HotkeyRecorder Recorder() => new(session, action => save = action(), () => conflicts++);
        var first = Recorder();
        var second = Recorder();
        var left = new Window { Content = first };
        var right = new Window { Content = second };
        var states = new List<(bool Capturing, bool FirstEnabled, bool SecondEnabled)>();
        session.Changed += () => states.Add((first.IsRecording, session.CanRecord(first), session.CanRecord(second)));
        try
        {
            left.Show();
            right.Show();
            var owner = first.Children.OfType<Button>().Single();
            var observer = second.Children.OfType<Button>().Single();
            Click(owner);
            session.Start(second);
            session.Cancel(second);
            Assert.False(await session.SaveAsync(second, Key.F1, KeyModifiers.Control));
            Assert.True(first.IsRecording);
            Assert.False(second.IsRecording);
            Assert.Equal(0, attempts);
            Assert.True(first.HandleKey(new KeyEventArgs { Key = Key.F9, KeyModifiers = KeyModifiers.Control }));
            Assert.False(first.IsRecording);
            Assert.False(owner.IsEnabled);
            Assert.False(observer.IsEnabled);
            session.Cancel(first);
            session.Start(second);
            Assert.False(second.IsRecording);
            Assert.False(await session.SaveAsync(first, Key.F2, KeyModifiers.Control));
            Assert.Equal(1, attempts);
            if (throws)
            {
                result.SetException(new IOException("Simulated shortcut save failure"));
                await Assert.ThrowsAsync<IOException>(() => save!);
            }
            else
            {
                result.SetResult(false);
                await save!;
            }
            Assert.Equal(throws ? 0 : 1, conflicts);
            Assert.Equal(new[] { (true, true, false), (false, false, false), (false, true, true) }, states);
            Assert.True(owner.IsEnabled);
            Assert.True(observer.IsEnabled);
            Assert.Equal("Ctrl + K", AutomationProperties.GetName(second.Children.OfType<WrapPanel>().Single()));
            Click(observer);
            Assert.True(second.IsRecording);
            Click(observer);
            Assert.False(second.IsRecording);
            Assert.True(owner.IsEnabled);
            Assert.Equal(new[] { true, false, true, false }, pauses);
        }
        finally
        {
            result.TrySetResult(false);
            left.Close();
            right.Close();
        }
    }

    [AvaloniaFact]
    public void SegmentsRetainLastSuccessfulSelectionIfSavingFails()
    {
        Exception? error = null;
        var control = new SegmentedChoice([("a", "One"), ("b", "Two"), ("c", "Three")], "a",
            value => value == "c" ? Task.FromException(new IOException()) : Task.CompletedTask,
            ex => error = ex, disableSelected: true);
        var buttons = control.Children.Cast<Button>().ToArray();
        Assert.Contains("first", buttons[0].Classes);
        Assert.Contains("last", buttons[2].Classes);
        Assert.False(buttons[0].IsEnabled);
        Click(buttons[1]);
        Assert.True(buttons[0].IsEnabled);
        Assert.False(buttons[1].IsEnabled);
        Click(buttons[2]);
        Assert.IsType<IOException>(error);
        Assert.Same(buttons[1], Assert.Single(buttons, b => b.Classes.Contains("active")));
    }

    [AvaloniaFact]
    public async Task FontStepperAndKeyboardUseTheSameLimitsAndResetValue()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = window.FindControl<MenuItem>("PreferencesMenuItem")!;
        foreach (var size in new[] { MainWindowViewModel.FontSizeMin, MainWindowViewModel.FontSizeMax })
        {
            editor.FontSize = size;
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, menu));
            FontSizeControl? stepper = null;
            await MainWindowTests.WaitForAsync(() => (stepper = window.GetVisualDescendants()
                .OfType<FontSizeControl>().SingleOrDefault()) is not null, "font stepper");
            Button Find(string name) => stepper!.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == name);
            Assert.Equal(size > MainWindowViewModel.FontSizeMin, Find(Strings.Help_FontDecrease).IsEnabled);
            Assert.Equal(size < MainWindowViewModel.FontSizeMax, Find(Strings.Help_FontIncrease).IsEnabled);
            Assert.True(Find(Strings.Help_FontReset).IsEnabled);
            Assert.Contains(stepper!.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == $"{MainWindowViewModel.FontSizePercent(size)}%");
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, menu));
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.D0, KeyModifiers = KeyModifiers.Control });
            Assert.Equal(MainWindowViewModel.FontSizeDefault, editor.FontSize);
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
}
