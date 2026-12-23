using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using JoJot.Models;
using JoJot.Resources;
using JoJot.Services;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class PanelsTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortcutsAdaptToWindowSizeAndKeepTheCloseButtonInReach(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var language = PanelLanguage.Current;
        try
        {
            PanelLanguage.Apply(dark ? "en" : "cs");
            window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            window.Width = 850;
            window.Height = 600;
            await MainWindowTests.WaitForAsync(() => window.Bounds.Width == 850 && window.Bounds.Height == 600,
                "wide window size");
            var panel = window.FindControl<Border>("PanelHost")!;
            var scrim = window.FindControl<Border>("HelpScrim")!;
            void Show()
            {
                window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.OemQuestion, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift });
                window.UpdateLayout();
                Assert.True(scrim.IsVisible);
            }
            Show();
            var shell = Assert.IsType<SidePanel>(panel.Child);
            var labels = shell.Body.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var tabs = labels.Single(t => t.Text == Strings.Help_SectionTabs);
            var editor = labels.Single(t => t.Text == Strings.Help_SectionEditor);
            var last = labels.Single(t => t.Text == Strings.Help_ShowHelp);
            Point At(Control control) => control.TranslatePoint(default, panel)!.Value;
            Assert.Equal(24, labels.Count(t => t.Classes.Contains("shortcutKey")));
            Assert.True(At(editor).X > At(tabs).X + 250);
            Assert.Equal(At(tabs).Y, At(editor).Y, 1);
            Assert.True(shell.Scroller.Extent.Height <= shell.Scroller.Viewport.Height + 1);

            window.Width = 320;
            window.Height = 420;
            await MainWindowTests.WaitForAsync(() => window.Bounds.Width == 320 && window.Bounds.Height == 420,
                "minimum window size");
            window.UpdateLayout();
            Assert.True(panel.Bounds.Width < window.Bounds.Width);
            Assert.Equal(At(tabs).X, At(editor).X, 1);
            Assert.True(At(editor).Y > At(tabs).Y);
            Assert.True(shell.Scroller.Extent.Height > shell.Scroller.Viewport.Height);
            var close = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("panelClose"));
            var headerPosition = At(close);
            shell.Scroller.ScrollToEnd();
            window.UpdateLayout();
            Assert.Equal(headerPosition, At(close));
            Assert.InRange(At(last).Y, At(shell.Scroller).Y, At(shell.Scroller).Y + shell.Scroller.Bounds.Height - last.Bounds.Height + 1);
            Assert.All(labels, t => Assert.InRange(At(t).X + t.Bounds.Width, 1, panel.Bounds.Width - 6));
            Assert.True(close.Bounds.Width >= 28);
            ClickCenteredClose(window, close);
            Assert.False(panel.IsVisible);
            Assert.False(scrim.IsVisible);
            Show();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(scrim.IsVisible);
            Show();
            window.MouseDown(new Point(3, 3), MouseButton.Left);
            window.MouseUp(new Point(3, 3), MouseButton.Left);
            Assert.False(scrim.IsVisible);
        }
        finally { PanelLanguage.Apply(language); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PanelCloseGlyphIsCenteredInItsHoverBackground(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var previousSessions = MainWindow.OrphanSessionGuids;
        try
        {
            await SessionStore.CreateSessionAsync("unowned", "Old desktop", 1);
            await NoteStore.InsertNoteAsync("unowned", "Old note", "Text", false, 1);
            MainWindow.OrphanSessionGuids = () => ["unowned"];
            ClickMenu(window, "RecoveryMenuItem");
            var panel = window.FindControl<Border>("PanelHost")!;
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == "Old desktop"), "recovery preview");
            var close = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("panelClose"));
            ClickCenteredClose(window, close);
            Assert.False(panel.IsVisible);
        }
        finally { MainWindow.OrphanSessionGuids = previousSessions; }
    }

    private static void ClickCenteredClose(Window window, Button close)
    {
        window.UpdateLayout();
        var point = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.UpdateLayout();
        Assert.True(close.IsPointerOver);
        var surface = close.GetVisualDescendants().OfType<ContentPresenter>().Single();
        Assert.True(window.TryFindResource("c-hover-bg", window.ActualThemeVariant, out var hover));
        Assert.Equal(hover, surface.Background);
        var glyph = Assert.IsType<PathIcon>(close.Content);
        Assert.NotNull(glyph.Data);
        Assert.True(glyph.Bounds.Width > 0 && glyph.Bounds.Height > 0);
        var center = glyph.TranslatePoint(new Point(glyph.Bounds.Width / 2, glyph.Bounds.Height / 2), surface)!.Value;
        Assert.InRange(Math.Abs(center.X - surface.Bounds.Width / 2), 0, 0.5);
        Assert.InRange(Math.Abs(center.Y - surface.Bounds.Height / 2), 0, 0.5);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task FindNavigationAndOptionsShareOneRowAndWholeWordStillFiltersMatches()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = Assert.IsType<TextBox>(window.FindControl<TextBox>("Editor"));
        editor.Text = "note notebook NOTE";
        editor.Focus();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        var find = Assert.IsType<Border>(window.FindControl<Border>("FindHost"));
        T Named<T>(string name) where T : Control => find.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        var query = Named<TextBox>("FindQuery");
        var count = Named<TextBlock>("FindMatchCount");
        var whole = Named<CheckBox>("FindWholeWord");
        var matchCase = Named<CheckBox>("FindMatchCase");
        query.Text = "note";
        await MainWindowTests.WaitForAsync(() => count.Text == "1/3", "three substring matches");
        whole.IsChecked = true;
        await MainWindowTests.WaitForAsync(() => count.Text == "1/2", "two whole-word matches");
        matchCase.IsChecked = true;
        await MainWindowTests.WaitForAsync(() => count.Text == "1/1", "one case-sensitive whole-word match");
        Assert.Equal("Whole word", global::Avalonia.Automation.AutomationProperties.GetName(whole));
        Assert.Equal("Whole word", ToolTip.GetTip(whole));
        Assert.Equal("ab", Assert.IsType<TextBlock>(whole.Content).Text);
        var controls = new Control[] { Named<Button>("FindPrevious"), Named<Button>("FindNext"), matchCase, whole, count };
        var bounds = controls.Select(control => new Rect(control.TranslatePoint(default, find)!.Value, control.Bounds.Size)).ToArray();
        for (var index = 1; index < bounds.Length; index++)
        {
            Assert.True(bounds[index - 1].Right <= bounds[index].Left);
            Assert.InRange(Math.Abs(bounds[index - 1].Center.Y - bounds[index].Center.Y), 0, 1);
        }
    }

    [AvaloniaFact]
    public async Task ReplaceFollowsSelectionEvenBeforeOptionRefreshCompletes()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = "cat cat";
        editor.Focus();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        var find = window.FindControl<Border>("FindHost")!;
        T Named<T>(string name) where T : Control => find.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        Named<TextBox>("FindQuery").Text = "cat";
        Named<TextBox>("FindReplacement").Text = "dog";
        await MainWindowTests.WaitForAsync(() => editor.SelectedText == "cat", "first match");
        Click(Named<Button>("FindNext"));
        Assert.Equal(4, editor.SelectionStart);
        Named<CheckBox>("FindMatchCase").IsChecked = true;
        Click(FindButton(find, Strings.Find_Replace));
        Assert.Equal("cat dog", editor.Text);
        editor.SelectionStart = editor.SelectionEnd = 7;
        Click(FindButton(find, Strings.Find_Replace));
        Assert.Equal("cat dog", editor.Text);
        Assert.Equal("cat", editor.SelectedText);
    }

    [AvaloniaFact]
    public async Task LiveFindRefreshDoesNotReplaceTextUnderTheTypingCaret()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = "alpha tail";
        editor.Focus();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        var find = window.FindControl<Border>("FindHost")!;
        var query = find.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FindQuery");
        var count = find.GetVisualDescendants().OfType<TextBlock>().Single(box => box.Name == "FindMatchCount");
        query.Text = "alpha";
        await MainWindowTests.WaitForAsync(() => editor.SelectedText == "alpha", "initial match");
        editor.Focus();
        editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text!.Length;
        window.KeyTextInput(" alpha");
        await MainWindowTests.WaitForAsync(() => count.Text == "1/2", "refresh after typing");
        Assert.Equal("", editor.SelectedText);
        window.KeyTextInput("!");
        Assert.Equal("alpha tail alpha!", editor.Text);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NarrowFindKeepsEditorAndReplaceUndoAccessibleThroughResize(bool compressHistory)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = "sample";
        editor.Focus();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        var find = window.FindControl<Border>("FindHost")!;
        var query = find.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FindQuery");
        query.Text = "sample";
        window.Height = 420;
        foreach (var width in new[] { 400, 320 })
        {
            window.Width = width;
            await MainWindowTests.WaitForAsync(() => find.Bounds.Width == width && editor.Bounds.Width > 100, "stacked find");
            Assert.True(editor.Bounds.Height > 36);
            Assert.True(query.Bounds.Width > 100);
            Assert.True(find.TranslatePoint(default, window)!.Value.Y >= editor.TranslatePoint(default, window)!.Value.Y + editor.Bounds.Height - 1);
        }
        var note = Assert.IsType<NoteTab>(window.FindControl<ListBox>("NoteList")!.SelectedItem);
        var history = UndoManager.Instance.GetOrCreateStack(note.Id);
        if (!compressHistory) history.MaxBytes = 1;
        Click(FindButton(find, Strings.Find_ReplaceAll));
        if (compressHistory) history.CollapseTier1IntoTier2();
        Assert.Equal(compressHistory, UndoManager.Instance.CanUndo(note.Id));
        var undo = window.FindControl<Button>("UndoToastButton")!;
        await MainWindowTests.WaitForAsync(() => undo.IsEffectivelyVisible && undo.Bounds.Width > 0, "visible undo");
        Click(undo);
        Assert.Equal("sample", editor.Text);
        window.Width = 1000;
        await MainWindowTests.WaitForAsync(() => find.Bounds.Width == 280 && editor.Bounds.Width > 300, "side find");
        Click(FindButton(find, Strings.Find_ReplaceAll));
        Assert.True(undo.IsEffectivelyVisible);
        editor.Text = "subsequent edit";
        await MainWindowTests.WaitForAsync(() => !undo.IsEffectivelyVisible, "dismiss outdated replacement undo");
    }

    [AvaloniaFact]
    public async Task PreferencesAndHelpOpenFromMenuAndStoreThemeAndFont()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
        ClickMenu(window, "PreferencesMenuItem");
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, Strings.Pref_ThemeDark)), "preferences content");
        Assert.True(panel.IsVisible);
        var theme = FindButton(panel, Strings.Pref_ThemeDark);
        window.UpdateLayout();
        var logo = panel.GetVisualDescendants().OfType<Image>().Single(i => i.Classes.Contains("aboutLogo"));
        Assert.NotNull(logo.Source);
        Assert.Equal(new Size(64, 64), logo.Bounds.Size);
        var labels = panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
        Assert.Contains("LANGUAGE", labels);
        Assert.Contains("STARTUP", labels);
        Assert.DoesNotContain("Language", labels);
        Assert.DoesNotContain("On startup", labels);
        Assert.Single(labels, label => label == "100%");
        Button FontButton(string name) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => global::Avalonia.Automation.AutomationProperties.GetName(button) == name);
        var decrease = FontButton(Strings.Help_FontDecrease);
        var reset = FontButton(Strings.Help_FontReset);
        Assert.False(reset.IsEnabled);
        Assert.Contains("iconButton", decrease.Classes);
        ((IPseudoClasses)decrease.Classes).Set(":pointerover", true);
        var toolbar = window.FindControl<Button>("FindButton")!;
        Assert.True(toolbar.IsEffectivelyEnabled);
        ((IPseudoClasses)toolbar.Classes).Set(":pointerover", true);
        Assert.Equal(toolbar.Background, decrease.Background);
        ((IPseudoClasses)toolbar.Classes).Set(":pointerover", false);
        ((IPseudoClasses)decrease.Classes).Set(":pointerover", false);
        Click(theme);
        await MainWindowTests.WaitForAsync(() => window.RequestedThemeVariant == ThemeVariant.Dark, "apply dark theme");

        Click(FontButton(Strings.Help_FontIncrease));
        var editor = Assert.IsType<TextBox>(window.FindControl<TextBox>("Editor"));
        await MainWindowTests.WaitForAsync(() => editor.FontSize == 14 &&
            window.FindControl<TextBlock>("ToastText")?.Text == "108%", "increase and persist editor font");
        Assert.Equal("dark", await PreferenceStore.GetPreferenceAsync("theme"));
        Assert.Equal("14", await PreferenceStore.GetPreferenceAsync("font_size"));
        Assert.True(reset.IsEnabled);
        Click(reset);
        await MainWindowTests.WaitForAsync(() => editor.FontSize == 13 && !reset.IsEnabled &&
            window.FindControl<TextBlock>("ToastText")?.Text == "100%", "reset editor font");
        Assert.Equal("13", await PreferenceStore.GetPreferenceAsync("font_size"));

        Click(FindButton(panel, "New note"));
        await MainWindowTests.WaitForAsync(() => FindButton(panel, "New note").Classes.Contains("active"), "startup choice selected");
        Assert.Equal("new", await PreferenceStore.GetPreferenceAsync("startup_note"));

        Click(FindButton(panel, Strings.Help_Title));
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == Strings.Help_Find), "shortcut reference");
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<Button>(), button => button == theme);
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Assert.False(panel.IsVisible);
        var find = Assert.IsType<Border>(window.FindControl<Border>("FindHost"));
        Assert.True(find.IsVisible);
        var query = find.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FindQuery");
        await MainWindowTests.WaitForAsync(() => query.IsFocused, "find query focus after switching panels");
    }

    [AvaloniaFact]
    public async Task LanguageSelectionRelocalizesOpenPreferencesAndPreservesTheNote()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
        var editor = Assert.IsType<TextBox>(window.FindControl<TextBox>("Editor"));
        var list = Assert.IsType<ListBox>(window.FindControl<ListBox>("NoteList"));
        var active = Assert.IsType<NoteTab>(list.SelectedItem);
        editor.Text = "Uncommitted note";
        editor.Focus();
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        var find = Assert.IsType<Border>(window.FindControl<Border>("FindHost"));
        var query = find.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FindQuery");
        var originalPlaceholder = query.PlaceholderText;
        query.Text = "note";
        ClickMenu(window, "PreferencesMenuItem");
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>()
            .Any(button => Equals(button.Content, "Česky")), "language controls");
        Click(FindButton(panel, "Česky"));
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == "Motiv"), "Czech preferences live");
        Assert.Empty(window.OwnedWindows);
        Assert.Equal("cs", await PreferenceStore.GetPreferenceAsync("language"));
        Assert.DoesNotContain(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text is "Jazyk" or "Při spuštění");
        Assert.NotEqual(originalPlaceholder, query.PlaceholderText);
        var wholeWord = find.GetVisualDescendants().OfType<CheckBox>().Single(control => control.Name == "FindWholeWord");
        Assert.Equal("Celá slova", global::Avalonia.Automation.AutomationProperties.GetName(wholeWord));
        Assert.Equal("Celá slova", ToolTip.GetTip(wholeWord));
        Assert.Equal("note", query.Text);
        Assert.Same(active, list.SelectedItem);
        Assert.Equal("Uncommitted note", editor.Text);

        Click(FindButton(panel, "English"));
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<TextBlock>()
            .Any(text => text.Text == "Theme"), "English preferences live");
        Assert.Equal("en", await PreferenceStore.GetPreferenceAsync("language"));
        Assert.Same(active, list.SelectedItem);
        Assert.Equal("Uncommitted note", editor.Text);
    }

    [AvaloniaFact]
    public async Task SwitchingPanelsCancelsCaptureAndOrphanRefreshDismissesOnlyRecovery()
    {
        var previousShortcuts = MainWindow.Shortcuts;
        var previousSessions = MainWindow.OrphanSessionGuids;
        var pauses = new List<bool>();
        MainWindow.Shortcuts = new HotkeySession(() => ShortcutBinding.Default.Display, (_, _) => Task.FromResult(true), pauses.Add);
        MainWindow.OrphanSessionGuids = () => ["unowned"];
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            await SessionStore.CreateSessionAsync("unowned", "Old desktop", 1);
            await NoteStore.InsertNoteAsync("unowned", "Old note", "Text", false, 1);
            var panel = window.FindControl<Border>("PanelHost")!;
            ClickMenu(window, "PreferencesMenuItem");
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<HotkeyRecorder>().Any(), "recorder");
            var recorder = panel.GetVisualDescendants().OfType<HotkeyRecorder>().Single();
            Click(FindButton(panel, Strings.Pref_HotkeyRecord));
            Assert.True(recorder.IsRecording);
            ClickMenu(window, "CleanupMenuItem");
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<CheckBox>().Any(), "cleanup filters");
            Assert.False(recorder.IsRecording);
            Assert.Equal(new[] { true, false }, pauses);
            var cleanup = panel.Child;
            window.NotifyOrphansChanged();
            Assert.True(panel.IsVisible);
            Assert.Same(cleanup, panel.Child);
            ClickMenu(window, "CleanupMenuItem");
            Assert.False(panel.IsVisible);
            ClickMenu(window, "RecoveryMenuItem");
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == "Old desktop"), "recovery preview");
            window.NotifyOrphansChanged();
            Assert.False(panel.IsVisible);
            Assert.Null(panel.Child);
        }
        finally
        {
            MainWindow.OrphanSessionGuids = previousSessions;
            MainWindow.Shortcuts = previousShortcuts;
        }
    }

    [AvaloniaFact]
    public async Task ShortcutRecordingIgnoresUnmodifiedKeysAndCancelsWithEscape()
    {
        var previous = MainWindow.Shortcuts;
        var pauses = new List<bool>();
        var keys = new List<(Key, KeyModifiers)>();
        MainWindow.Shortcuts = new HotkeySession(
            () => keys.Count == 0 ? new ShortcutKeys("Win", "Shift", "N") : new ShortcutKeys("Ctrl", "F9"),
            (key, modifiers) =>
            {
                keys.Add((key, modifiers));
                return Task.FromResult(true);
            }, pauses.Add);
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
            ClickMenu(window, "PreferencesMenuItem");
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>()
                .Any(button => Equals(button.Content, Strings.Pref_HotkeyRecord)), "record button");
            var record = FindButton(panel, Strings.Pref_HotkeyRecord);
            string?[] Keycaps() => panel.GetVisualDescendants().OfType<Border>()
                .Where(b => b.Classes.Contains("hotkeyBadge")).Select(b => Assert.IsType<TextBlock>(b.Child).Text).ToArray();
            Assert.Equal(new[] { "Win", "Shift", "N" }, Keycaps());
            Click(record);
            Assert.Equal(Strings.Common_Cancel, record.Content);
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Strings.Pref_HotkeyPressKeys);
            Assert.Empty(Keycaps());
            PressKey(window, Key.F9, KeyModifiers.None);
            Assert.Empty(keys);
            PressKey(window, Key.Escape, KeyModifiers.None);
            Assert.Equal(Strings.Pref_HotkeyRecord, record.Content);
            Assert.Equal(new[] { "Win", "Shift", "N" }, Keycaps());
            Assert.True(panel.IsVisible);

            Click(record);
            Click(record);
            Assert.Equal(Strings.Pref_HotkeyRecord, record.Content);
            Click(record);
            PressKey(window, Key.F9, KeyModifiers.Control);
            Assert.Equal((Key.F9, KeyModifiers.Control), Assert.Single(keys));
            Assert.Equal(new[] { true, false, true, false, true, false }, pauses);
            Assert.Equal(new[] { "Ctrl", "F9" }, Keycaps());
        }
        finally
        {
            MainWindow.Shortcuts = previous;
        }
    }

    [AvaloniaTheory]
    [InlineData("0")]
    [InlineData("9999999999")]
    public async Task ReplacingStoredCleanupIntervalDisablesStartupDeletion(string replacement)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await PreferenceStore.SetPreferenceAsync("auto_delete_days", "7");
        var old = await NoteStore.InsertNoteAsync("other", "old", "preserved", false, 0);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@time WHERE id=@id",
            ("@time", DateTime.Now.AddDays(-30)), ("@id", old));
        ClickMenu(window, "CleanupMenuItem");
        var panel = window.FindControl<Border>("PanelHost")!;
        TextBox? Interval() => panel.GetVisualDescendants().OfType<TextBox>()
            .FirstOrDefault(input => input.Classes.Contains("panelInput"));
        await MainWindowTests.WaitForAsync(() => Interval() is not null, "cleanup interval");
        var input = Assert.IsType<TextBox>(Interval());
        Assert.Equal("7", input.Text);
        input.Text = replacement;
        Assert.Equal("", await PreferenceStore.GetPreferenceAsync("auto_delete_days"));
        Assert.Equal(0, await MainWindow.RunStartupAutoDeleteAsync(DateTime.Now));
        Assert.Equal(old, Assert.Single(await NoteStore.GetNotesForDesktopAsync("other")).Id);
    }

    [AvaloniaFact]
    public async Task CleanupConfirmationDeletesOnlyPreviewedNotes()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var desktop = window.DesktopGuid;
        var old = await NoteStore.InsertNoteAsync(desktop, "old", "old content", false, 0);
        var pinned = await NoteStore.InsertNoteAsync(desktop, "pinned", "pinned content", true, 1);
        var recent = await NoteStore.InsertNoteAsync(desktop, "recent", "recent content", false, 2);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at = @old WHERE id IN (@one, @two)",
            ("@old", DateTime.Now.AddDays(-30)), ("@one", old), ("@two", pinned));
        await window.ReloadNotesAsync();

        var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
        ClickMenu(window, "CleanupMenuItem");
        var one = string.Format(Strings.Cleanup_DeleteN_One, 1);
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, one)),
            "single cleanup candidate");
        Click(FindButton(panel, one));
        await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "cleanup confirmation");
        var confirmation = Assert.Single(window.OwnedWindows);
        Click(FindButton(confirmation, Strings.Common_Delete));

        var list = Assert.IsType<ListBox>(window.FindControl<ListBox>("NoteList"));
        await MainWindowTests.WaitForAsync(() => list.Items.OfType<NoteTab>().All(note => note.Id != old), "cleanup list refreshed");
        var remaining = (await NoteStore.GetNotesForDesktopAsync(desktop)).Select(note => note.Id).ToHashSet();
        Assert.DoesNotContain(old, remaining);
        Assert.Contains(pinned, remaining);
        Assert.Contains(recent, remaining);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupRechecksCandidateEligibilityBeforeAndAfterConfirmation(bool afterConfirmation)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var old = await NoteStore.InsertNoteAsync(window.DesktopGuid, "old", "old content", false, 0);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at = @old WHERE id = @id",
            ("@old", DateTime.Now.AddDays(-30)), ("@id", old));
        await window.ReloadNotesAsync();
        var list = Assert.IsType<ListBox>(window.FindControl<ListBox>("NoteList"));
        var candidate = list.Items.OfType<NoteTab>().Single(note => note.Id == old);
        list.SelectedItem = candidate;
        var editor = Assert.IsType<TextBox>(window.FindControl<TextBox>("Editor"));
        await MainWindowTests.WaitForAsync(() => editor.Text == "old content" && editor.IsEffectivelyEnabled, "old note selected");
        var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
        ClickMenu(window, "CleanupMenuItem");
        var one = string.Format(Strings.Cleanup_DeleteN_One, 1);
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, one)),
            "candidate previewed");

        if (afterConfirmation)
        {
            Click(FindButton(panel, one));
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "cleanup confirmation");
            candidate.Pinned = true;
            Click(FindButton(Assert.Single(window.OwnedWindows), Strings.Common_Delete));
        }
        else
        {
            editor.Text = "recently edited";
            Click(FindButton(panel, one));
        }

        await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 0 &&
            panel.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, Strings.Cleanup_Delete0)),
            "cleanup candidate no longer eligible");
        Assert.Contains(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid), note => note.Id == old);
    }

    [AvaloniaFact]
    public async Task MissingWorkspaceListAllowsOpeningButNotMovingOrDeletingSavedSessions()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        const string saved = "x11-workspace-2";
        await SessionStore.CreateSessionAsync(saved, null, 1);
        await NoteStore.InsertNoteAsync(saved, "work", "saved", true, 0);
        var previousSessions = MainWindow.OrphanSessionGuids;
        var previousUnavailable = MainWindow.IsWorkspaceListUnavailable;
        var previousOpen = MainWindow.OpenUnverifiedSession;
        try
        {
            string? opened = null;
            MainWindow.OrphanSessionGuids = () => new[] { saved };
            MainWindow.IsWorkspaceListUnavailable = () => true;
            MainWindow.OpenUnverifiedSession = guid => opened = guid;
            window.UpdateOrphanBadge();
            ClickMenu(window, "RecoveryMenuItem");
            var panel = window.FindControl<Border>("PanelHost")!;
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>()
                .Any(b => Equals(b.Content, "Open saved session")), "saved session");
            Assert.DoesNotContain(panel.GetVisualDescendants().OfType<Button>(),
                b => Equals(b.Content, Strings.Common_Delete) || Equals(b.Content, Strings.Recovery_Adopt));
            Click(FindButton(panel, "Open saved session"));
            Assert.Equal(saved, opened);
        }
        finally
        {
            MainWindow.OrphanSessionGuids = previousSessions;
            MainWindow.IsWorkspaceListUnavailable = previousUnavailable;
            MainWindow.OpenUnverifiedSession = previousOpen;
        }
    }

    [AvaloniaFact]
    public async Task RecoveryAdoptsOrphanNotesAndUpdatesBadge()
    {
        var sessions = new HashSet<string>();
        var previousSessions = MainWindow.OrphanSessionGuids;
        var previousOwner = MainWindow.DesktopHasWindow;
        var previousLive = MainWindow.CanOpenRecoveryDesktop;
        var previousResolved = MainWindow.OrphanSessionResolved;
        MainWindow.OrphanSessionGuids = () => sessions;
        MainWindow.OrphanSessionResolved = guid => sessions.Remove(guid);
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            const string orphan = "old-desktop";
            await SessionStore.CreateSessionAsync(orphan, "Previous desktop", 1);
            var note = await NoteStore.InsertNoteAsync(orphan, "Recovered tab", "Recovered content", true, -12);
            await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@time WHERE id=@id",
                ("@time", DateTime.Now.AddDays(-30)), ("@id", note));
            sessions.Add(orphan);
            window.UpdateOrphanBadge();

            var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
            var menu = Assert.IsType<MenuItem>(window.FindControl<MenuItem>("RecoveryMenuItem"));
            Assert.True(menu.IsVisible);
            ClickMenu(window, "RecoveryMenuItem");
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>()
                .Any(button => Equals(button.Content, Strings.Recovery_Adopt)), "orphan preview");
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Previous desktop");
            // The orphan may have acquired a live owner since the preview was built.
            MainWindow.DesktopHasWindow = guid => guid == orphan;
            Click(FindButton(panel, Strings.Recovery_Adopt));
            Assert.True(await SessionStore.SessionExistsAsync(orphan));
            Assert.Equal(note, Assert.Single(await NoteStore.GetNotesForDesktopAsync(orphan)).Id);
            MainWindow.DesktopHasWindow = previousOwner;
            MainWindow.CanOpenRecoveryDesktop = guid => guid == orphan;
            window.UpdateOrphanBadge();
            Assert.False(menu.IsVisible);
            Click(FindButton(panel, Strings.Recovery_Adopt));
            Assert.True(await SessionStore.SessionExistsAsync(orphan));
            MainWindow.CanOpenRecoveryDesktop = previousLive;
            window.UpdateOrphanBadge();
            Click(FindButton(panel, Strings.Recovery_Adopt));

            await MainWindowTests.WaitForAsync(() => !panel.IsVisible && !menu.IsVisible, "orphan resolved");
            Assert.False(await SessionStore.SessionExistsAsync(orphan));
            var adopted = Assert.Single(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid), item => item.Id == note);
            Assert.Equal("Recovered content", adopted.Content);
            Assert.False(adopted.Pinned);
            Assert.True(adopted.SortOrder > (await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid)).First(n => n.Id != note).SortOrder);
            Assert.Equal(0, await NoteStore.DeleteOldNotesAsync(DateTime.Now.AddDays(-7)));

            const string toDelete = "another-old-desktop";
            await SessionStore.CreateSessionAsync(toDelete, "Another previous desktop", 2);
            await NoteStore.InsertNoteAsync(toDelete, "To delete", "Unneeded content", false, 0);
            sessions.Add(toDelete);
            window.UpdateOrphanBadge();
            ClickMenu(window, "RecoveryMenuItem");
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<Button>()
                .Any(button => Equals(button.Content, Strings.Common_Delete)), "second orphan preview");
            Click(FindButton(panel, Strings.Common_Delete));
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "confirm session deletion");
            Assert.True(await SessionStore.SessionExistsAsync(toDelete));
            Click(FindButton(Assert.Single(window.OwnedWindows), Strings.Common_Delete));
            await MainWindowTests.WaitForAsync(() => !panel.IsVisible && !menu.IsVisible, "orphan deleted");
            Assert.Empty(window.OwnedWindows);
            Assert.False(await SessionStore.SessionExistsAsync(toDelete));
            Assert.Empty(await NoteStore.GetNotesForDesktopAsync(toDelete));
        }
        finally
        {
            MainWindow.OrphanSessionGuids = previousSessions;
            MainWindow.DesktopHasWindow = previousOwner;
            MainWindow.CanOpenRecoveryDesktop = previousLive;
            MainWindow.OrphanSessionResolved = previousResolved;
        }
    }

    private static Button FindButton(Visual root, string label) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, label));

    [AvaloniaTheory]
    [InlineData("target")]
    [InlineData(null)]
    public async Task InterruptedMoveReviewClearsOnlyConfirmedMarkerAndPreservesNotes(string? target)
    {
        var oldReview = MainWindow.ReviewPendingMoves;
        var oldResolved = MainWindow.PendingMoveResolved;
        var oldRefresh = MainWindow.RefreshOrphanSessionsAsync;
        int refreshes = 0;
        MainWindow.RefreshOrphanSessionsAsync = () => { refreshes++; return Task.CompletedTask; };
        var oldCanOpen = MainWindow.CanOpenRecoveryDesktop;
        var oldOpen = MainWindow.OpenRecoveryDesktopAsync;
        var moves = new List<PendingMove>();
        var opened = new List<string>();
        MainWindow.ReviewPendingMoves = () => moves;
        MainWindow.PendingMoveResolved = id => moves.RemoveAll(move => move.Id == id);
        MainWindow.CanOpenRecoveryDesktop = guid => guid == "source";
        MainWindow.OpenRecoveryDesktopAsync = guid =>
        {
            opened.Add(guid);
            return Task.CompletedTask;
        };
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            const string source = "source";
            const string targetDesktop = "target";
            await SessionStore.CreateSessionAsync(source, "Source notes", 1);
            await SessionStore.CreateSessionAsync(targetDesktop, "Destination notes", 2);
            var sourceId = await NoteStore.InsertNoteAsync(source, "Source tab", "Source content", true, 0);
            var targetId = await NoteStore.InsertNoteAsync(targetDesktop, "Destination tab", "Destination content", false, 0);
            var markerId = await PendingMoveStore.InsertPendingMoveAsync("legacy-window", source, target);
            var otherId = await PendingMoveStore.InsertPendingMoveAsync("legacy-window", "unrelated", null);
            moves.AddRange((await PendingMoveStore.GetPendingMovesAsync()).OrderBy(move => move.Id));
            window.UpdateOrphanBadge();

            var panel = Assert.IsType<Border>(window.FindControl<Border>("PanelHost"));
            var menu = Assert.IsType<MenuItem>(window.FindControl<MenuItem>("RecoveryMenuItem"));
            Assert.True(menu.IsVisible);
            ClickMenu(window, "RecoveryMenuItem");
            const string clear = "Clear pending move";
            Button[] ClearButtons() => panel.GetVisualDescendants().OfType<Button>()
                .Where(button => Equals(button.Content, clear)).ToArray();
            await MainWindowTests.WaitForAsync(() => ClearButtons().Length == 2, "pending move previews");
            var labels = panel.GetVisualDescendants().OfType<TextBlock>()
                .Select(text => text.Text ?? text.Inlines?.Text).ToArray();
            Assert.Contains("Source tab \u2014 Source content", labels);
            Assert.Contains(target is null ? "Destination was not recorded." : "Destination tab \u2014 Destination content", labels);
            Click(FindButton(panel, "Open desktop"));
            Assert.Equal(source, Assert.Single(opened));

            Click(ClearButtons()[0]);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "clear pending confirmation");
            Click(FindButton(Assert.Single(window.OwnedWindows), Strings.Common_Cancel));
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 0 &&
                ClearButtons()[0].IsEffectivelyEnabled, "cancelled pending review");
            Assert.Equal(2, (await PendingMoveStore.GetPendingMovesAsync()).Count);
            Assert.True(menu.IsVisible);

            Click(ClearButtons()[0]);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "clear pending confirmation again");
            Click(FindButton(Assert.Single(window.OwnedWindows), clear));
            await MainWindowTests.WaitForAsync(() => ClearButtons() is [{ IsEffectivelyEnabled: true }],
                "remaining pending move preview");
            Assert.True(menu.IsVisible);
            Assert.Equal(otherId, Assert.Single(await PendingMoveStore.GetPendingMovesAsync()).Id);
            Assert.Equal(0, refreshes);
            Assert.NotEqual(markerId, otherId);
            Assert.True(await SessionStore.SessionExistsAsync(source));
            Assert.True(await SessionStore.SessionExistsAsync(targetDesktop));
            var sourceNote = Assert.Single(await NoteStore.GetNotesForDesktopAsync(source));
            var targetNote = Assert.Single(await NoteStore.GetNotesForDesktopAsync(targetDesktop));
            Assert.Equal((sourceId, "Source content", true), (sourceNote.Id, sourceNote.Content, sourceNote.Pinned));
            Assert.Equal((targetId, "Destination content", false), (targetNote.Id, targetNote.Content, targetNote.Pinned));

            Click(FindButton(panel, clear));
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "clear remaining marker");
            Click(FindButton(Assert.Single(window.OwnedWindows), clear));
            await MainWindowTests.WaitForAsync(() => !panel.IsVisible && !menu.IsVisible, "pending move badge cleared");
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
            Assert.Equal(1, refreshes);
        }
        finally
        {
            MainWindow.ReviewPendingMoves = oldReview;
            MainWindow.PendingMoveResolved = oldResolved;
            MainWindow.RefreshOrphanSessionsAsync = oldRefresh;
            MainWindow.CanOpenRecoveryDesktop = oldCanOpen;
            MainWindow.OpenRecoveryDesktopAsync = oldOpen;
        }
    }

    private static void Click(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static void PressKey(MainWindow window, Key key, KeyModifiers modifiers) =>
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void ClickMenu(MainWindow window, string name)
    {
        var menu = Assert.IsType<MenuItem>(window.FindControl<MenuItem>(name));
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, menu));
    }

    [Fact]
    public void CzechPanelsUseSharedResourcesAndPluralForms()
    {
        var original = PanelLanguage.Current;
        try
        {
            PanelLanguage.Apply("en");
            var english = Strings.Recovery_Header;
            PanelLanguage.Apply("cs");
            Assert.Equal("cs", PanelLanguage.Current);
            Assert.NotEqual(english, Strings.Recovery_Header);
            Assert.Equal(Strings.Cleanup_DeleteN_Few, PanelLanguage.Plural(Strings.Cleanup_DeleteN_One,
                Strings.Cleanup_DeleteN_Few, Strings.Cleanup_DeleteN, 3));
        }
        finally { PanelLanguage.Apply(original); }
    }

    [AvaloniaFact]
    public async Task StartupAutoDeleteUsesStoredDaysAcrossDesktopsAndPreservesPinned()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var old = await NoteStore.InsertNoteAsync("one", "old", "old", false, 0);
        var pinned = await NoteStore.InsertNoteAsync("two", "pinned", "pinned", true, 0);
        var recent = await NoteStore.InsertNoteAsync("two", "recent", "recent", false, 1);
        var now = new DateTime(2026, 6, 15, 12, 0, 0);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at = @old WHERE id IN (@oldId, @pinnedId)",
            ("@old", now.AddDays(-30)), ("@oldId", old), ("@pinnedId", pinned));
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at = @now WHERE id = @recent",
            ("@now", now), ("@recent", recent));

        Assert.Equal(0, await MainWindow.RunStartupAutoDeleteAsync(now));
        await PreferenceStore.SetPreferenceAsync("auto_delete_days", "7");
        Assert.Equal(1, await MainWindow.RunStartupAutoDeleteAsync(now));
        Assert.DoesNotContain(await NoteStore.GetNotesForDesktopAsync("one"), note => note.Id == old);
        var preserved = await NoteStore.GetNotesForDesktopAsync("two");
        Assert.Equal(new[] { pinned, recent }, preserved.Select(note => note.Id));
    }
}
