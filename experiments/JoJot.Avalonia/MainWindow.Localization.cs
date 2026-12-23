using Avalonia.Automation;
using Avalonia.Controls;
using JoJot.Resources;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private void LocalizeCoreControls()
    {
        AutomationProperties.SetName(HamburgerButton, Strings.Tooltip_Menu);
        ConfigureMenuItem(RecoveryMenuItem, new(Strings.Menu_Recover, Glyph: "RecoverGlyph"));
        ConfigureMenuItem(CleanupMenuItem, new(Strings.Menu_Cleanup, Glyph: "CleanupGlyph"));
        ConfigureMenuItem(OpenFilesMenuItem, AppCommands.OpenFiles);
        ConfigureMenuItem(PreferencesMenuItem, new(Strings.Menu_Preferences, Glyph: "PreferencesGlyph"));
        ConfigureMenuItem(ExitMenuItem, new(Strings.Menu_Exit, Glyph: "ExitGlyph"));
        UpdateOrphanBadge();

        SearchBox.PlaceholderText = Strings.Search_Placeholder;
        AutomationProperties.SetName(SearchBox, Strings.Search_Placeholder);
        AutomationProperties.SetName(NoteList, Strings.Accessibility_Notes);
        AutomationProperties.SetName(Editor, Strings.Accessibility_Editor);
        Editor.ContextFlyout = null;
        Editor.ContextMenu = BuildEditorContextMenu();
        SelectionCopyLabel.Text = AppCommands.Copy.Label;
        SelectionCutLabel.Text = AppCommands.Cut.Label;
        AutomationProperties.SetName(SelectionCopy, SelectionCopyLabel.Text);
        AutomationProperties.SetName(SelectionCut, SelectionCutLabel.Text);
        UndoToastButton.Content = Strings.Common_Undo;
        AutomationProperties.SetName(DismissToastButton, Strings.Accessibility_DismissNotification);
        DropHeading.Text = Strings.Drop_FileHere;
        DropHint.Text = Strings.Drop_Hint;

        LabelToolbarButton(AddButton, AppCommands.NewTab, Strings.Date_NewNote);
        LabelToolbarButton(CloneButton, AppCommands.CloneTab);
        LabelToolbarButton(CopyButton, AppCommands.Copy, Strings.Help_Copy);
        LabelToolbarButton(PasteButton, AppCommands.Paste);
        LabelToolbarButton(SaveButton, AppCommands.Save);
        LabelToolbarButton(SaveAsButton, AppCommands.SaveAs);
        LabelToolbarButton(FindButton, AppCommands.Find);
        LabelToolbarButton(DeleteButton, AppCommands.Delete);
        LabelToolbarButton(UndoButton, AppCommands.Undo);
        LabelToolbarButton(RedoButton, AppCommands.Redo);
    }

    private async Task RefreshLanguageAsync()
    {
        LocalizeCoreControls();
        foreach (var note in _notes)
            note.RefreshLocalizedLabels();
        UpdateEditorTitle();
        UpdateToolbarState();
        RefreshNoteList();

        RefreshFindLanguage();
        var panel = _currentPanel;
        if (panel is null || !_ready || _busy || _closing || _hotkeyRecorder?.IsRecording == true)
            return;

        DismissSidePanel();
        switch (panel)
        {
            case PanelKind.Preferences: await ShowPreferencesAsync(); break;
            case PanelKind.Cleanup: await ShowCleanupAsync(); break;
            case PanelKind.Recovery: ShowRecovery(); break;
            case PanelKind.Help: ShowHelp(); break;
        }
    }

    private static void LabelToolbarButton(Button button, CommandInfo command, string? accessibleName = null)
    {
        AutomationProperties.SetName(button, accessibleName ?? command.Label);
        ToolTip.SetTip(button, command.Tooltip);
    }
}
