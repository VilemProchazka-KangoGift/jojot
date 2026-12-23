using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;
using Avalonia.VisualTree;
using JoJot.Resources;
using JoJot.Services;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class FindContrastTests
{
    [AvaloniaFact]
    public void ApplicationUsesFluent2()
    {
        Assert.Single(Application.Current!.Styles.OfType<Fluent2Theme>());
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreferencesKeepSegmentAndCloseButtonColorsWhenHovered(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.FindControl<MenuItem>("PreferencesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var panel = window.FindControl<Border>("PanelHost")!;
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<SegmentedChoice>().Any(), "language selector");
        window.UpdateLayout();

        var buttons = panel.GetVisualDescendants().OfType<Button>().ToArray();
        var language = buttons.Single(b => Equals(b.Content, "English"));
        var close = buttons.Single(b => b.Classes.Contains("panelClose"));
        var selected = buttons.Single(b => Equals(b.Content, Strings.Pref_ThemeSystem));
        var other = buttons.Single(b => Equals(b.Content, Strings.Pref_ThemeDark));
        Assert.False(language.IsEffectivelyEnabled);
        Assert.Equal(1, language.Opacity);
        Assert.Equal(new Thickness(1), language.BorderThickness);
        Assert.True(selected.IsEffectivelyEnabled);
        Assert.True(other.IsEffectivelyEnabled);
        foreach (var button in new[] { language, selected, other, close })
        {
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var active = button.Classes.Contains("active");
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            if (button.IsEffectivelyEnabled) Assert.True(button.IsPointerOver);
            Assert.Equal(Resource(active ? "c-accent" : "c-hover-bg"), Brush(presenter.Background));
            Assert.Equal(Resource(active ? "c-on-accent" : "c-toolbar-icon-hover"), Brush(presenter.Foreground));
            if (button == close)
            {
                var icon = Assert.IsType<PathIcon>(button.Content);
                var center = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), button)!.Value;
                Assert.InRange(Math.Abs(center.X - button.Bounds.Width / 2), 0, 0.5);
                Assert.InRange(Math.Abs(center.Y - button.Bounds.Height / 2), 0, 0.5);
            }
            if (!button.IsEffectivelyEnabled) continue;
            window.MouseDown(point, MouseButton.Left);
            Assert.Equal(Resource(active ? "c-accent" : "c-selected-bg"), Brush(presenter.Background));
            window.MouseMove(new Point(-1, -1));
            window.MouseUp(new Point(-1, -1), MouseButton.Left);
        }

        Color Resource(string key)
        {
            Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var value));
            return Brush((IBrush)value!);
        }
    }

    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task HotkeyRecordButtonRemainsLegible(bool dark, bool available)
    {
        var previous = MainWindow.Shortcuts;
        try
        {
            MainWindow.Shortcuts = new HotkeySession(() => new ShortcutKeys("Ctrl", "Shift", "+"),
                available ? (_, _) => Task.FromResult(true) : null);
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            window.Height = 720;
            window.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            window.FindControl<MenuItem>("PreferencesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var panel = window.FindControl<Border>("PanelHost")!;
            Button? record = null;
            await MainWindowTests.WaitForAsync(() => (record = panel.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => Equals(b.Content, Strings.Pref_HotkeyRecord))) is not null, "global hotkey button");
            window.UpdateLayout();
            Assert.Equal(available, record!.IsEffectivelyEnabled);
            Assert.Equal(1, record.Opacity);
            var hint = available ? Strings.Pref_HotkeyHint : Strings.Pref_HotkeyUnavailable;
            Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == hint);
            var keycaps = panel.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("hotkeyBadge"));
            Assert.Equal(new[] { "Ctrl", "Shift", "+" }, keycaps.Select(b => Assert.IsType<TextBlock>(b.Child).Text));
            var presenter = record.GetVisualDescendants().OfType<ContentPresenter>().Single();
            var icon = record.GetVisualDescendants().OfType<global::Avalonia.Controls.Shapes.Path>().Single();
            var label = record.GetVisualDescendants().OfType<TextBlock>().Single();
            void CheckContrast(string state)
            {
                var background = Brush(presenter.Background);
                var key = available ? state : "c-chrome-field-bg";
                Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var expected));
                Assert.Equal(Brush((IBrush)expected!), background);
                Assert.True(Contrast(background, Brush(label.Foreground)) >= 4.5);
                Assert.True(Contrast(background, Brush(icon.Stroke)) >= 3);
            }
            CheckContrast("c-accent");
            var point = record.TranslatePoint(new Point(record.Bounds.Width / 2, record.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            CheckContrast("c-accent-hover");
            window.MouseDown(point, MouseButton.Left);
            Assert.Equal(available, record.IsPressed);
            CheckContrast("c-accent-pressed");
            window.MouseMove(new Point(-1, -1));
            window.MouseUp(new Point(-1, -1), MouseButton.Left);
        }
        finally
        {
            MainWindow.Shortcuts = previous;
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchAndCleanupUseThemedControlStatesAtMinimumSize(bool dark)
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        window.RequestedThemeVariant = theme;
        Color Resource(string key)
        {
            Assert.True(window.TryFindResource(key, theme, out var value));
            return Brush((IBrush)value!);
        }

        var search = window.FindControl<TextBox>("SearchBox")!;
        window.UpdateLayout();
        var field = search.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
        var placeholder = search.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Placeholder");
        Assert.Equal(1, placeholder.Opacity);
        Assert.Equal(Resource("c-text-muted"), Brush(placeholder.Foreground));
        Assert.Equal(Resource("c-border"), Brush(field.BorderBrush));
        Assert.Equal(new Thickness(1), field.BorderThickness);
        window.MouseMove(search.TranslatePoint(new Point(18, 12), window)!.Value);
        Assert.True(search.IsPointerOver);
        Assert.Equal(Resource("c-field-hover"), Brush(field.BorderBrush));
        Assert.Equal(Resource("c-chrome-field-bg"), Brush(field.Background));
        search.Focus();
        Assert.Equal(Resource("c-field-focus"), Brush(field.BorderBrush));
        Assert.Equal(Resource("c-chrome-field-bg"), Brush(field.Background));
        Assert.Equal(Resource("c-accent"), Brush(search.SelectionBrush));
        Assert.Equal(Resource("c-on-accent"), Brush(search.SelectionForegroundBrush));
        Assert.Equal(Resource("c-text-primary"), Brush(search.CaretBrush));
        Assert.Equal(new Thickness(1), field.BorderThickness);
        Assert.True(Contrast(Brush(field.BorderBrush), Brush(field.Background)) >= 3);

        var id = await NoteStore.InsertNoteAsync(window.DesktopGuid, "Old pinned tab", "kept", true, 0);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@time WHERE id=@id",
            ("@time", DateTime.Now.AddDays(-30)), ("@id", id));
        await window.ReloadNotesAsync();
        window.Width = 320;
        window.Height = 420;
        window.FindControl<MenuItem>("CleanupMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var panel = window.FindControl<Border>("PanelHost")!;
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<CheckBox>().Any(), "cleanup filters");
        window.UpdateLayout();
        Assert.Equal(new Thickness(1, 1, 0, 0), panel.BorderThickness);
        var inputs = panel.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("cleanupNumber")).ToArray();
        Assert.Equal(2, inputs.Length);
        Assert.All(inputs, input => Assert.Equal(TextAlignment.Center, input.TextAlignment));
        Assert.Equal(inputs[0].TranslatePoint(default, panel)!.Value.X, inputs[1].TranslatePoint(default, panel)!.Value.X);
        var include = panel.GetVisualDescendants().OfType<CheckBox>().Single();
        var tick = include.GetVisualDescendants().OfType<PathIcon>().Single();
        var surface = include.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CheckSurface");
        var delete = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("panelDanger"));
        Assert.False(delete.IsEnabled);
        Assert.False(tick.IsVisible);
        include.IsChecked = true;
        window.UpdateLayout();
        Assert.True(delete.IsEnabled);
        Assert.True(tick.IsVisible);
        Assert.Equal(Resource("c-accent"), Brush(surface.Background));
        Assert.True(Contrast(Brush(tick.Foreground), Brush(surface.Background)) >= 4.5);
        var presenter = delete.GetVisualDescendants().OfType<ContentPresenter>().Single();
        Assert.Equal(Resource("c-danger-border"), Brush(presenter.BorderBrush));
        ((IPseudoClasses)delete.Classes).Set(":pointerover", true);
        Assert.Equal(Resource("c-danger-hover"), Brush(presenter.Background));
        Assert.True(Contrast(Brush(presenter.Foreground), Brush(presenter.Background)) >= 4.5);
        ((IPseudoClasses)delete.Classes).Set(":pressed", true);
        Assert.Equal(Resource("c-danger-pressed"), Brush(presenter.Background));
        Assert.Equal(Resource("c-danger-text"), Brush(presenter.Foreground));
        var preview = panel.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Classes.Contains("cleanupPreview"));
        Assert.True(preview.Bounds.Height >= 60);
    }

    [AvaloniaFact]
    public async Task CleanupUnitsChangeTextAndSurfaceTogetherOnThemeSwitch()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.RequestedThemeVariant = ThemeVariant.Light;
        window.FindControl<MenuItem>("CleanupMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var panel = window.FindControl<Border>("PanelHost")!;
        await MainWindowTests.WaitForAsync(() => panel.GetVisualDescendants().OfType<ComboBox>().Any(), "cleanup units");
        window.UpdateLayout();
        var units = panel.GetVisualDescendants().OfType<ComboBox>().Single();
        var surface = units.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Background");
        var label = units.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Strings.Cleanup_UnitDays);
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            window.RequestedThemeVariant = theme;
            window.UpdateLayout();
            // The first frame must be readable even if the native compositor is animating.
            Assert.True(window.TryFindResource("c-chrome-field-bg", theme, out var expected));
            Assert.Equal(Brush((IBrush)expected!), Brush(surface.Background));
            Assert.True(Contrast(Brush(label.Foreground), Brush(surface.Background)) >= 4.5);
        }
    }

    [AvaloniaFact]
    public async Task DisabledCleanupActionStaysReadableAndIgnoresPointerInput()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        window.FindControl<MenuItem>("CleanupMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var host = window.FindControl<Border>("PanelHost")!;
        await MainWindowTests.WaitForAsync(() => host.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("panelDanger")), "cleanup action");
        var button = host.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("panelDanger"));
        var clicks = 0;
        button.Click += (_, _) => clicks++;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            window.RequestedThemeVariant = theme;
            Assert.False(button.IsEffectivelyEnabled);
            Assert.Equal(1, button.Opacity);
            await MainWindowTests.WaitForAsync(
                () => button.GetVisualDescendants().OfType<ContentPresenter>().Any(), "cleanup action template");
            var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().Single();
            Assert.True(Contrast(Brush(presenter.Background), Brush(presenter.Foreground)) >= 4.5);
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.False(button.IsPressed);
            Assert.Equal(0, clicks);
            Assert.Empty(window.OwnedWindows);
        }
    }

    [AvaloniaFact]
    public async Task FindAndToolbarStatesKeepReadableThemeContrast()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = "note and another note";
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            window.RequestedThemeVariant = theme;
            Color Resource(string key)
            {
                Assert.True(window.TryFindResource(key, theme, out var value));
                return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
            }
            var overlay = Resource("c-find-match-bg");
            Assert.InRange(overlay.A, (byte)30, (byte)51);
            Assert.True(Contrast(Over(overlay, Resource("c-text-primary")), Over(overlay, Resource("c-editor-bg"))) >= 7);
            Assert.True(Contrast(Resource("c-find-match-border"), Resource("c-editor-bg")) >= 3);
            window.FindControl<Button>("FindButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(Contrast(Brush(editor.SelectionBrush), Brush(editor.SelectionForegroundBrush)) >= 7);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.DoesNotContain("findActive", editor.Classes);
            Assert.True(Contrast(Brush(editor.SelectionBrush), Brush(editor.SelectionForegroundBrush)) >= 4.5);
            var toolbar = window.FindControl<Border>("EditorToolbar")!;
            var copy = window.FindControl<Button>("CopyButton")!;
            Assert.Equal(theme, copy.ActualThemeVariant);
            Assert.Equal(theme, editor.ActualThemeVariant);
            Assert.Equal(theme, window.FindControl<Button>("AddButton")!.ActualThemeVariant);
            var search = window.FindControl<TextBox>("SearchBox")!;
            Assert.Equal(theme, search.ActualThemeVariant);
            Assert.Equal(theme, window.FindControl<ListBox>("NoteList")!.ActualThemeVariant);
            Assert.Equal(theme, window.FindControl<Border>("FindHost")!.ActualThemeVariant);
            Assert.Equal(Resource("c-editor-bg"), Brush(editor.Background));
            Assert.Equal(Resource("c-chrome-field-bg"), Brush(search.Background));
            Assert.Equal(Resource("c-sidebar-bg"), Brush(toolbar.Background));
            Assert.True(Contrast(Brush(toolbar.Background), Brush(copy.Foreground)) >= 4.5);
            Assert.True(Contrast(Resource("c-sidebar-bg"), Resource("c-text-muted")) >= 4.5);
            Assert.True(Contrast(Resource("c-selected-bg"), Resource("c-text-muted")) >= 4.5);
            if (theme == ThemeVariant.Light)
            {
                Assert.True(Resource("c-win-bg").R < Resource("c-editor-bg").R);
                Assert.True(Resource("c-sidebar-bg").R < Resource("c-editor-bg").R);
                Assert.True(Brush(search.Background).R < Brush(editor.Background).R);
            }
            foreach (var name in new[] { "AddButton", "CopyButton" })
            {
                var button = window.FindControl<Button>(name)!;
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                Assert.True(button.IsPointerOver);
                var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().Single();
                Assert.Equal(Resource(name == "AddButton" ? "c-accent-hover" : "c-hover-bg"), Brush(presenter.Background));
                Assert.True(Contrast(Brush(presenter.Background), Brush(presenter.Foreground)) >= 4.5);
                window.MouseDown(point, MouseButton.Left);
                Assert.True(button.IsPressed);
                Assert.Equal(Resource(name == "AddButton" ? "c-accent-pressed" : "c-selected-bg"), Brush(presenter.Background));
                Assert.True(Contrast(Brush(presenter.Background), Brush(presenter.Foreground)) >= 4.5);
                window.MouseMove(new Point(-1, -1));
                window.MouseUp(new Point(-1, -1), MouseButton.Left);
            }
        }
    }

    private static Color Brush(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    private static Color Over(Color source, Color target)
    {
        var alpha = source.A / 255d;
        byte Mix(byte a, byte b) => (byte)Math.Round(a * alpha + b * (1 - alpha));
        return Color.FromRgb(Mix(source.R, target.R), Mix(source.G, target.G), Mix(source.B, target.B));
    }
    private static double Contrast(Color a, Color b)
    {
        static double Luminance(Color color)
        {
            static double Linear(byte channel) { var value = channel / 255d; return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4); }
            return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        }
        var x = Luminance(a); var y = Luminance(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }
}
