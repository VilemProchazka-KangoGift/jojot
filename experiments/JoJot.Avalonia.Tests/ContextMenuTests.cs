using Avalonia;
using Avalonia.Controls;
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
        var tabMenu = window.BuildTabContextMenu(note);
        Assert.Contains(tabMenu.Items.OfType<MenuItem>(), item => Equals(item.Header, Strings.Ctx_Save) && item.InputGesture?.Key == Key.S);
        foreach (var menu in new[] { tabMenu, editor.ContextMenu! })
        {
            menu.Open(menu == tabMenu ? list : editor);
            menu.UpdateLayout();
            Assert.True(window.TryFindResource("c-win-bg", theme, out var surface));
            var border = menu.GetVisualDescendants().OfType<Border>().First();
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(surface).Color, Assert.IsAssignableFrom<ISolidColorBrush>(border.Background).Color);
            Assert.All(menu.Items.OfType<MenuItem>(), item => Assert.NotNull(item.Icon));
            menu.Close();
        }
    }
}
