using JoJot.Resources;

namespace JoJot.AvaloniaExperiment;

// Share presentation only. The caller chooses the target (selection, active note or clicked tab).
internal readonly record struct CommandInfo(string Label, string? Gesture = null, string? Glyph = null,
    bool Filled = false, string? Description = null)
{
    internal string Tooltip => Gesture is null ? Label : $"{Label} ({Gesture})";
    internal (string Gesture, string Description) HelpEntry =>
        (Gesture ?? throw new InvalidOperationException("Missing shortcut for " + Label), Description ?? Label);
}

internal static class AppCommands
{
    // Resolve resources on demand so an open window can change languages.
    internal static CommandInfo NewTab => new(Strings.Help_NewTab, "Ctrl+T");
    internal static CommandInfo Rename => new(Strings.Ctx_Rename, "F2", "RenameGlyph", Description: Strings.Help_RenameTab);
    internal static CommandInfo Pin => new(Strings.Ctx_Pin, "Ctrl+P", "PinGlyph",
        Description: Strings.Help_PinUnpin);
    internal static CommandInfo Unpin => Pin with { Label = Strings.Ctx_Unpin, Glyph = "UnpinGlyph" };
    internal static CommandInfo UnpinOthers => new(Strings.Ctx_UnpinOthers, Glyph: Unpin.Glyph);
    internal static CommandInfo CloneTab => new(Strings.Ctx_Clone, "Ctrl+K", "CloneGlyph",
        Description: Strings.Help_CloneTab);
    internal static CommandInfo Delete => new(Strings.Ctx_Delete, "Ctrl+W", "DeleteGlyph", Filled: true,
        Description: Strings.Help_DeleteTab);
    internal static CommandInfo DeleteBelow => new(Strings.Ctx_DeleteAllBelow, Glyph: "DeleteBelowGlyph");
    internal static CommandInfo Undo => new(Strings.Help_Undo, "Ctrl+Z", "UndoGlyph", Filled: true);
    internal static CommandInfo Redo => new(Strings.Help_Redo, "Ctrl+Y", "RedoGlyph", Filled: true);
    internal static CommandInfo Copy => new(Strings.Ctx_Copy, "Ctrl+C", "CopyGlyph", Filled: true,
        Description: Strings.Help_Copy);
    internal static CommandInfo Cut => new(Strings.Help_Cut, "Ctrl+X", "CutGlyph", Filled: true);
    internal static CommandInfo Paste => new(Strings.Help_Paste, "Ctrl+V", "PasteGlyph", Filled: true);
    internal static CommandInfo SelectAll => new(Strings.Help_SelectAll, "Ctrl+A", "SelectAllGlyph");
    internal static CommandInfo Save => new(Strings.Ctx_Save, "Ctrl+S", "SaveGlyph", Filled: true,
        Description: Strings.Help_Save);
    internal static CommandInfo SaveAs => new(Strings.Ctx_SaveAs, "Ctrl+Shift+S", "SaveAsGlyph", Filled: true,
        Description: Strings.Help_SaveAs);
    internal static CommandInfo Find => new(Strings.Find_Header, "Ctrl+F", "FindGlyph", Filled: true,
        Description: Strings.Help_Find);
    internal static CommandInfo OpenFiles => new(Strings.Menu_OpenFiles, "Ctrl+O", "OpenFolderGlyph");
}
