using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        var panel = TogglePanel(PanelKind.Help, Strings.Help_Title);
        if (panel is null)
            return;

        PanelHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        PanelHost.VerticalAlignment = VerticalAlignment.Center;
        PanelHost.Classes.Add("helpCard");
        HelpScrim.IsVisible = true;
        AddHandler(PointerPressedEvent, OnHelpOutsidePressed, RoutingStrategies.Tunnel);

        var hint = PreferenceHint(Strings.Help_DismissHint);
        hint.Margin = new Thickness(0, 10, 0, 0);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        panel.SetFixedSections(new Border { Classes = { "panelRule" } }, hint);

        var left = new StackPanel { Spacing = 16 };
        var right = new StackPanel { Spacing = 16 };
        var columns = new UniformGrid
        {
            Columns = 2, ColumnSpacing = 32, RowSpacing = 16, Children = { left, right },
        };
        panel.Body.Children.Add(columns);
        panel.Body.SizeChanged += (_, e) => columns.Columns = e.NewSize.Width >= 640 ? 2 : 1;

        static void AddSection(StackPanel column, string title, params (string Keys, string Description)[] shortcuts)
        {
            var section = new StackPanel { Spacing = 5 };
            column.Children.Add(section);
            var heading = PanelSection(title);
            heading.Margin = new Thickness(0, 0, 0, 3);
            section.Children.Add(heading);
            foreach (var (keys, description) in shortcuts)
            {
                var action = PanelText(description);
                action.VerticalAlignment = VerticalAlignment.Center;
                var key = PanelText(keys);
                key.Classes.Add("shortcutKey");
                var badge = new Border { Classes = { "hotkeyBadge", "shortcutBadge" }, Child = key };
                Grid.SetColumn(badge, 1);
                section.Children.Add(new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10,
                    Children = { action, badge },
                });
            }
        }

        AddSection(left, Strings.Help_SectionTabs,
            AppCommands.NewTab.HelpEntry, AppCommands.Delete.HelpEntry,
            ("Ctrl+Tab", Strings.Help_NextTab), ("Ctrl+Shift+Tab", Strings.Help_PreviousTab),
            AppCommands.Rename.HelpEntry, AppCommands.Pin.HelpEntry, AppCommands.CloneTab.HelpEntry,
            AppCommands.OpenFiles.HelpEntry);
        AddSection(right, Strings.Help_SectionEditor,
            AppCommands.Undo.HelpEntry, AppCommands.Redo.HelpEntry, ("Ctrl+Shift+Z", Strings.Help_RedoAlt),
            AppCommands.Copy.HelpEntry, AppCommands.Paste.HelpEntry, AppCommands.Cut.HelpEntry,
            AppCommands.SelectAll.HelpEntry,
            AppCommands.Save.HelpEntry, AppCommands.SaveAs.HelpEntry, AppCommands.Find.HelpEntry);
        AddSection(left, Strings.Help_SectionView,
            ("Ctrl+=", Strings.Help_FontIncrease), ("Ctrl+-", Strings.Help_FontDecrease),
            ("Ctrl+0", Strings.Help_FontReset), ("Ctrl+Scroll", Strings.Help_Zoom));
        AddSection(right, Strings.Help_SectionGlobal,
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
