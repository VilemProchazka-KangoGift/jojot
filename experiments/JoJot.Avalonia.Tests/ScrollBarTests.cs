using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using JoJot.Services;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class ScrollBarTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditorKeepsTextInsetsAndDragsFromOutsideTheVisibleGrip(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        var editor = window.FindControl<TextBox>("Editor")!;
        var viewer = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
        var presenter = viewer.GetVisualDescendants().OfType<ScrollContentPresenter>().Single();
        var bar = Vertical(viewer);
        window.UpdateLayout();
        Assert.False(bar.IsVisible);
        var contentWidth = presenter.Bounds.Width;
        editor.Text = string.Join('\n', Enumerable.Repeat("Line of text", 2000));
        editor.Focus();
        editor.SelectionStart = 0;
        editor.SelectionEnd = 4;
        window.UpdateLayout();

        Assert.Equal(contentWidth, presenter.Bounds.Width);
        Assert.Equal(new Point(24, 20), presenter.TranslatePoint(default, editor));
        Assert.Equal(6, editor.Bounds.Width - bar.TranslatePoint(new Point(bar.Bounds.Width, 0), editor)!.Value.X);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var grip = thumb.GetVisualDescendants().OfType<Border>().Single();
        Assert.Equal(14, thumb.Bounds.Width);
        Assert.True(thumb.Bounds.Height >= 28);
        void CheckGrip(double width, string brush)
        {
            window.UpdateLayout();
            Assert.Equal(contentWidth, presenter.Bounds.Width);
            Assert.Equal(width, grip.Bounds.Width);
            Assert.True(window.TryFindResource(brush, theme, out var resource));
            Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(grip.Background).Color);
        }

        CheckGrip(6, "c-scroll-thumb");
        var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width - 1, thumb.Bounds.Height / 2), window)!.Value;
        window.MouseMove(start);
        CheckGrip(10, "c-accent");
        window.MouseDown(start, MouseButton.Left);
        var end = start + new Point(-60, 110);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        CheckGrip(10, "c-scroll-drag");
        Assert.True(viewer.Offset.Y > 0);
        window.MouseUp(end, MouseButton.Left);
        window.MouseMove(end + new Point(-10, 0));
        CheckGrip(6, "c-scroll-thumb");
        Assert.Equal("Line", editor.SelectedText);
        Assert.False(window.FindControl<Border>("SelectionMenu")!.IsVisible);
        var released = viewer.Offset;
        window.MouseMove(start);
        Assert.Equal(released, viewer.Offset);
        AssertWheelAfterDrag(window, viewer);
        Assert.Equal("Line", editor.SelectedText);
    }

    [AvaloniaFact]
    public async Task TabListAndCleanupKeepThumbInSyncWhenWheelingAfterDrag()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.Height = 460;
        for (var i = 0; i < 24; i++)
            await NoteStore.InsertNoteAsync(window.DesktopGuid, $"Note {i}", "", false, i + 1);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@time", ("@time", DateTime.Now.AddDays(-12)));
        await window.ReloadNotesAsync();
        window.UpdateLayout();
        var list = window.FindControl<ListBox>("NoteList")!;
        var selected = list.SelectedItem;
        Drag(list.GetVisualDescendants().OfType<ScrollViewer>().First());
        Assert.Same(selected, list.SelectedItem);
        window.FindControl<MenuItem>("CleanupMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var panel = window.FindControl<Border>("PanelHost")!;
        ScrollViewer? preview = null;
        await MainWindowTests.WaitForAsync(() => (preview = panel.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(s => s.Classes.Contains("cleanupPreview")))?.Extent.Height > 0, "cleanup preview");
        window.UpdateLayout();
        var bar = Vertical(preview!);
        Assert.Equal(6, panel.Bounds.Width - bar.TranslatePoint(new Point(bar.Bounds.Width, 0), panel)!.Value.X);
        var shell = Assert.IsType<SidePanel>(panel.Child);
        Assert.Same(preview, shell.Scroller);
        Assert.Same(shell.Body, preview!.Content);
        var fields = panel.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("cleanupNumber")).ToArray();
        Assert.Equal(2, fields.Length);
        var positions = fields.Select(t => t.TranslatePoint(default, panel)).ToArray();
        Drag(preview);
        Assert.Equal(positions, fields.Select(t => t.TranslatePoint(default, panel)));
        Assert.True(positions[0]!.Value.Y < preview.TranslatePoint(default, panel)!.Value.Y);
        Assert.True(positions[1]!.Value.Y > preview.TranslatePoint(new Point(0, preview.Bounds.Height), panel)!.Value.Y);

        void Drag(ScrollViewer viewer)
        {
            var scrollbar = Vertical(viewer);
            var rail = scrollbar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Rail");
            var thumb = scrollbar.GetVisualDescendants().OfType<Thumb>().Single();
            Assert.Equal(2, rail.Bounds.Width);
            Assert.Equal(14, thumb.Bounds.Width);
            Assert.Equal(6, thumb.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Grip").Bounds.Width);
            var start = thumb.TranslatePoint(new Point(1, thumb.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(start + new Point(0, 60), RawInputModifiers.LeftMouseButton);
            window.MouseUp(start + new Point(0, 60), MouseButton.Left);
            window.UpdateLayout();
            Assert.True(viewer.Offset.Y > 0);
            AssertWheelAfterDrag(window, viewer);
        }
    }

    [AvaloniaFact]
    public async Task UnwrappedEditorSupportsHorizontalDragAndTrackPaging()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.SetEditorWrap(false);
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = string.Join('\n', Enumerable.Repeat(new string('w', 500), 300));
        window.UpdateLayout();
        var viewer = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
        var horizontal = viewer.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Horizontal);
        var thumb = horizontal.GetVisualDescendants().OfType<Thumb>().Single();
        Assert.Equal(14, thumb.Bounds.Height);
        var grip = thumb.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Grip");
        Assert.Equal(6, grip.Bounds.Height);
        var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, 1), window)!.Value;
        window.MouseMove(start);
        window.UpdateLayout();
        Assert.Equal(10, grip.Bounds.Height);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Point(60, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(start + new Point(60, 0), MouseButton.Left);
        window.UpdateLayout();
        Assert.True(viewer.Offset.X > 0);
        Assert.Equal(0, viewer.Offset.Y);
        var afterDrag = viewer.Offset.X;
        Page(horizontal, new Point(horizontal.Bounds.Width - 10, 7));
        Assert.True(viewer.Offset.X > afterDrag);
        Assert.Equal(viewer.Offset.X, horizontal.Value, 3);
        Assert.Equal(0, viewer.Offset.Y);
        var vertical = Vertical(viewer);
        Page(vertical, new Point(7, vertical.Bounds.Height - 10));
        Assert.True(viewer.Offset.Y > 0);

        void Page(ScrollBar bar, Point position)
        {
            var point = bar.TranslatePoint(position, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            window.UpdateLayout();
        }
    }

    private static void AssertWheelAfterDrag(Window window, ScrollViewer viewer)
    {
        var bar = Vertical(viewer);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var track = bar.GetVisualDescendants().OfType<Track>().Single();
        // Wheel over the content, then reverse direction over the grip itself.
        Wheel(viewer, new Point(45, viewer.Bounds.Height / 2), 1);
        Wheel(thumb, new Point(7, thumb.Bounds.Height / 2), -1);

        void Wheel(Control target, Point position, int delta)
        {
            var point = target.TranslatePoint(position, window)!.Value;
            window.MouseMove(point);
            window.UpdateLayout();
            var before = viewer.Offset.Y;
            var top = thumb.TranslatePoint(default, bar)!.Value.Y;
            window.MouseWheel(point, new Vector(0, delta));
            window.UpdateLayout();
            Assert.Equal(-delta, Math.Sign(viewer.Offset.Y - before));
            Assert.Equal(viewer.Offset.Y, bar.Value, 3);
            Assert.Equal(bar.Value, track.Value, 3);
            Assert.Equal(-delta, Math.Sign(thumb.TranslatePoint(default, bar)!.Value.Y - top));
        }
    }

    private static ScrollBar Vertical(ScrollViewer viewer) =>
        viewer.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Vertical);
}
