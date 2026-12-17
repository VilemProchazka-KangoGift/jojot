using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using JoJot.Resources;
using JoJot.Services;
using JoJot.ViewModels;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _findTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private TextBox? _findQuery;
    private TextBox? _findReplace;
    private CheckBox? _findCase;
    private CheckBox? _findWhole;
    private TextBlock? _findCount;
    private FindHighlights? _findHighlights;
    private int _findGeneration;
    private List<int> _findMatches = [];
    private int _findIndex = -1;
    private int _findLength;

    private void OnFind(object? sender, RoutedEventArgs e) => ShowFindPanel();

    private void ShowFindPanel()
    {
        if (_active is null || !_ready || _busy || _closing)
            return;
        DismissSidePanel();
        if (_findQuery is null)
            CreateFindPanel();
        UpdateFindLayout();
        FindHost.IsVisible = true;
        Editor.Classes.Add("findActive");
        if (Editor.SelectedText is { Length: > 0 } selection && !selection.Contains('\n') && !selection.Contains('\r'))
            _findQuery!.Text = selection;
        FocusFindQuery();
        Dispatcher.UIThread.Post(FocusFindQuery, DispatcherPriority.Loaded);
        ScheduleFindRefresh();
    }

    private void UpdateFindLayout()
    {
        // The toolbar spans the editor and search columns, so its width is
        // independent of whether the drawer is currently beside or below the editor.
        var stacked = EditorToolbar.Bounds.Width < 480;
        Grid.SetRow(FindHost, stacked ? 2 : 1);
        Grid.SetColumn(FindHost, stacked ? 0 : 3);
        Grid.SetColumnSpan(FindHost, stacked ? 4 : 1);
        FindHost.Width = stacked ? double.NaN : 280;
        FindHost.MaxHeight = stacked ? 190 : double.PositiveInfinity;
        FindHost.BorderThickness = stacked ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
    }

    private void FocusFindQuery()
    {
        if (FindHost.IsVisible && _findQuery is { } query && !query.IsFocused && query.Focus())
            query.SelectAll();
    }

    private Action? _refreshFindLabels;

    private void RefreshFindLanguage()
    {
        _refreshFindLabels?.Invoke();
        if (_findCount is not null)
            _findCount.Text = MainWindowViewModel.FormatFindCountText(_findIndex, _findMatches.Count);
    }

    private void CreateFindPanel()
    {
        EditorToolbar.SizeChanged += (_, _) => { if (FindHost.IsVisible) UpdateFindLayout(); };
        var query = new TextBox { Name = "FindQuery", PlaceholderText = Strings.Find_Placeholder };
        var replacement = new TextBox { Name = "FindReplacement", PlaceholderText = Strings.Find_ReplacePlaceholder };
        query.Classes.Add("panelInput");
        replacement.Classes.Add("panelInput");
        var matchCase = new CheckBox { Name = "FindMatchCase", Content = "Aa", Classes = { "findOption" }, Margin = default };
        var wholeWord = new CheckBox { Name = "FindWholeWord", Classes = { "findOption" }, Margin = default,
            Content = new TextBlock { Text = "ab", TextDecorations = TextDecorations.Underline } };
        LabelFindControl(matchCase, CoreLabel("Match case", "Rozlišovat velikost písmen"));
        LabelFindControl(wholeWord, CoreLabel("Whole word", "Celá slova"));
        var count = new TextBlock { Name = "FindMatchCount", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        count.Classes.Add("panelHint");
        _findQuery = query;
        _findReplace = replacement;
        _findCase = matchCase;
        _findWhole = wholeWord;
        _findCount = count;

        var close = FindActionButton("×", CoreLabel("Close find", "Zavřít hledání"), HideFindPanel);
        close.Classes.Remove("panelButton");
        close.Classes.Add("iconButton");
        close.Classes.Add("panelClose");
        var header = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var title = new TextBlock { FontSize = 18, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(title);

        var previous = FindActionButton("⌃", CoreLabel("Previous match", "Předchozí shoda"), () => NavigateFind(false));
        var next = FindActionButton("⌄", CoreLabel("Next match", "Další shoda"), () => NavigateFind(true));
        previous.Name = "FindPrevious";
        next.Name = "FindNext";
        previous.Classes.Add("panelGlyph");
        next.Classes.Add("panelGlyph");
        var navigation = PanelRow(previous, next);
        var options = PanelRow(matchCase, wholeWord, count);
        Grid.SetColumn(options, 2);
        var findControls = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8,
            Children = { navigation, options } };
        var replace = FindActionButton(Strings.Find_Replace, Strings.Find_Replace, () => ReplaceFind(false));
        var replaceAll = FindActionButton(Strings.Find_ReplaceAll, Strings.Find_ReplaceAll, () => ReplaceFind(true));
        var queryField = CreateFindField(query, out var clearQuery);
        var replacementField = CreateFindField(replacement, out var clearReplacement);
        _refreshFindLabels = () =>
        {
            title.Text = Strings.Find_Header;
            query.PlaceholderText = Strings.Find_Placeholder;
            replacement.PlaceholderText = Strings.Find_ReplacePlaceholder;
            LabelFindControl(matchCase, CoreLabel("Match case", "Rozlišovat velikost písmen"));
            LabelFindControl(wholeWord, CoreLabel("Whole word", "Celá slova"));
            LabelFindControl(close, CoreLabel("Close find", "Zavřít hledání"));
            LabelFindControl(previous, CoreLabel("Previous match", "Předchozí shoda"));
            LabelFindControl(next, CoreLabel("Next match", "Další shoda"));
            LabelFindControl(clearQuery, CoreLabel("Clear text", "Vymazat text"));
            LabelFindControl(clearReplacement, CoreLabel("Clear text", "Vymazat text"));
            LabelFindControl(replace, Strings.Find_Replace);
            LabelFindControl(replaceAll, Strings.Find_ReplaceAll);
            replace.Content = Strings.Find_Replace;
            replaceAll.Content = Strings.Find_ReplaceAll;
        };
        _refreshFindLabels();
        FindHost.Child = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 8, Margin = new Thickness(16),
                Children =
                {
                    header, queryField, findControls, replacementField, PanelRow(replace, replaceAll),
                },
            },
        };

        query.TextChanged += (_, _) => ScheduleFindRefresh();
        matchCase.IsCheckedChanged += (_, _) => ScheduleFindRefresh();
        wholeWord.IsCheckedChanged += (_, _) => ScheduleFindRefresh();
        _findTimer.Tick += async (_, _) =>
        {
            _findTimer.Stop();
            await RunFindAsync();
        };

        _findHighlights = new FindHighlights(Editor) { IsHitTestVisible = false, ClipToBounds = true };
        _findHighlights.ActualThemeVariantChanged += (_, _) => _findHighlights.InvalidateVisual();
        if (Editor.Parent is Grid grid)
        {
            Grid.SetRow(_findHighlights, Grid.GetRow(Editor));
            grid.Children.Add(_findHighlights);
        }
        Editor.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => _findHighlights?.InvalidateVisual());
        Editor.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.SelectionStartProperty || args.Property == TextBox.SelectionEndProperty)
            {
                _findHighlights?.InvalidateVisual();
                var selected = SelectedMatch(_findMatches, _findLength);
                if (selected >= 0 && selected != _findIndex)
                {
                    _findIndex = selected;
                    _findCount!.Text = MainWindowViewModel.FormatFindCountText(selected, _findMatches.Count);
                }
            }
        };
    }

    private static Control CreateFindField(TextBox input, out Button clearButton)
    {
        var clear = FindActionButton("×", CoreLabel("Clear text", "Vymazat text"), () => input.Clear());
        clear.Classes.Remove("panelButton");
        clear.Classes.Add("iconButton");
        clear.Classes.Add("findClear");
        clear.IsVisible = false;
        input.Classes.Add("findField");
        input.TextChanged += (_, _) => clear.IsVisible = !string.IsNullOrEmpty(input.Text);
        clearButton = clear;
        return new Grid { Children = { input, clear } };
    }

    private static void LabelFindControl(Control control, string label)
    {
        ToolTip.SetTip(control, label);
        global::Avalonia.Automation.AutomationProperties.SetName(control, label);
    }

    private static Button FindActionButton(string label, string help, Action action)
    {
        var button = new Button { Content = label };
        button.Classes.Add("panelButton");
        LabelFindControl(button, help);
        button.Click += (_, _) => action();
        return button;
    }

    private void HideFindPanel()
    {
        FindHost.IsVisible = false;
        Editor.Classes.Remove("findActive");
        _findTimer.Stop();
        _findGeneration++;
        _findMatches = [];
        _findIndex = -1;
        _findHighlights?.Update([], 0);
        Editor.SelectionStart = Editor.CaretIndex;
        Editor.SelectionEnd = Editor.CaretIndex;
        FocusEditorIfIdle();
    }

    private void ScheduleFindRefresh()
    {
        if (!FindHost.IsVisible)
            return;
        _findGeneration++;
        _findMatches = [];
        _findIndex = -1;
        _findHighlights?.Update([], 0);
        _findTimer.Stop();
        _findTimer.Start();
    }

    private async Task RunFindAsync()
    {
        if (!FindHost.IsVisible || _findQuery is null)
            return;
        var generation = ++_findGeneration;
        var text = Editor.Text ?? "";
        var query = _findQuery.Text ?? "";
        var matchCase = _findCase!.IsChecked == true;
        var wholeWord = _findWhole!.IsChecked == true;
        try
        {
            var matches = query.Length == 0 ? []
                : await Task.Run(() => MainWindowViewModel.FindAllMatches(text, query, matchCase, wholeWord));
            if (generation != _findGeneration || text != Editor.Text)
                return;
            ApplyFindResult(matches, query.Length);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private int SelectedMatch(List<int> matches, int length)
    {
        if (length <= 0 || Math.Abs(Editor.SelectionEnd - Editor.SelectionStart) != length) return -1;
        return matches.BinarySearch(Math.Min(Editor.SelectionStart, Editor.SelectionEnd));
    }

    private void ApplyFindResult(List<int> matches, int length)
    {
        _findMatches = matches;
        _findIndex = matches.Count > 0 ? Math.Max(0, SelectedMatch(matches, length)) : -1;
        _findLength = length;
        ShowFindMatch(select: !Editor.IsKeyboardFocusWithin);
    }

    private void NavigateFind(bool forward)
    {
        if (_findMatches.Count == 0)
            return;
        _findIndex = MainWindowViewModel.CycleIndex(_findIndex, _findMatches.Count, forward);
        ShowFindMatch();
    }

    private void ShowFindMatch(bool select = true)
    {
        if (select && _findIndex >= 0)
        {
            var start = _findMatches[_findIndex];
            Editor.CaretIndex = start + _findLength;
            Editor.SelectionStart = start;
            Editor.SelectionEnd = start + _findLength;
        }
        _findCount!.Text = MainWindowViewModel.FormatFindCountText(_findIndex, _findMatches.Count);
        _findHighlights?.Update(_findMatches, _findLength);
    }

    private void DismissReplacementUndo()
    {
        if (_pendingDeletion is null && _toastUndo is not null)
            HideToast();
    }

    // Bound growth before allocating the builder, editor text and undo copies.
    // Always permit shrinking an existing oversized draft.
    internal static bool ReplacementFits(int length, int matches, int queryLength, int replacementLength) =>
        length + (long)matches * (replacementLength - queryLength) <= Math.Max(length, 16 * 1024 * 1024);

    private void ReplaceFind(bool all)
    {
        if (_active is not { } note || _findQuery?.Text is not { Length: > 0 } query)
            return;
        var before = Editor.Text ?? "";
        var replacement = _findReplace?.Text ?? "";
        var matchCase = _findCase!.IsChecked == true;
        var wholeWord = _findWhole!.IsChecked == true;
        var matches = MainWindowViewModel.FindAllMatches(before, query, matchCase, wholeWord);
        if (matches.Count == 0)
            return;
        if (!ReplacementFits(before.Length, all ? matches.Count : 1, query.Length, replacement.Length))
        {
            ShowStatus(CoreLabel("Replacement would exceed 16,777,216 characters. Try a shorter replacement.",
                "Po nahrazení by text přesáhl 16 777 216 znaků. Zkuste kratší náhradu."), true);
            return;
        }
        CaptureEditorText();
        FlushUndoSnapshot();
        if (all)
        {
            var (after, count) = MainWindowViewModel.ReplaceAll(before, query, replacement, matchCase, wholeWord);
            if (after == before)
                return;
            var originalCaret = Editor.CaretIndex;
            Editor.Text = after;
            CaptureEditorText();
            FlushUndoSnapshot();
            var revision = note.ContentRevision;
            if (_pendingDeletion is null)
                ShowToast(string.Format(PanelLanguage.Plural(Strings.Toast_Replacements_One,
                    Strings.Toast_Replacements_Few, Strings.Toast_Replacements, count), count), () =>
                {
                    if (!ReferenceEquals(_active, note) || note.ContentRevision != revision || Editor.Text != after)
                        return Task.CompletedTask;
                    if (UndoManager.Instance.UndoIfPreviousMatches(note.Id, before) is { } previous)
                        ApplyHistorySnapshot(previous);
                    else
                    {
                        // History trimming or compression may have removed the preceding edit.
                        // Retain the pre-edit text for the lifetime of the Undo action.
                        Editor.Text = before;
                        Editor.CaretIndex = Math.Clamp(originalCaret, 0, before.Length);
                        CaptureEditorText();
                        FlushUndoSnapshot();
                    }
                    return Task.CompletedTask;
                });
        }
        else
        {
            var current = SelectedMatch(matches, query.Length);
            if (current < 0)
            {
                // A pending refresh or manual caret move invalidated the displayed match.
                // Select a current result before allowing a destructive replacement.
                _findTimer.Stop();
                _findGeneration++;
                ApplyFindResult(matches, query.Length);
                ShowFindMatch();
                return;
            }
            Editor.Text = MainWindowViewModel.ReplaceSingle(before, matches[current], query.Length, replacement);
            CaptureEditorText();
            FlushUndoSnapshot();
        }
    }

    private sealed class FindHighlights(TextBox editor) : Control
    {
        private readonly FindHighlightGeometry _geometry = new();
        private List<int> _matches = [];
        private int _length;
        internal bool ProfileRendering;
        internal long RenderTicks;
        internal long RenderAllocatedBytes;
        internal int RenderCount;
        internal int DrawnRectangles;

        public void Update(List<int> matches, int length)
        {
            _matches = matches;
            _length = length;
            if (matches.Count == 0) _geometry.Clear();
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var started = ProfileRendering ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            var allocated = ProfileRendering ? GC.GetAllocatedBytesForCurrentThread() : 0;
            try { RenderHighlights(context); }
            finally
            {
                if (ProfileRendering)
                {
                    RenderTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
                    RenderAllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - allocated;
                    RenderCount++;
                }
            }
        }

        private void RenderHighlights(DrawingContext context)
        {
            base.Render(context);
            if (_matches.Count == 0 || _length == 0 ||
                editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter ||
                presenter.TranslatePoint(default, this) is not { } offset)
                return;
            var layout = presenter.TextLayout;
            if (!editor.TryFindResource("c-find-match-bg", editor.ActualThemeVariant, out var fill) || fill is not IBrush highlight ||
                !editor.TryFindResource("c-find-match-border", editor.ActualThemeVariant, out var stroke) || stroke is not IBrush border)
                return;
            var pen = new Pen(border, 1);
            var viewport = new Rect(-offset.X, -offset.Y, Bounds.Width, Bounds.Height);
            foreach (var rect in _geometry.GetVisibleRectangles(layout, _matches, _length, viewport,
                Math.Min(editor.SelectionStart, editor.SelectionEnd), Math.Abs(editor.SelectionEnd - editor.SelectionStart)))
            {
                context.DrawRectangle(highlight, pen, rect.Translate(new Vector(offset.X, offset.Y)));
                if (ProfileRendering) DrawnRectangles++;
            }
        }
    }
}
