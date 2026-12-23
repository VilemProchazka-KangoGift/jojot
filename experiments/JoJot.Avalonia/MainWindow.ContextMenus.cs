using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private Control MenuIcon(CommandInfo command)
    {
        var geometry = (Geometry)Resources[command.Glyph!]!;
        if (command.Filled)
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
        var undo = ContextCommand(AppCommands.Undo, () => MoveHistory(false));
        var redo = ContextCommand(AppCommands.Redo, () => MoveHistory(true));
        var cut = ContextCommand(AppCommands.Cut, Editor.Cut);
        var copy = ContextCommand(AppCommands.Copy, CopyNoteAsync);
        var paste = ContextCommand(AppCommands.Paste, Editor.Paste);
        var all = ContextCommand(AppCommands.SelectAll, Editor.SelectAll);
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

    private void ConfigureMenuItem(MenuItem item, CommandInfo command)
    {
        item.Header = command.Label;
        item.Icon = command.Glyph is null ? null : MenuIcon(command);
        item.InputGesture = command.Gesture is null ? null : KeyGesture.Parse(command.Gesture);
    }

    private MenuItem ContextCommand(CommandInfo command, Action action) =>
        ContextCommand(command, () =>
        {
            action();
            return Task.CompletedTask;
        });

    private MenuItem ContextCommand(CommandInfo command, Func<Task> action, bool enabled = true)
    {
        var item = new MenuItem { IsEnabled = enabled };
        ConfigureMenuItem(item, command);
        item.Click += async (_, _) => await action();
        return item;
    }
}
