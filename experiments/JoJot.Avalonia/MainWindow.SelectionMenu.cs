using Avalonia;
using Avalonia.Controls;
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
            if (e.InitialPressMouseButton == MouseButton.Left && e.Source is Visual && !EditorSurface.IsScrollBarEvent(e.Source))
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
        var (start, length) = _editorSurface.Selection;
        if (!Editor.IsFocused || !Editor.IsEffectivelyEnabled || length == 0 ||
            HelpScrim.IsVisible || Editor.ContextMenu?.IsOpen == true ||
            _editorSurface.LayoutRelativeTo(SelectionLayer) is not { } geometry ||
            Editor.TranslatePoint(default, SelectionLayer) is not { } editorOrigin)
            return;

        // Measure only the two endpoints, even when selecting a large note.
        var (layout, origin) = geometry;
        var first = layout.HitTestTextPosition(start);
        var last = layout.HitTestTextPosition(start + length - 1);
        var viewport = new Rect(editorOrigin, Editor.Bounds.Size);
        // Side panels overlay the editor. Find already occupies its own grid column.
        var right = PanelHost.IsVisible && PanelHost.TranslatePoint(default, SelectionLayer) is { } panel
            ? Math.Min(viewport.Right, panel.X) : viewport.Right;
        if (right <= viewport.Left || origin.Y + first.Top >= viewport.Bottom || origin.Y + last.Bottom <= viewport.Top)
            return;

        SelectionCut.IsEnabled = !Editor.IsReadOnly;
        SelectionMenu.IsVisible = true;
        SelectionMenu.Measure(Size.Infinity);
        var size = SelectionMenu.DesiredSize;
        const double gap = 4;
        // Allow the menu to extend over the tab list only when the exposed editor is narrower than the menu.
        var x = Math.Min(Math.Max(viewport.Left + gap, origin.X + first.Left), right - size.Width - gap);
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
        if (Editor.SelectionStart == Editor.SelectionEnd || HelpScrim.IsVisible)
            return;
        if (sender == SelectionCopy)
            Editor.Copy();
        else if (!Editor.IsReadOnly)
            Editor.Cut();
    }
}
