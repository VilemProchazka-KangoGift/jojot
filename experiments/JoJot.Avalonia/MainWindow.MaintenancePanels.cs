using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Markup.Xaml.MarkupExtensions;
using JoJot.Models;
using JoJot.Resources;
using JoJot.Services;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    internal static Task<int> RunStartupAutoDeleteAsync() => RunStartupAutoDeleteAsync(DateTime.Now);

    internal static async Task<int> RunStartupAutoDeleteAsync(DateTime now)
    {
        var days = await PreferenceStore.GetPreferenceAsync("auto_delete_days");
        var cutoff = GetTabCleanupCutoff(days, 0, now);
        return cutoff is { } date ? await NoteStore.DeleteOldNotesAsync(date) : 0;
    }

    internal static DateTime? GetTabCleanupCutoff(string? ageText, int unitIndex, DateTime now)
    {
        if (!int.TryParse(ageText, out var age) || age < 1)
            return null;

        var days = unitIndex switch { 1 => age / 24d, 2 => age * 7d, 3 => age * 30d, _ => age };
        var elapsedDays = (now - DateTime.MinValue).TotalDays;
        return days >= elapsedDays ? DateTime.MinValue : now.AddDays(-days);
    }

    internal static NoteTab[] GetTabCleanupCandidates(IEnumerable<NoteTab> tabs, DateTime? cutoff, bool includePinned) =>
        cutoff is { } date ? tabs.Where(tab => tab.UpdatedAt < date && (includePinned || !tab.Pinned)).ToArray() : [];

    private void ShowCleanup() => _ = RunPanelActionAsync(ShowCleanupAsync);

    private async Task ShowCleanupAsync()
    {
        var body = TogglePanel("cleanup", Strings.Cleanup_Header);
        if (body is null)
            return;

        var savedAutoDelete = await PreferenceStore.GetPreferenceAsync("auto_delete_days");
        if (!ReferenceEquals(body, _panelBody))
            return;

        var autoDeleteDays = new TextBox { Text = savedAutoDelete, MaxLength = 10, Classes = { "panelInput", "cleanupNumber" } };
        AutomationProperties.SetName(autoDeleteDays, Strings.Pref_AutoDelete);
        autoDeleteDays.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (e.Text is { } text && text.Any(character => !char.IsDigit(character)))
                e.Handled = true;
        }, RoutingStrategies.Tunnel);
        autoDeleteDays.TextChanging += async (_, _) => await RunPanelActionAsync(async () =>
        {
            // An invalid replacement must never leave the old destructive interval active.
            var value = autoDeleteDays.Text;
            var valid = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var days);
            if (!valid && !string.IsNullOrWhiteSpace(value))
                autoDeleteDays.Text = "";
            await PreferenceStore.SetPreferenceAsync("auto_delete_days",
                valid && days > 0 ? days.ToString(CultureInfo.InvariantCulture) : "");
        });
        var daysLabel = PanelText(Strings.Pref_Days);
        daysLabel.VerticalAlignment = VerticalAlignment.Center;
        static Grid IntervalRow(string label, TextBox input, Control unit)
        {
            var caption = PanelText(label);
            caption.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(input, 1);
            Grid.SetColumn(unit, 2);
            return new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,56,94"), ColumnSpacing = 8,
                Children = { caption, input, unit },
            };
        }
        daysLabel.Margin = new Thickness(9, 0, 0, 0);
        var autoDeleteHint = PreferenceHint(Strings.Pref_AutoDeleteHint);
        autoDeleteHint.Margin = new Thickness(0, 2, 0, 0);
        var autoDelete = new StackPanel
        {
            Spacing = 4, Margin = new Thickness(0, 8, 0, 0),
            Children = { new Border { Classes = { "panelRule" } }, IntervalRow(Strings.Pref_AutoDelete, autoDeleteDays, daysLabel), autoDeleteHint },
        };

        var age = new TextBox { Text = "7", MaxLength = 10, Classes = { "noteSearch", "cleanupNumber" } };
        AutomationProperties.SetName(age, Strings.Cleanup_OlderThan);
        var units = new ComboBox
        {
            ItemsSource = new[] { Strings.Cleanup_UnitDays, Strings.Cleanup_UnitHours, Strings.Cleanup_UnitWeeks, Strings.Cleanup_UnitMonths },
            SelectedIndex = 0, Height = 30, Padding = new Thickness(8, 0), Classes = { "cleanupUnits" },
            MinHeight = 0, CornerRadius = new CornerRadius(7), FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(units, Strings.Cleanup_OlderThan);
        var includePinned = new CheckBox { Content = Strings.Cleanup_IncludePinned, Classes = { "includePinned" }, FontSize = 13 };
        var previews = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, body.Margin.Right, 4) };
        NoteTab[] candidates = [];
        var delete = new Button { Content = Strings.Cleanup_Delete0, FontSize = 13, Classes = { "panelButton", "panelDanger" },
            HorizontalAlignment = HorizontalAlignment.Left };
        delete.Click += async (_, _) => await RunPanelActionAsync(async () =>
        {
            var shown = candidates;
            var cutoff = GetTabCleanupCutoff(age.Text, units.SelectedIndex, DateTime.Now);
            var keepPinned = includePinned.IsChecked != true;
            RefreshPreview();
            await DeleteCleanupCandidatesAsync(shown, cutoff, keepPinned);
            RefreshPreview();
        });

        void RefreshPreview()
        {
            CaptureEditorText();
            candidates = GetTabCleanupCandidates(_notes, GetTabCleanupCutoff(age.Text, units.SelectedIndex, DateTime.Now),
                includePinned.IsChecked == true);
            var count = candidates.Length;
            var template = PanelLanguage.Plural(Strings.Cleanup_DeleteN_One, Strings.Cleanup_DeleteN_Few, Strings.Cleanup_DeleteN, count);
            delete.Content = count == 0 ? Strings.Cleanup_Delete0 : string.Format(template, count);
            delete.IsEnabled = count != 0;
            previews.Children.Clear();
            if (count == 0)
                previews.Children.Add(new TextBlock { Text = Strings.Cleanup_NoMatch, Classes = { "emptyPreview" } });
            const int previewLimit = 100;
            foreach (var note in candidates.Take(previewLimit))
            {
                var title = note.Pinned ? $"\u25CF {note.DisplayLabel}" : note.DisplayLabel;
                var name = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
                var updated = new TextBlock
                {
                    Text = string.Format(Strings.Date_UpdatedPrefix, note.UpdatedDisplay), Classes = { "panelHint" },
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                var row = new StackPanel { Spacing = 2, Children = { name, updated } };
                var excerpt = note.Name is null ? "" : Excerpt(note.Content);
                var detail = excerpt.Length == 0 ? title : $"{title}\n{excerpt}";
                ToolTip.SetTip(row, $"{detail}\n{note.CreatedTooltipText}\n{note.UpdatedTooltipText}");
                previews.Children.Add(row);
            }
            if (count > previewLimit)
                previews.Children.Add(PreferenceHint(CoreLabel($"Showing {previewLimit} of {count} matching tabs.",
                    $"Zobrazeno {previewLimit} z {count} odpovídajících karet.")));
        }

        age.TextChanged += (_, _) => RefreshPreview();
        units.SelectionChanged += (_, _) => RefreshPreview();
        includePinned.IsCheckedChanged += (_, _) => RefreshPreview();
        var previewLabel = PanelSection(CoreLabel("Matching tabs", "Odpovídající karty"));
        previewLabel.TextWrapping = TextWrapping.Wrap;
        previewLabel.VerticalAlignment = VerticalAlignment.Center;
        previewLabel.Margin = default;
        Grid.SetColumn(delete, 1);
        var actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6,
            Children = { previewLabel, delete },
        };
        var filters = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(0, 6, 0, 8),
            Children = { IntervalRow(Strings.Cleanup_OlderThan, age, units), includePinned,
                new Border { Classes = { "panelRule" }, Margin = default }, actions },
        };
        var previewScroll = new ScrollViewer
        {
            Content = previews, Classes = { "cleanupPreview" },
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        if (body.Parent is ScrollViewer bodyScroll && bodyScroll.Parent is DockPanel layout)
        {
            previewScroll.Margin = bodyScroll.Margin;
            layout.Children.Remove(bodyScroll);
            DockPanel.SetDock(filters, Dock.Top);
            DockPanel.SetDock(autoDelete, Dock.Bottom);
            layout.Children.Add(filters);
            layout.Children.Add(autoDelete);
            layout.Children.Add(previewScroll);
        }
        RefreshPreview();
    }

    private async Task DeleteCleanupCandidatesAsync(NoteTab[] shown, DateTime? cutoff, bool keepPinned)
    {
        CaptureEditorText();
        var shownNotes = shown.ToHashSet();
        NoteTab[] Eligible() => GetTabCleanupCandidates(_notes.Where(shownNotes.Contains), cutoff, !keepPinned);
        var candidates = Eligible();
        var count = candidates.Length;
        if (count == 0)
            return;
        var pinnedCount = candidates.Count(note => note.Pinned);
        var pinned = pinnedCount > 0 ? string.Format(Strings.Cleanup_ConfirmPinnedNote, pinnedCount) : "";
        var template = PanelLanguage.Plural(Strings.Cleanup_ConfirmMessage_One, Strings.Cleanup_ConfirmMessage_Few,
            Strings.Cleanup_ConfirmMessage, count);
        if (!await ConfirmAsync(Strings.Cleanup_ConfirmTitle, PanelText(string.Format(template, count, pinned)), Strings.Common_Delete))
            return;

        int deleted = 0;
        await RunActionAsync(async () =>
        {
            await FlushEditsAsync();
            await CommitPendingDeletionAsync();
            candidates = Eligible();
            if (candidates.Length == 0)
                return;
            var removed = await NoteStore.DeleteCleanupNotesAsync(candidates.Select(note => note.Id), DesktopGuid, cutoff!.Value, keepPinned);
            deleted = removed.Count;
            var selectedIndex = _active is not null && removed.Contains(_active.Id) ? _notes.IndexOf(_active) : -1;
            foreach (var id in removed)
                UndoManager.Instance.RemoveStack(id);
            await ReloadNotesCoreAsync();
            if (selectedIndex >= 0 && _viewModel.GetFocusCascadeTarget(selectedIndex) is { } next)
                ShowNote(next);
        });
        if (deleted > 0)
        {
            var format = PanelLanguage.Plural(Strings.Toast_CleanedUp_One, Strings.Toast_CleanedUp_Few, Strings.Toast_CleanedUp, deleted);
            ShowInfoToast(string.Format(format, deleted));
        }
    }

    private static string Excerpt(string content)
    {
        var trimmed = content.TrimStart();
        var summary = trimmed.Length > 50 ? trimmed[..50] + "..." : trimmed;
        return summary.Replace('\r', ' ').Replace('\n', ' ');
    }

    private static Control NotePreview(string title, string excerpt, DateTime created, DateTime updated)
    {
        var line = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 };
        line.Inlines!.Add(new Run(title));
        if (!string.IsNullOrEmpty(excerpt))
        {
            var summary = new Run($" — {excerpt}") { FontStyle = FontStyle.Italic };
            summary[!TextElement.ForegroundProperty] = new DynamicResourceExtension("c-text-muted");
            line.Inlines.Add(summary);
        }
        var createdText = new TextBlock { Text = NoteTab.FormatCreatedDisplay(created), FontSize = 10, Classes = { "panelHint" } };
        var updatedText = new TextBlock { Text = NoteTab.FormatUpdatedDisplay(updated), FontSize = 10, Classes = { "panelHint" },
            HorizontalAlignment = HorizontalAlignment.Right };
        ToolTip.SetTip(createdText, NoteTab.CreatedTooltip(created));
        ToolTip.SetTip(updatedText, NoteTab.UpdatedTooltip(updated));
        Grid.SetColumn(updatedText, 1);
        var dates = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { createdText, updatedText } };
        return new StackPanel { Children = { line, dates } };
    }

    private static readonly SemaphoreSlim OrphanRecoveryGate = new(1, 1);

    internal void UpdateOrphanBadge()
    {
        var hasRecovery = OrphanSessionGuids?.Invoke().Any(IsUnownedDesktop) == true || ReviewableMoves().Length > 0;
        RecoveryMenuItem.IsVisible = hasRecovery;
        OrphanBadge.IsVisible = hasRecovery;
        ToolTip.SetTip(HamburgerButton, hasRecovery ? Strings.Menu_Recover : Strings.Tooltip_Menu);
    }

    internal void NotifyOrphansChanged()
    {
        UpdateOrphanBadge();
        if (_currentPanel == "recovery")
            DismissSidePanel();
    }

    private void ShowRecovery() => _ = RunPanelActionAsync(async () =>
    {
        var body = TogglePanel("recovery", Strings.Recovery_Header);
        if (body is not null)
            await LoadRecoveryPanelAsync(body);
    });

    internal static Func<bool>? IsWorkspaceListUnavailable { get; set; }
    internal static Action<string>? OpenUnverifiedSession { get; set; }

    private bool IsUnownedDesktop(string guid) =>
        !string.Equals(guid, DesktopGuid, StringComparison.OrdinalIgnoreCase) &&
        DesktopHasWindow?.Invoke(guid) != true && CanOpenRecoveryDesktop?.Invoke(guid) != true;

    private bool CanResolveOrphan(string guid) =>
        IsWorkspaceListUnavailable?.Invoke() != true && IsUnownedDesktop(guid) && OrphanSessionGuids?.Invoke().Contains(guid) == true &&
        DesktopMatchingInProgress?.Invoke() != true &&
        ReviewPendingMoves?.Invoke().Any(move => ReferencesDesktop(move, guid)) != true;

    private async Task LoadRecoveryPanelAsync(StackPanel body)
    {
        var guids = OrphanSessionGuids?.Invoke().Where(IsUnownedDesktop).ToList() ?? [];
        IReadOnlyList<PendingMove> moves = ReviewableMoves();
        var sessions = await SessionStore.GetOrphanedSessionInfoAsync(guids);
        if (!ReferenceEquals(body, _panelBody))
            return;
        if (sessions.Count == 0 && moves.Count == 0)
        {
            DismissSidePanel();
            return;
        }

        body.Children.Clear();
        if (moves.Count > 0)
        {
            await AddPendingMoveReviewsAsync(body, moves);
            if (!ReferenceEquals(body, _panelBody))
                return;
        }
        foreach (var (guid, name, count, lastUpdated) in sessions)
        {
            var notes = await NoteStore.GetNotePreviewsForDesktopAsync(guid, 5);
            if (!ReferenceEquals(body, _panelBody))
                return;

            if (body.Children.Count > 0)
                body.Children.Add(new Separator());
            var group = new StackPanel { Spacing = 3, Margin = new Thickness(0, 10, 0, 0) };
            body.Children.Add(group);
            group.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(name) ? Strings.Recovery_UnknownDesktop : name,
                FontSize = 14, FontWeight = FontWeight.Bold });
            var countText = string.Format(PanelLanguage.Plural(Strings.Recovery_TabCount_One, Strings.Recovery_TabCount_Few,
                Strings.Recovery_TabCount, count), count);
            var date = lastUpdated.ToString("MMM d, yyyy", Strings.Culture);
            group.Children.Add(new TextBlock { Text = $"{countText} \u00B7 {date}", Classes = { "panelHint" },
                Margin = new Thickness(0, 0, 0, 6) });
            foreach (var (title, excerpt, created, updated) in notes)
            {
                var preview = Excerpt(excerpt);
                var label = title ?? (string.IsNullOrWhiteSpace(preview) ? Strings.Recovery_EmptyNote : preview);
                group.Children.Add(NotePreview(label, title is null ? "" : preview, created, updated));
            }
            if (count > notes.Count)
                group.Children.Add(PanelText(string.Format(Strings.Recovery_More, count - notes.Count)));
            if (moves.Any(move => ReferencesDesktop(move, guid)))
                group.Children.Add(PanelText(CoreLabel("Review the interrupted move before recovering this session.",
                    "Před obnovením této relace zkontrolujte přerušený přesun.")));
            else if (IsWorkspaceListUnavailable?.Invoke() == true)
            {
                group.Children.Add(PanelText(guid));
                group.Children.Add(PanelAsyncButton(CoreLabel("Open saved session", "Otevřít uloženou relaci"), () =>
                {
                    if (IsWorkspaceListUnavailable?.Invoke() == true && IsUnownedDesktop(guid))
                        OpenUnverifiedSession?.Invoke(guid);
                    return Task.CompletedTask;
                }));
            }
            else
            {
                var adopt = PanelAsyncButton(Strings.Recovery_Adopt, () => ResolveOrphanAsync(body, guid, true));
                var delete = PanelAsyncButton(Strings.Common_Delete, () => ResolveOrphanAsync(body, guid, false));
                adopt.Classes.Add("recoveryAction");
                delete.Classes.Add("recoveryAction");
                delete.Classes.Add("panelDanger");
                delete.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(delete, 1);
                group.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                    Margin = new Thickness(0, 8, 0, 0), Children = { adopt, delete } });
            }
        }
    }

    private async Task ResolveOrphanAsync(StackPanel body, string guid, bool adopt)
    {
        if (_recoveryBusy)
            return;
        _recoveryBusy = true;
        body.IsEnabled = false;
        var reserved = false;
        await OrphanRecoveryGate.WaitAsync();
        try
        {
            if (!adopt && !await ConfirmAsync(Strings.Recovery_Header,
                PanelText(CoreLabel("Permanently delete this session and all its notes, including pins?",
                    "Trvale odstranit tuto relaci a všechny její poznámky včetně připnutých?")), Strings.Common_Delete))
                return;
            if (!CanResolveOrphan(guid))
                return;
            if (DesktopReserveTarget is { } reserve)
            {
                if (!reserve(guid)) return;
                reserved = true;
            }
            await RunActionAsync(async () =>
            {
                await FlushEditsAsync();
                if (!CanResolveOrphan(guid)) return;
                if (adopt)
                {
                    await NoteStore.MigrateTabsAsync(guid, DesktopGuid);
                    await SessionStore.TryDeleteEmptySessionAsync(guid);
                }
                else
                    await SessionStore.DeleteSessionAndNotesAsync(guid);
                OrphanSessionResolved?.Invoke(guid);
                UpdateOrphanBadge();
                foreach (var window in PanelWindows().Where(window => window != this))
                    window.NotifyOrphansChanged();
                await ReloadNotesCoreAsync();
            });
            if (ReferenceEquals(body, _panelBody))
                await LoadRecoveryPanelAsync(body);
        }
        finally
        {
            OrphanRecoveryGate.Release();
            if (reserved) DesktopReleaseTarget?.Invoke(guid);
            body.IsEnabled = true;
            _recoveryBusy = false;
        }
    }
}
