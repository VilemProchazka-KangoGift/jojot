using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private void InitializeSelectionMenu()
    {
        // Find also sets the selection. Only a completed editor gesture can open the menu.
        Editor.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual source &&
                source.FindAncestorOfType<ScrollBar>(includeSelf: true) is null)
                ShowSelectionMenu();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if ((e.Key == Key.A && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) ||
                (e.KeyModifiers.HasFlag(KeyModifiers.Shift) &&
                 e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
                ShowSelectionMenu();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (SelectionMenu.IsVisible && e.Source is Visual source && source != SelectionMenu &&
                !SelectionMenu.IsVisualAncestorOf(source))
                SelectionMenu.IsVisible = false;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, _) => SelectionMenu.IsVisible = false, RoutingStrategies.Tunnel);
        Editor.PropertyChanged += (_, e) =>
        {
            if (SelectionMenu.IsVisible && (e.Property == TextBox.SelectionStartProperty ||
                e.Property == TextBox.SelectionEndProperty || e.Property == TextBox.TextProperty))
                SelectionMenu.IsVisible = false;
        };
        Editor.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => SelectionMenu.IsVisible = false);
        Editor.SizeChanged += (_, _) => SelectionMenu.IsVisible = false;
        Editor.LostFocus += (_, _) => SelectionMenu.IsVisible = false;
        Deactivated += (_, _) => SelectionMenu.IsVisible = false;
    }

    private void ShowSelectionMenu()
    {
        if (!Editor.IsFocused || !Editor.IsEffectivelyEnabled || Editor.SelectionStart == Editor.SelectionEnd ||
            FindHost.IsVisible || PanelHost.IsVisible || Editor.ContextMenu?.IsOpen == true ||
            Editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter ||
            presenter.TranslatePoint(default, SelectionLayer) is not { } origin ||
            Editor.TranslatePoint(default, SelectionLayer) is not { } editorOrigin)
            return;

        // Measure only the two endpoints, even when selecting a large note.
        var start = Math.Min(Editor.SelectionStart, Editor.SelectionEnd);
        var end = Math.Max(Editor.SelectionStart, Editor.SelectionEnd);
        var first = presenter.TextLayout.HitTestTextPosition(start);
        var last = presenter.TextLayout.HitTestTextPosition(end - 1);
        var viewport = new Rect(editorOrigin, Editor.Bounds.Size);
        if (origin.Y + first.Top >= viewport.Bottom || origin.Y + last.Bottom <= viewport.Top)
            return;

        SelectionCut.IsEnabled = !Editor.IsReadOnly;
        SelectionMenu.IsVisible = true;
        SelectionMenu.Measure(Size.Infinity);
        var size = SelectionMenu.DesiredSize;
        const double gap = 4;
        var x = Math.Clamp(origin.X + first.Left, gap, Math.Max(gap, viewport.Width - size.Width - gap));
        var y = origin.Y + first.Top - size.Height - gap;
        if (y < viewport.Top)
        {
            // First line: flip below. A viewport-filling selection can use the toolbar above the editor.
            var below = origin.Y + last.Bottom + gap;
            y = below + size.Height <= viewport.Bottom ? below : viewport.Top - size.Height - gap;
        }
        Canvas.SetLeft(SelectionMenu, x);
        Canvas.SetTop(SelectionMenu, y);
    }

    private void OnSelectionAction(object? sender, RoutedEventArgs e)
    {
        SelectionMenu.IsVisible = false;
        if (Editor.SelectionStart == Editor.SelectionEnd || FindHost.IsVisible)
            return;
        if (sender == SelectionCopy)
            Editor.Copy();
        else if (!Editor.IsReadOnly)
            Editor.Cut();
    }
}
