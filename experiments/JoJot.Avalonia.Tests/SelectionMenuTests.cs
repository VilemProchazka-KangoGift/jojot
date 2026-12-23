using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class SelectionMenuTests
{
    [AvaloniaTheory]
    [InlineData("PreferencesMenuItem", 850, false)]
    [InlineData("CleanupMenuItem", 640, true)]
    public async Task SelectionActionsStayReachableBesideAnOpenSidebar(string panelCommand, int width, bool cut)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.Width = width;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = window.FindControl<Border>("SelectionMenu")!;
        var panel = window.FindControl<Border>("PanelHost")!;
        editor.Text = new string('x', 64);
        window.FindControl<MenuItem>(panelCommand)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await MainWindowTests.WaitForAsync(() => panel.IsVisible && panel.Bounds.Width > 0, "sidebar open");
        window.UpdateLayout();
        var panelLeft = panel.TranslatePoint(default, window)!.Value.X;
        var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
        var end = Enumerable.Range(0, 64).Last(i => Position(presenter, i, window).X < panelLeft - 8 &&
            Position(presenter, i, window).Y == Position(presenter, 0, window).Y);
        var startPoint = Position(presenter, end - 4, window);
        var endPoint = Position(presenter, end, window);
        window.MouseDown(startPoint, MouseButton.Left);
        window.MouseMove(endPoint, RawInputModifiers.LeftMouseButton);
        window.MouseUp(endPoint, MouseButton.Left);
        window.UpdateLayout();
        Assert.Equal("xxxx", editor.SelectedText);
        Assert.True(menu.IsVisible);
        var left = menu.TranslatePoint(default, window)!.Value.X;
        Assert.InRange(left, 0, panelLeft - menu.Bounds.Width);
        var button = window.FindControl<Button>(cut ? "SelectionCut" : "SelectionCopy")!;
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Equal("xxxx", await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(cut ? 60 : 64, editor.Text!.Length);
        Assert.False(menu.IsVisible);
        Assert.True(panel.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PointerSelectionShowsOnlyCopyAndCutAndKeepsEditorFocus(bool cut)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = window.FindControl<Border>("SelectionMenu")!;
        editor.Text = "First line\nSecond line\nThird line";
        editor.Focus();
        window.UpdateLayout();
        var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
        var start = Position(presenter, 0, window);
        var end = Position(presenter, 5, window);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        Assert.False(menu.IsVisible);
        window.MouseUp(end, MouseButton.Left);
        window.UpdateLayout();
        Assert.Equal("First", editor.SelectedText);
        Assert.True(menu.IsVisible);
        Assert.Equal(28, menu.Bounds.Height);
        Assert.Equal(new[] { "SelectionCopy", "SelectionCut" },
            menu.GetVisualDescendants().OfType<Button>().Select(button => button.Name));
        var firstLine = presenter.TextLayout.HitTestTextPosition(0);
        var bottom = presenter.TranslatePoint(firstLine.BottomLeft, window)!.Value;
        var top = menu.TranslatePoint(default, window)!.Value;
        Assert.InRange(top.Y - bottom.Y, 3, 5);
        Assert.InRange(Math.Abs(top.X - bottom.X), 0, 1);
        var button = window.FindControl<Button>(cut ? "SelectionCut" : "SelectionCopy")!;
        var icon = button.GetVisualDescendants().OfType<PathIcon>().Single();
        var command = editor.ContextMenu!.Items.OfType<MenuItem>().Single(i => i.InputGesture?.Key == (cut ? Key.X : Key.C));
        Assert.Same(Assert.IsType<PathIcon>(command.Icon).Data, icon.Data);
        Assert.Equal(new Size(12, 12), icon.Bounds.Size);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        var action = button.GetVisualDescendants().OfType<ContentPresenter>().Single();
        Assert.True(window.TryFindResource("c-selection-hover", window.ActualThemeVariant, out var hover));
        Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(hover).Color, Assert.IsAssignableFrom<ISolidColorBrush>(action.Background).Color);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.False(menu.IsVisible);
        Assert.True(editor.IsFocused);
        Assert.Equal("First", await window.Clipboard!.TryGetTextAsync());
        Assert.Equal(cut ? " line\nSecond line\nThird line" : "First line\nSecond line\nThird line", editor.Text);
    }

    [AvaloniaFact]
    public async Task ReverseSelectionNearRightEdgeFitsAboveTextAndDismissesOnEscape()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = window.FindControl<Border>("SelectionMenu")!;
        editor.Text = "One\nTwo\n" + new string('a', 250);
        editor.Focus();
        window.UpdateLayout();
        var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
        var last = presenter.TextLayout.TextLines[2];
        var end = 8 + last.Length - 1;
        var start = end - 3;
        window.MouseDown(Position(presenter, end, window), MouseButton.Left);
        window.MouseMove(Position(presenter, start, window), RawInputModifiers.LeftMouseButton);
        window.MouseUp(Position(presenter, start, window), MouseButton.Left);
        window.UpdateLayout();
        Assert.True(menu.IsVisible);
        var top = presenter.TranslatePoint(presenter.TextLayout.HitTestTextPosition(start).TopLeft, editor)!.Value;
        var corner = menu.TranslatePoint(new Point(menu.Bounds.Width, menu.Bounds.Height), editor)!.Value;
        Assert.InRange(top.Y - corner.Y, 3, 5);
        Assert.InRange(corner.X, menu.Bounds.Width, editor.Bounds.Width);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(menu.IsVisible);
        Assert.Equal("aaa", editor.SelectedText);
    }

    [AvaloniaFact]
    public async Task SelectionFillingTheViewportStaysAccessibleAtMinimumSize()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.Width = 320;
        window.Height = 420;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = window.FindControl<Border>("SelectionMenu")!;
        editor.Text = string.Join('\n', Enumerable.Repeat("Long note", 200));
        editor.Focus();
        window.UpdateLayout();
        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        window.UpdateLayout();
        Assert.True(menu.IsVisible);
        var topLeft = menu.TranslatePoint(default, window)!.Value;
        var right = menu.TranslatePoint(new Point(menu.Bounds.Width, menu.Bounds.Height), editor)!.Value;
        Assert.True(topLeft.Y >= 0);
        Assert.InRange(right.X, menu.Bounds.Width, editor.Bounds.Width);
        Assert.True(right.Y <= 0);
        editor.ClearSelection();
        Assert.False(menu.IsVisible);
    }

    [AvaloniaFact]
    public async Task KeyboardSelectionOpensMenuButFindResultsAndProgrammaticSelectionsDoNot()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var menu = window.FindControl<Border>("SelectionMenu")!;
        editor.Text = "match and another match";
        editor.Focus();
        window.UpdateLayout();
        editor.SelectAll();
        Assert.False(menu.IsVisible);
        editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = 0;
        window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        window.KeyRelease(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        Assert.Equal("m", editor.SelectedText);
        Assert.True(menu.IsVisible);
        window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
        Assert.False(menu.IsVisible);
        var find = window.FindControl<Border>("FindHost")!;
        var query = find.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "FindQuery");
        query.Text = "match";
        await MainWindowTests.WaitForAsync(() => editor.SelectedText == "match", "first search match");
        Assert.False(menu.IsVisible);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(18, Math.Min(editor.SelectionStart, editor.SelectionEnd));
        Assert.False(menu.IsVisible);

        // A deliberate selection in the editor still works alongside the Find panel.
        var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
        var start = Position(presenter, 6, window);
        var end = Position(presenter, 9, window);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        window.MouseUp(end, MouseButton.Left);
        window.UpdateLayout();
        Assert.Equal("and", editor.SelectedText);
        Assert.True(menu.IsVisible);
        Assert.True(find.IsVisible);
        var copy = window.FindControl<Button>("SelectionCopy")!;
        var point = copy.TranslatePoint(new Point(8, 8), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Assert.Equal("and", await window.Clipboard!.TryGetTextAsync());
        Assert.False(menu.IsVisible);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(menu.IsVisible);
        window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
        Assert.True(menu.IsVisible);
        window.FindControl<TextBox>("SearchBox")!.Focus();
        Assert.False(menu.IsVisible);
    }

    private static Point Position(TextPresenter presenter, int index, Window window)
    {
        var rect = presenter.TextLayout.HitTestTextPosition(index);
        return presenter.TranslatePoint(new Point(rect.Left + 0.5, rect.Center.Y), window)!.Value;
    }
}
