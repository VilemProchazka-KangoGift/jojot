using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using JoJot.Resources;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private Control MenuIcon(string key)
    {
        var geometry = (Geometry)Resources[key]!;
        // Match the toolbar's filled silhouettes and single-stroke outlines.
        if (key is "UndoGlyph" or "RedoGlyph" or "CopyGlyph" or "PasteGlyph" or "SaveGlyph" or "SaveAsGlyph" or "DeleteGlyph")
            return new PathIcon { Data = geometry, Width = 15, Height = 15, Classes = { "menuFill" } };

        return new global::Avalonia.Controls.Shapes.Path
        {
            Data = geometry, Width = 16, Height = 16, StrokeThickness = 1.35,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Classes = { "menuOutline" },
        };
    }

    private ContextMenu BuildEditorContextMenu()
    {
        var menu = new ContextMenu();
        var undo = ContextCommand(Strings.Help_Undo, "Ctrl+Z", "UndoGlyph", () => MoveHistory(false));
        var redo = ContextCommand(Strings.Help_Redo, "Ctrl+Y", "RedoGlyph", () => MoveHistory(true));
        var cut = ContextCommand(Strings.Help_Cut, "Ctrl+X", "CutGlyph", Editor.Cut);
        var copy = ContextCommand(CoreLabel("Copy", "Kopírovat"), "Ctrl+C", "CopyGlyph", CopyNoteAsync);
        var paste = ContextCommand(Strings.Help_Paste, "Ctrl+V", "PasteGlyph", Editor.Paste);
        var all = ContextCommand(Strings.Help_SelectAll, "Ctrl+A", "SelectAllGlyph", Editor.SelectAll);
        menu.Items.Add(undo);
        menu.Items.Add(redo);
        menu.Items.Add(new Separator());
        menu.Items.Add(cut);
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        menu.Items.Add(new Separator());
        menu.Items.Add(all);
        menu.Opened += (_, _) =>
        {
            undo.IsEnabled = UndoButton.IsEnabled;
            redo.IsEnabled = RedoButton.IsEnabled;
            cut.IsEnabled = !Editor.IsReadOnly && Editor.SelectionStart != Editor.SelectionEnd;
            copy.IsEnabled = all.IsEnabled = !string.IsNullOrEmpty(Editor.Text);
            paste.IsEnabled = !Editor.IsReadOnly;
        };
        return menu;
    }

    private MenuItem ContextCommand(string header, string? gesture, string glyph, Action action) =>
        ContextCommand(header, gesture, glyph, () =>
        {
            action();
            return Task.CompletedTask;
        });

    private MenuItem ContextCommand(string header, string? gesture, string? glyph, Func<Task> action, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled, Icon = glyph is null ? null : MenuIcon(glyph) };
        if (gesture is not null)
            item.InputGesture = KeyGesture.Parse(gesture);
        item.Click += async (_, _) => await action();
        return item;
    }
}
