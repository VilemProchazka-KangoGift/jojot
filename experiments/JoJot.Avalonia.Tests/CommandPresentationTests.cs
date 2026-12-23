using System.Collections;
using System.Globalization;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using JoJot.Resources;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class CommandPresentationTests
{
    [Fact]
    public void EnglishAndCzechResourcesExposeMatchingKeysAndArguments()
    {
        static Dictionary<string, string> Resources(CultureInfo culture) =>
            Strings.ResourceManager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
                .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);

        var english = Resources(CultureInfo.InvariantCulture);
        var czech = Resources(CultureInfo.GetCultureInfo("cs"));
        var properties = typeof(Strings).GetProperties().Where(p => p.PropertyType == typeof(string));
        Assert.Equal(english.Keys.Order(), properties.Select(p => p.Name).Order());
        Assert.Equal(english.Keys.Order(), czech.Keys.Order());
        foreach (var (key, value) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(czech[key]), key);
            Assert.Equal(CompositeFormat.Parse(value).MinimumArgumentCount,
                CompositeFormat.Parse(czech[key]).MinimumArgumentCount);
        }
    }

    [AvaloniaFact]
    public async Task CopyUsesTheSameGlyphAndShortcutAcrossEditorSurfaces()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var button = window.FindControl<Button>("CopyButton")!;
        var glyph = Assert.IsType<PathIcon>(button.Content).Data;
        Assert.NotNull(glyph);
        var selection = window.FindControl<Button>("SelectionCopy")!;
        Assert.Same(glyph, Assert.IsType<StackPanel>(selection.Content).Children.OfType<PathIcon>().Single().Data);
        var editor = window.FindControl<TextBox>("Editor")!;
        var copy = editor.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Copy"));
        Assert.Same(glyph, Assert.IsType<PathIcon>(copy.Icon).Data);
        Assert.Equal(Key.C, copy.InputGesture!.Key);
        Assert.Equal(KeyModifiers.Control, copy.InputGesture.KeyModifiers);
        Assert.Contains("Ctrl+C", Assert.IsType<string>(ToolTip.GetTip(button)));

        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.OemQuestion, KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift });
        var panel = window.FindControl<Border>("PanelHost")!;
        window.UpdateLayout();
        var shortcuts = panel.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.Classes.Contains("shortcutKey")).ToArray();
        var keys = Assert.Single(shortcuts, text => text.Text == "Ctrl+C");
        var badge = Assert.IsType<Border>(keys.Parent);
        Assert.Contains(Assert.IsType<Grid>(badge.Parent).Children.OfType<TextBlock>(),
            text => text.Text == Strings.Help_Copy);
        Assert.Contains(shortcuts, text => text.Text == "Ctrl+O");
    }

    [AvaloniaFact]
    public async Task SwitchingLanguageRefreshesAccessibleNamesAndMenusTogether()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var hamburger = window.FindControl<Button>("HamburgerButton")!;
        var list = window.FindControl<ListBox>("NoteList")!;
        var note = Assert.IsType<JoJot.Models.NoteTab>(list.SelectedItem);
        var labelChanges = 0;
        note.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(note.FileNoteLabel)) labelChanges++;
        };
        var preferences = window.FindControl<MenuItem>("PreferencesMenuItem")!;
        var panel = window.FindControl<Border>("PanelHost")!;
        preferences.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, preferences));
        foreach (var (language, theme, menu, copy) in new[]
                 { ("Česky", "Motiv", "Nabídka", "Kopírovat"), ("English", "Theme", "Menu", "Copy") })
        {
            Button? choice = null;
            await MainWindowTests.WaitForAsync(() => (choice = panel.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => Equals(b.Content, language))) is not null, language);
            choice!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, choice));
            await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == theme), theme);
            Assert.Equal(menu, AutomationProperties.GetName(hamburger));
            Assert.Equal(menu, ToolTip.GetTip(hamburger));
            Assert.Equal(Strings.Accessibility_DismissNotification,
                AutomationProperties.GetName(window.FindControl<Button>("DismissToastButton")!));
            Assert.Equal(Strings.Accessibility_FileBackedNote, note.FileNoteLabel);
            Assert.Equal(language == "Česky" ? 1 : 2, labelChanges);
            Assert.Equal(Strings.Menu_Preferences, preferences.Header);
            Assert.Equal(copy, AutomationProperties.GetName(window.FindControl<Button>("SelectionCopy")!));
            var editor = window.FindControl<TextBox>("Editor")!;
            var copyItem = editor.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.InputGesture?.Key == Key.C);
            Assert.Equal(copy, copyItem.Header);
            Assert.Equal(Strings.Help_Copy, AutomationProperties.GetName(window.FindControl<Button>("CopyButton")!));
            foreach (var (name, tooltip) in new[]
            {
                ("AddButton", Strings.Tooltip_NewTab), ("CopyButton", Strings.Tooltip_Copy),
                ("PasteButton", Strings.Tooltip_Paste), ("DeleteButton", Strings.Tooltip_Delete),
                ("UndoButton", Strings.Tooltip_Undo), ("RedoButton", Strings.Tooltip_Redo),
                ("PinButton", Strings.Tooltip_Pin), ("CloneButton", Strings.Tooltip_Clone),
                ("SaveButton", Strings.Tooltip_Save), ("SaveAsButton", Strings.Tooltip_SaveAs),
                ("FindButton", Strings.Tooltip_Find),
            })
                Assert.Equal(tooltip, ToolTip.GetTip(window.FindControl<Button>(name)!));
        }
    }
}
