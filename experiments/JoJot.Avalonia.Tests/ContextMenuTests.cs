using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using JoJot.Models;
using JoJot.Resources;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class ContextMenuTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HamburgerUsesTheSamePaletteAndIconsWithOrWithoutRecovery(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        var button = window.FindControl<Button>("HamburgerButton")!;
        var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
        var recovery = window.FindControl<MenuItem>("RecoveryMenuItem")!;
        var preferences = window.FindControl<MenuItem>("PreferencesMenuItem")!;

        foreach (var showRecovery in new[] { false, true })
        {
            recovery.IsVisible = showRecovery;
            flyout.ShowAt(button);
            var inside = new Point(34, 12);
            await MainWindowTests.WaitForAsync(() => preferences.TranslatePoint(inside, window) is { } point &&
                window.InputHitTest(point) is Visual target && preferences.IsVisualAncestorOf(target), "main menu ready for input");
            var menu = preferences.FindAncestorOfType<MenuFlyoutPresenter>()!;
            menu.UpdateLayout();
            var surface = menu.GetVisualDescendants().OfType<Border>().First();
            Assert.Equal(ThemeColor(window, "c-win-bg"), ColorOf(surface.Background));
            Assert.Equal(ThemeColor(window, "c-border"), ColorOf(surface.BorderBrush));
            var visible = menu.Items.OfType<Control>().Where(c => c.IsVisible).ToArray();
            Assert.IsType<MenuItem>(visible.First());
            Assert.Equal(showRecovery ? 5 : 4, visible.OfType<MenuItem>().Count());
            Assert.All(visible.OfType<MenuItem>(), item =>
            {
                var icon = Assert.IsType<global::Avalonia.Controls.Shapes.Path>(item.Icon);
                Assert.NotNull(icon.Data);
                Assert.Equal(ThemeColor(window, "c-accent"), ColorOf(icon.Stroke));
            });
            Assert.Equal(Key.O, window.FindControl<MenuItem>("OpenFilesMenuItem")!.InputGesture!.Key);
            window.MouseMove(preferences.TranslatePoint(inside, window)!.Value);
            await MainWindowTests.WaitForAsync(() => preferences.IsPointerOver, "preferences hover");
            var highlight = preferences.GetVisualDescendants().OfType<Border>().First();
            Assert.Equal(ThemeColor(window, "c-hover-bg"), ColorOf(highlight.Background));
            Assert.InRange(highlight.TranslatePoint(default, menu)!.Value.X, 5, 7);
            AssertCompactMenuItem(preferences);
            window.MouseMove(new Point(1, 1));
            flyout.Hide();
        }
    }

    [AvaloniaFact]
    public async Task EditorRightClickRespectsSelectionAndUsesEditorCommands()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = Assert.IsType<ContextMenu>(editor.ContextMenu);
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Assert.Equal(new[] { "Undo", "Redo", "Cut", "Copy", "Paste", "Select all" },
            items.Select(item => item.Header?.ToString()));
        Assert.All(items, item => Assert.NotNull(item.Icon));
        Assert.Equal(Key.C, items[3].InputGesture!.Key);

        window.UpdateLayout();
        var point = editor.TranslatePoint(new Point(34, 28), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        await MainWindowTests.WaitForAsync(() => menu.IsOpen, "editor context menu");
        Assert.False(items[2].IsEnabled);
        Assert.False(items[3].IsEnabled);
        menu.Close();

        editor.Text = "menu text";
        editor.SelectionStart = 0;
        editor.SelectionEnd = 4;
        Assert.False(menu.IsOpen);
        menu.Open(editor);
        Assert.True(items[2].IsEnabled);
        Assert.True(items[3].IsEnabled);
        items[5].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, items[5]));
        Assert.Equal("menu text", editor.SelectedText);
        menu.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TabAndEditorMenusUseTheCurrentWindowTheme(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        var list = window.FindControl<ListBox>("NoteList")!;
        var editor = window.FindControl<TextBox>("Editor")!;
        var note = Assert.IsType<NoteTab>(list.SelectedItem);
        editor.Text = "sample";
        editor.SelectAll();
        var tabMenu = window.BuildTabContextMenu(note);
        Assert.Contains(tabMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, Strings.Ctx_Save) && item.InputGesture?.Key == Key.S);
        foreach (var menu in new[] { tabMenu, editor.ContextMenu! })
        {
            menu.Open(menu == tabMenu ? list : editor);
            menu.UpdateLayout();
            var border = menu.GetVisualDescendants().OfType<Border>().First();
            Assert.Equal(ThemeColor(window, "c-win-bg"), ColorOf(border.Background));
            Assert.Equal(ThemeColor(window, "c-border"), ColorOf(border.BorderBrush));
            Assert.All(menu.Items.OfType<MenuItem>(), item =>
            {
                Assert.NotNull(item.Icon);
                AssertCompactMenuItem(item);
            });
            var command = menu.Items.OfType<MenuItem>().First(item => item.IsEnabled && item.InputGesture is not null);
            var parts = command.GetVisualDescendants().ToArray();
            var highlight = parts.OfType<Border>().Single(b => b.Name == "PART_LayoutRoot");
            var header = parts.OfType<ContentPresenter>().Single(p => p.Name == "PART_HeaderPresenter");
            var shortcut = parts.OfType<TextBlock>().Single(t => t.Name == "PART_InputGestureText");
            Assert.Equal(ThemeColor(window, "c-text-muted"), ColorOf(shortcut.Foreground));
            command.IsSelected = true;
            menu.UpdateLayout();
            Assert.Equal(ThemeColor(window, "c-hover-bg"), ColorOf(highlight.Background));
            Assert.Equal(ThemeColor(window, "c-text-primary"), ColorOf(header.Foreground));
            Assert.Equal(ThemeColor(window, "c-text-muted"), ColorOf(shortcut.Foreground));
            command.IsSelected = false;
            command.IsEnabled = false;
            Assert.Equal(ThemeColor(window, "c-text-muted"), ColorOf(header.Foreground));
            Assert.Equal(ThemeColor(window, "c-text-muted"), ColorOf(shortcut.Foreground));
            menu.Close();
        }
    }

    private static Color ThemeColor(MainWindow window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var value));
        return ColorOf(Assert.IsAssignableFrom<IBrush>(value));
    }

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static void AssertCompactMenuItem(MenuItem item)
    {
        Assert.InRange(item.Bounds.Height, 30, 31);
        var parts = item.GetVisualDescendants().OfType<Control>().ToArray();
        var icon = parts.Single(c => c.Name == "PART_IconPresenter");
        var header = parts.Single(c => c.Name == "PART_HeaderPresenter");
        double CenterY(Control part) => part.TranslatePoint(new Point(0, part.Bounds.Height / 2), item)!.Value.Y;
        Assert.InRange(Math.Abs(CenterY(icon) - CenterY(header)), 0, 1);
    }
}
