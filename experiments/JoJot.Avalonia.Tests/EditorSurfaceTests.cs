using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class EditorSurfaceTests
{
    [AvaloniaFact]
    public async Task ReapplyingTemplateReplacesBothPartsAndSelectionUsesTheNewPresenter()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var surface = new EditorSurface(editor);
        var originalPresenter = Assert.IsType<TextPresenter>(surface.Presenter);
        var originalScroll = Assert.IsType<ScrollViewer>(surface.Scroll);
        var template = editor.Template;
        editor.Template = null;
        editor.ApplyTemplate();
        editor.Template = template;
        editor.Text = "New template";
        editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = 0;
        editor.Focus();
        window.UpdateLayout();

        var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
        var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().Single();
        Assert.NotSame(originalPresenter, presenter);
        Assert.NotSame(originalScroll, scroll);
        Assert.Same(presenter, surface.Presenter);
        Assert.Same(scroll, surface.Scroll);
        window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        window.KeyRelease(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
        window.UpdateLayout();
        Assert.Equal("N", editor.SelectedText);
        Assert.True(window.FindControl<Border>("SelectionMenu")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task GeometryTracksReverseSelectionZoomAndScrollWithoutReplacingTheTemplate()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var surface = new EditorSurface(editor);
        editor.Text = string.Join('\n', Enumerable.Repeat("Long text", 200));
        editor.SelectionStart = 8;
        editor.SelectionEnd = 1;
        window.UpdateLayout();
        Assert.Equal((1, 7), surface.Selection);
        var before = surface.LayoutRelativeTo(window)!.Value;
        editor.FontSize += 3;
        window.UpdateLayout();
        var zoomed = surface.LayoutRelativeTo(window)!.Value;
        Assert.NotSame(before.Layout, zoomed.Layout);
        var presenter = Assert.IsType<TextPresenter>(surface.Presenter);
        Assert.Same(presenter.TextLayout, zoomed.Layout);
        var scroll = surface.Scroll!;
        scroll.Offset = new Vector(0, 100);
        window.UpdateLayout();
        var scrolled = surface.LayoutRelativeTo(window)!.Value;
        Assert.True(scrolled.Origin.Y < zoomed.Origin.Y);
        Assert.Equal(presenter.TranslatePoint(default, window)!.Value, scrolled.Origin);
    }
}
