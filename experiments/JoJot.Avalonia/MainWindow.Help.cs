using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using JoJot.Resources;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private void ShowHelp()
    {
        var body = TogglePanel(PanelKind.Help, Strings.Help_Title)?.Body;
        if (body is null)
            return;

        PanelHost.HorizontalAlignment = HorizontalAlignment.Center;
        PanelHost.VerticalAlignment = VerticalAlignment.Center;
        PanelHost.MaxHeight = Math.Min(600, Bounds.Height);
        PanelHost.Classes.Add("helpCard");
        HelpScrim.IsVisible = true;
        body.Children.Add(PreferenceHint(Strings.Help_DismissHint));
        AddHandler(PointerPressedEvent, OnHelpOutsidePressed, RoutingStrategies.Tunnel);

        void AddSection(string title, params (string Keys, string Description)[] shortcuts)
        {
            body.Children.Add(PanelSection(title));
            foreach (var (keys, description) in shortcuts)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*"), Margin = new Thickness(0, 2) };
                var keyText = PanelText(keys);
                keyText.Classes.Add("shortcutKey");
                keyText.FontSize = 12;
                var descriptionText = PanelText(description);
                descriptionText.FontSize = 12;
                Grid.SetColumn(descriptionText, 1);
                row.Children.Add(keyText);
                row.Children.Add(descriptionText);
                body.Children.Add(row);
            }
        }

        AddSection(Strings.Help_SectionTabs,
            AppCommands.NewTab.HelpEntry, AppCommands.Delete.HelpEntry,
            ("Ctrl+Tab", Strings.Help_NextTab), ("Ctrl+Shift+Tab", Strings.Help_PreviousTab),
            AppCommands.Rename.HelpEntry, AppCommands.Pin.HelpEntry, AppCommands.CloneTab.HelpEntry);
        AddSection(Strings.Help_SectionEditor,
            AppCommands.Undo.HelpEntry, AppCommands.Redo.HelpEntry, ("Ctrl+Shift+Z", Strings.Help_RedoAlt),
            AppCommands.Copy.HelpEntry, AppCommands.Paste.HelpEntry, AppCommands.Cut.HelpEntry,
            AppCommands.SelectAll.HelpEntry, AppCommands.OpenFiles.HelpEntry,
            AppCommands.Save.HelpEntry, AppCommands.SaveAs.HelpEntry, AppCommands.Find.HelpEntry);
        AddSection(Strings.Help_SectionView,
            ("Ctrl+=", Strings.Help_FontIncrease), ("Ctrl+-", Strings.Help_FontDecrease),
            ("Ctrl+0", Strings.Help_FontReset), ("Ctrl+Scroll", Strings.Help_Zoom));
        AddSection(Strings.Help_SectionGlobal,
            (Shortcuts.Current.Label, Strings.Help_FocusMinimize),
            ("Ctrl+Shift+/", Strings.Help_ShowHelp));
    }

    private void OnHelpOutsidePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual source && source != PanelHost && !PanelHost.IsVisualAncestorOf(source))
        {
            DismissSidePanel();
            e.Handled = true;
        }
    }
}
