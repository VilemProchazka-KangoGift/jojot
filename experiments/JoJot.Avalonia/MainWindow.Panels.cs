using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using JoJot.Resources;
using JoJot.Services;
using JoJot.ViewModels;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private enum PanelKind { Preferences, Cleanup, Recovery, Help }

    private PanelKind? _currentPanel;
    private SidePanel? _sidePanel;
    private StackPanel? PanelBody => _sidePanel?.Body;
    private FontSizeControl? _fontSizeControl;
    private HotkeyRecorder? _hotkeyRecorder;
    private bool _recoveryBusy;

    internal static Func<IReadOnlyCollection<string>>? OrphanSessionGuids { get; set; }
    internal static Action<string>? OrphanSessionResolved { get; set; }
    internal static Func<Task>? ExitFromMenuAsync { get; set; }
    internal static HotkeySession Shortcuts { get; set; } = new(() => ShortcutBinding.Default.Display);

    private async Task InitializePanelsAsync()
    {
        PanelLanguage.Apply(await PreferenceStore.GetPreferenceAsync("language"));
        Editor.FontSize = MainWindowViewModel.ParseFontSize(await PreferenceStore.GetPreferenceAsync("font_size"));
        SetEditorWrap(true);
        SetAutosaveInterval(500);
        ApplyTheme(await PreferenceStore.GetPreferenceAsync("theme"));
    }

    private async Task ChangeEditorFontAsync(int delta)
    {
        var size = MainWindowViewModel.ClampFontSize((int)Editor.FontSize, delta);
        Editor.FontSize = size;
        _fontSizeControl?.SetSize(size);
        await RunPanelActionAsync(async () =>
        {
            await PreferenceStore.SetPreferenceAsync("font_size", size.ToString(CultureInfo.InvariantCulture));
            ShowInfoToast($"{MainWindowViewModel.FontSizePercent(size)}%");
        });
    }

    private IEnumerable<MainWindow> PanelWindows() =>
        ((Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .OfType<MainWindow>() ?? []).Append(this).Distinct();

    private async Task ExitUsingMenuAsync()
    {
        if (ExitFromMenuAsync is { } exit)
        {
            await exit();
            return;
        }

        foreach (var window in PanelWindows().ToArray())
            window.Close();
    }

    private bool DismissSidePanel()
    {
        if (_currentPanel is null)
            return false;

        if (_currentPanel == PanelKind.Help)
            RemoveHandler(PointerPressedEvent, OnHelpOutsidePressed);
        _currentPanel = null;
        _sidePanel = null;
        _fontSizeControl = null;
        _hotkeyRecorder = null;
        HelpScrim.IsVisible = false;
        PanelHost.Classes.Remove("helpCard");
        PanelHost.Child = null;
        PanelHost.IsVisible = false;
        PanelHost.HorizontalAlignment = HorizontalAlignment.Right;
        PanelHost.VerticalAlignment = VerticalAlignment.Stretch;
        PanelHost.MaxHeight = double.PositiveInfinity;
        Editor.Focus();
        return true;
    }

    private SidePanel? TogglePanel(PanelKind panel, string title)
    {
        if (!_ready || _busy || _closing)
            return null;
        if (_currentPanel == panel)
        {
            DismissSidePanel();
            return null;
        }

        DismissSidePanel();
        if (FindHost.IsVisible)
            HideFindPanel();
        _currentPanel = panel;
        var close = PanelCloseButton(() => DismissSidePanel());
        AutomationProperties.SetName(close, Strings.Common_Cancel);
        _sidePanel = new SidePanel(title, close, inset: panel == PanelKind.Help ? 24 : 16,
            spacing: panel is PanelKind.Help or PanelKind.Preferences ? 0 : 8);
        PanelHost.Width = panel switch { PanelKind.Help => 348, PanelKind.Preferences => 300, _ => 320 };
        PanelHost.MaxWidth = Bounds.Width;
        PanelHost.Child = _sidePanel;
        PanelHost.IsVisible = true;
        close.Focus();
        return _sidePanel;
    }

    private static Button PanelCloseButton(Action click)
    {
        var button = new Button { Content = new PathIcon(), Classes = { "iconButton", "panelClose" } };
        button.Click += (_, _) => click();
        return button;
    }

    private static Button PanelButton(string label, Action click)
    {
        var button = new Button { Content = label, Classes = { "panelButton" } };
        button.Click += (_, _) => click();
        return button;
    }

    private Button PanelAsyncButton(string label, Func<Task> click)
    {
        var button = new Button { Content = label, Classes = { "panelButton" } };
        button.Click += async (_, _) => await RunPanelActionAsync(click);
        return button;
    }

    private async Task RunPanelActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { ReportError(ex); }
    }

    private static StackPanel PanelRow(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var child in children)
            row.Children.Add(child);
        return row;
    }

    private static TextBlock PanelText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock PanelSection(string text) => new()
    {
        Text = text, Classes = { "panelSection" }, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 8),
    };

    private void ShowPreferences() => _ = RunPanelActionAsync(ShowPreferencesAsync);

    private async Task ShowPreferencesAsync()
    {
        var body = TogglePanel(PanelKind.Preferences, Strings.Pref_Header)?.Body;
        if (body is null)
            return;

        var themePreference = await PreferenceStore.GetPreferenceAsync("theme");
        var startupPreference = await PreferenceStore.GetPreferenceAsync(StartupNotePreference);
        if (!ReferenceEquals(body, PanelBody))
            return;

        body.Children.Add(PanelSection(Strings.Pref_SectionLanguage));
        body.Children.Add(new SegmentedChoice([("en", "English"), ("cs", "Česky")],
            PanelLanguage.Current, ChangePanelLanguageAsync, ReportError, disableSelected: true));

        body.Children.Add(PanelSection(Strings.Pref_SectionAppearance));
        body.Children.Add(PreferenceLabel(Strings.Pref_Theme));
        body.Children.Add(new SegmentedChoice(
            [("light", Strings.Pref_ThemeLight), ("system", Strings.Pref_ThemeSystem), ("dark", Strings.Pref_ThemeDark)],
            themePreference is "light" or "dark" ? themePreference : "system", async choice =>
            {
                await PreferenceStore.SetPreferenceAsync("theme", choice);
                foreach (var window in PanelWindows())
                    window.ApplyTheme(choice);
            }, ReportError));

        _fontSizeControl = new FontSizeControl((int)Editor.FontSize, ChangeEditorFontAsync, Resources);
        body.Children.Add(_fontSizeControl);

        body.Children.Add(PanelSection(Strings.Pref_SectionStartup));
        body.Children.Add(new SegmentedChoice([("last", Strings.Pref_LastNote), ("new", Strings.Pref_NewNote)],
            startupPreference == "new" ? "new" : "last",
            value => PreferenceStore.SetPreferenceAsync(StartupNotePreference, value), ReportError));

        body.Children.Add(PanelSection(Strings.Pref_SectionShortcuts));
        body.Children.Add(PreferenceLabel(Strings.Pref_GlobalHotkey));
        _hotkeyRecorder = new HotkeyRecorder(Shortcuts, RunPanelActionAsync, () => ShowInfoToast(Strings.Toast_HotkeyInUse));
        body.Children.Add(_hotkeyRecorder);
        body.Children.Add(PreferenceHint(Shortcuts.Available ? Strings.Pref_HotkeyHint : Strings.Pref_HotkeyUnavailable));
        var shortcuts = PanelButton(Strings.Help_Title, ShowHelp);
        shortcuts.Margin = new Thickness(0, 0, 0, 16);
        body.Children.Add(shortcuts);

        body.Children.Add(PanelSection(Strings.Pref_SectionAbout));
        var version = PreferenceHint(string.Format(Strings.Pref_Version, typeof(MainWindow).Assembly.GetName().Version?.ToString(3)));
        version.Margin = default;
        var details = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Spacing = 3,
            Children = { new TextBlock { Text = "JoJot", FontSize = 16, FontWeight = FontWeight.SemiBold }, version },
        };
        Grid.SetColumn(details, 1);
        body.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12,
            Children = { new Image { Classes = { "aboutLogo" } }, details },
        });
    }

    private static TextBlock PreferenceLabel(string label) =>
        new() { Text = label, Margin = new Thickness(0, 0, 0, 6) };

    private static TextBlock PreferenceHint(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "panelHint" },
            Margin = new Thickness(0, 4, 0, 16) };

    private async Task ChangePanelLanguageAsync(string preference)
    {
        if (PanelLanguage.Current == preference)
            return;

        await PreferenceStore.SetPreferenceAsync("language", preference);
        await ApplyPanelLanguageAsync(preference);
    }

    private async Task ApplyPanelLanguageAsync(string preference)
    {
        PanelLanguage.Apply(preference);
        foreach (var window in PanelWindows().ToArray())
            await window.RefreshLanguageAsync();
    }

    internal void ShowGlobalHotkeyConflict() =>
        ShowInfoToast(string.Format(Strings.Toast_HotkeyConflict, Shortcuts.Current.Label));
}
