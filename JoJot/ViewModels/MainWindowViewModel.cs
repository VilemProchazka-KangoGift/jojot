using System.Collections.ObjectModel;
using System.Collections.Specialized;
using JoJot.Models;
using JoJot.Resources;

namespace JoJot.ViewModels;

/// <summary>
/// Core state for a per-desktop MainWindow.
/// Owns the tab collection, active tab, search text, and derived properties.
/// </summary>
public sealed class MainWindowViewModel : ObservableObject
{
    private NoteTab? _activeTab;
    private string _searchText = "";
    private string _desktopGuid;
    private string? _desktopName;
    private int? _desktopIndex;

    public MainWindowViewModel(string desktopGuid)
    {
        _desktopGuid = desktopGuid;
        Tabs.CollectionChanged += OnTabsCollectionChanged;
    }

    /// <summary>
    /// All tabs for this desktop, ordered by pinned-first then sort_order.
    /// </summary>
    public ObservableCollection<NoteTab> Tabs { get; } = [];

    /// <summary>
    /// The currently selected tab, or null if none.
    /// </summary>
    public NoteTab? ActiveTab
    {
        get => _activeTab;
        set => SetProperty(ref _activeTab, value);
    }

    /// <summary>
    /// Virtual desktop GUID this window is bound to.
    /// </summary>
    public string DesktopGuid
    {
        get => _desktopGuid;
        set => SetProperty(ref _desktopGuid, value);
    }

    /// <summary>
    /// Tab search filter text. Setting this recomputes FilteredTabs.
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
                OnPropertyChanged(nameof(FilteredTabs));
        }
    }

    /// <summary>
    /// Tabs filtered by SearchText. Matches against DisplayLabel and Content (case-insensitive).
    /// Returns all tabs when SearchText is empty.
    /// </summary>
    public IReadOnlyList<NoteTab> FilteredTabs
    {
        get
        {
            if (string.IsNullOrEmpty(_searchText))
                return Tabs;

            return Tabs.Where(t => MatchesSearch(t)).ToList();
        }
    }

    /// <summary>
    /// Window title derived from desktop name/index.
    /// </summary>
    public string WindowTitle => FormatWindowTitle(_desktopName, _desktopIndex);

    /// <summary>
    /// Updates the desktop identity and recomputes WindowTitle.
    /// </summary>
    public void UpdateDesktopInfo(string? desktopName, int? desktopIndex)
    {
        _desktopName = desktopName;
        _desktopIndex = desktopIndex;
        OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>
    /// Tests whether a tab matches the current search text (case-insensitive).
    /// Matches against DisplayLabel and Content.
    /// </summary>
    internal bool MatchesSearch(NoteTab tab)
    {
        if (string.IsNullOrEmpty(_searchText)) return true;
        var needle = _searchText.AsSpan();
        return tab.DisplayLabel.AsSpan().Contains(needle, StringComparison.OrdinalIgnoreCase)
            || tab.Content.AsSpan().Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Formats window title per VDSK-06: "JoJot — Name", "JoJot — Desktop N", or "JoJot".
    /// </summary>
    internal static string FormatWindowTitle(string? desktopName, int? desktopIndex)
    {
        if (!string.IsNullOrEmpty(desktopName))
            return string.Format(Strings.Title_Named, desktopName);

        if (desktopIndex.HasValue)
            return string.Format(Strings.Title_DesktopN, desktopIndex.Value + 1);

        return Strings.Title_Default;
    }

    // ─── Tab CRUD Logic ─────────────────────────────────────────────────

    /// <summary>
    /// Computes where a new tab should be inserted and what sort_order to use.
    /// New tabs go right after the last pinned tab (first unpinned position).
    /// If the first unpinned tab is already a placeholder, returns it instead of creating a new one.
    /// </summary>
    /// <returns>
    /// (existingPlaceholder, insertIndex, sortOrder) — if existingPlaceholder is not null,
    /// the caller should focus it instead of creating a new tab.
    /// </returns>
    internal (NoteTab? existingPlaceholder, int insertIndex, int sortOrder) GetNewTabPosition()
    {
        int pinnedCount = Tabs.Count(t => t.Pinned);

        // If first unpinned tab is an empty placeholder, reuse it
        if (pinnedCount < Tabs.Count)
        {
            var firstUnpinned = Tabs[pinnedCount];
            if (firstUnpinned.IsPlaceholder)
                return (firstUnpinned, -1, 0);
        }

        int minUnpinnedSort = Tabs.Where(t => !t.Pinned)
            .Select(t => t.SortOrder).DefaultIfEmpty(0).Min();

        return (null, pinnedCount, minUnpinnedSort - 1);
    }

    /// <summary>
    /// Adds a newly-created tab at the correct position in the collection.
    /// </summary>
    internal void InsertNewTab(NoteTab tab, int insertIndex)
    {
        if (insertIndex >= Tabs.Count)
            Tabs.Add(tab);
        else
            Tabs.Insert(insertIndex, tab);
    }

    /// <summary>
    /// Recomputes every tab's <see cref="NoteTab.ShowUnpinnedSeparator"/>: the first tab matching
    /// the search that is unpinned shows the zone divider when at least one matching pinned tab
    /// exists. Computed over the search-filtered set so an active search never leaves the divider
    /// on a hidden tab. Only writes a flag when it changes — the bound template updates itself
    /// through PropertyChanged, so no collection-view refresh (container rebuild) is needed.
    /// </summary>
    /// <returns>The number of tabs whose flag changed.</returns>
    internal int UpdateZoneSeparators()
    {
        bool hasVisiblePinned = false;
        foreach (var tab in Tabs)
        {
            if (tab.Pinned && MatchesSearch(tab)) { hasVisiblePinned = true; break; }
        }

        int changed = 0;
        bool firstUnpinnedSeen = false;
        foreach (var tab in Tabs)
        {
            bool show = false;
            if (hasVisiblePinned && !firstUnpinnedSeen && !tab.Pinned && MatchesSearch(tab))
            {
                show = true;
                firstUnpinnedSeen = true;
            }

            if (tab.ShowUnpinnedSeparator != show)
            {
                tab.ShowUnpinnedSeparator = show;
                changed++;
            }
        }
        return changed;
    }

    /// <summary>
    /// Removes a tab from the collection and returns the focus cascade target.
    /// Does NOT delete from database — caller handles that.
    /// </summary>
    /// <returns>The tab to select next, or null if the collection is now empty.</returns>
    internal NoteTab? RemoveTab(NoteTab tab)
    {
        int originalIndex = Tabs.IndexOf(tab);
        bool wasActive = (ActiveTab?.Id == tab.Id);

        Tabs.Remove(tab);

        if (!wasActive) return null; // No focus change needed

        return GetFocusCascadeTarget(originalIndex);
    }

    /// <summary>
    /// Removes multiple tabs (skipping pinned) and returns the focus cascade target.
    /// </summary>
    /// <returns>
    /// (removed tabs, original indexes, focus target) — focus target is null if active tab wasn't among removed.
    /// </returns>
    internal (List<NoteTab> removed, List<int> originalIndexes, NoteTab? focusTarget) RemoveMultiple(IEnumerable<NoteTab> candidates)
    {
        var toDelete = candidates.Where(t => !t.Pinned).ToList();
        if (toDelete.Count == 0) return ([], [], null);

        var originalIndexes = toDelete.Select(t => Tabs.IndexOf(t)).ToList();
        bool wasActive = ActiveTab is not null && toDelete.Any(t => t.Id == ActiveTab.Id);
        int activeOriginalIndex = wasActive ? Tabs.IndexOf(ActiveTab!) : 0;

        foreach (var tab in toDelete)
            Tabs.Remove(tab);

        NoteTab? focusTarget = wasActive ? GetFocusCascadeTarget(activeOriginalIndex) : null;
        return (toDelete, originalIndexes, focusTarget);
    }

    /// <summary>
    /// Restores previously deleted tabs to their original positions.
    /// </summary>
    internal void RestoreTabs(List<NoteTab> tabs, List<int> originalIndexes)
    {
        var pairs = tabs.Zip(originalIndexes, (tab, idx) => (tab, idx))
                        .OrderBy(p => p.idx)
                        .ToList();

        int pinnedCount = Tabs.Count(t => t.Pinned);
        foreach (var (tab, originalIndex) in pairs)
        {
            // Pin membership may have changed while the undo toast was visible.
            int insertAt = tab.Pinned ? Math.Min(originalIndex, pinnedCount)
                : Math.Clamp(originalIndex, pinnedCount, Tabs.Count);
            Tabs.Insert(insertAt, tab);
            if (tab.Pinned) pinnedCount++;
        }
    }

    /// <summary>
    /// Startup cleanup, done in memory so the first tab load never waits on a DELETE: splits the
    /// loaded notes into those to show and the empty (whitespace-only) unpinned ones to delete in
    /// the background. If every note is empty, the first one is kept (it becomes the selected tab)
    /// rather than deleting it and then inserting a brand-new empty tab.
    /// </summary>
    internal static (List<NoteTab> Keep, List<NoteTab> Empty) SplitEmptyStartupNotes(IReadOnlyList<NoteTab> notes)
    {
        var keep = new List<NoteTab>(notes.Count);
        var empty = new List<NoteTab>();
        foreach (var note in notes)
        {
            if (note.IsPlaceholder && !note.IsFileBacked && !note.Pinned)
                empty.Add(note);
            else
                keep.Add(note);
        }

        if (keep.Count == 0 && empty.Count > 0)
        {
            keep.Add(empty[0]);
            empty.RemoveAt(0);
        }

        return (keep, empty);
    }

    /// <summary>
    /// Reconciles a tab reload from the database with the tabs already in memory. Database rows
    /// decide which tabs exist and their order; a row whose tab is already loaded reuses that
    /// in-memory object (its content, caret and identity are fresher than the row), taking only
    /// Pinned/SortOrder from the database. Rows in <paramref name="excludedIds"/> (soft-deleted,
    /// awaiting commit) are skipped. In-memory tabs that never persisted (id &lt;= 0) are kept:
    /// pinned ones at the end of the pinned zone, unpinned ones at the end.
    /// </summary>
    internal static List<NoteTab> MergeReloadedTabs(
        IReadOnlyList<NoteTab> current, IReadOnlyList<NoteTab> fromDb, IReadOnlySet<long> excludedIds)
    {
        var byId = new Dictionary<long, NoteTab>();
        foreach (var tab in current)
        {
            if (tab.Id > 0) byId.TryAdd(tab.Id, tab);
        }

        var merged = new List<NoteTab>(fromDb.Count);
        foreach (var row in fromDb)
        {
            if (excludedIds.Contains(row.Id)) continue;
            if (byId.TryGetValue(row.Id, out var existing))
            {
                existing.Pinned = row.Pinned;
                existing.SortOrder = row.SortOrder;
                merged.Add(existing);
            }
            else
            {
                merged.Add(row);
            }
        }

        var unsaved = current.Where(t => t.Id <= 0).ToList();
        if (unsaved.Count > 0)
        {
            int pinnedEnd = merged.FindLastIndex(t => t.Pinned) + 1;
            merged.InsertRange(pinnedEnd, unsaved.Where(t => t.Pinned));
            merged.AddRange(unsaved.Where(t => !t.Pinned));
        }

        return merged;
    }

    /// <summary>
    /// Focus cascade after deleting the active tab:
    /// 1. First visible tab at or below the deleted position
    /// 2. Last visible tab (if no tab below)
    /// 3. Null if no visible tabs exist (caller should clear search or create new tab)
    /// </summary>
    internal NoteTab? GetFocusCascadeTarget(int deletedIndex)
    {
        var visible = Tabs.Where(t => MatchesSearch(t)).ToList();
        if (visible.Count == 0) return null;

        // First visible tab whose position >= deletedIndex
        foreach (var t in visible)
        {
            if (Tabs.IndexOf(t) >= deletedIndex)
                return t;
        }

        // Fallback to last visible tab
        return visible[^1];
    }

    internal bool CanUnpinOthers(NoteTab keep) =>
        keep.Pinned && Tabs.Contains(keep) && Tabs.Any(t => t != keep && t.Pinned);

    internal (NoteTab Tab, int SortOrder)[] PlanUnpinOthers(NoteTab keep)
    {
        if (!CanUnpinOthers(keep)) return [];

        // Existing unpinned tabs can have negative sort orders. Prepend the former pins
        // in sidebar order without renumbering or rewriting any unrelated notes.
        var others = Tabs.Where(t => t != keep && t.Pinned).ToArray();
        int first = Tabs.Where(t => !t.Pinned).Select(t => t.SortOrder).DefaultIfEmpty().Min() - others.Length;
        return others.Select((tab, index) => (tab, first + index)).ToArray();
    }

    internal void ApplyUnpinOthers(NoteTab keep, (NoteTab Tab, int SortOrder)[] changes, DateTime updatedAt)
    {
        foreach (var (tab, order) in changes)
        {
            tab.Pinned = false;
            tab.SortOrder = order;
            tab.UpdatedAt = updatedAt;
        }
        int index = Tabs.IndexOf(keep);
        if (index > 0) Tabs.Move(index, 0);
    }

    /// <summary>
    /// Re-sorts the collection after toggling a tab's pin state.
    /// When <paramref name="justToggled"/> is provided, places it at the top of its group
    /// (pinned tabs → top of pinned group; unpinned tabs → top of unpinned group).
    /// When <paramref name="justToggled"/> is null, falls back to sorting both groups by SortOrder.
    /// Reassigns sort_order values to match new positions.
    /// </summary>
    internal void ReorderAfterPinToggle(NoteTab? justToggled = null)
    {
        var pinned = Tabs.Where(t => t.Pinned).ToList();
        var unpinned = Tabs.Where(t => !t.Pinned).ToList();

        if (justToggled is not null)
        {
            if (justToggled.Pinned)
            {
                pinned.Remove(justToggled);
                pinned.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
                pinned.Insert(0, justToggled);
                unpinned.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
            }
            else
            {
                unpinned.Remove(justToggled);
                unpinned.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
                unpinned.Insert(0, justToggled);
                pinned.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
            }
        }
        else
        {
            pinned.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
            unpinned.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
        }

        Tabs.Clear();
        foreach (var t in pinned) Tabs.Add(t);
        foreach (var t in unpinned) Tabs.Add(t);

        for (int i = 0; i < Tabs.Count; i++)
            Tabs[i].SortOrder = i;
    }

    /// <summary>
    /// Computes insert position and sort_order for cloning a tab.
    /// Clone goes immediately after the source. Shifts subsequent sort_orders.
    /// </summary>
    internal (int insertIndex, int sortOrder) GetClonePosition(NoteTab source)
    {
        int newSortOrder = source.SortOrder + 1;

        // Shift sort_order of tabs at or after the clone position
        foreach (var tab in Tabs.Where(t => t.SortOrder >= newSortOrder))
            tab.SortOrder++;

        int insertIndex = Tabs.IndexOf(source) + 1;
        return (insertIndex, newSortOrder);
    }

    // ─── Tab Reorder ────────────────────────────────────────────────────

    /// <summary>
    /// Moves a tab from oldIndex to newIndex in the collection, respecting pin zones.
    /// Adjusts for removal-shift (when moving forward, target index decrements by 1).
    /// Reassigns SortOrder values to match new positions.
    /// Returns true if the move was performed.
    /// </summary>
    internal bool MoveTab(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= Tabs.Count) return false;
        if (newIndex < 0 || newIndex > Tabs.Count) return false;
        if (oldIndex == newIndex) return false;

        var tab = Tabs[oldIndex];

        // Pin-zone enforcement: can't move pinned into unpinned zone or vice versa
        int targetCheckIndex = newIndex > oldIndex ? newIndex - 1 : newIndex;
        if (targetCheckIndex >= 0 && targetCheckIndex < Tabs.Count)
        {
            var targetZoneTab = Tabs[targetCheckIndex];
            if (targetZoneTab.Pinned != tab.Pinned)
                return false;
        }

        // Adjust for removal shift
        if (newIndex > oldIndex) newIndex--;

        if (oldIndex == newIndex) return false;

        Tabs.Move(oldIndex, newIndex);

        // Reassign sort_order to match new positions
        for (int i = 0; i < Tabs.Count; i++)
            Tabs[i].SortOrder = i;

        return true;
    }

    // ─── Find Engine ────────────────────────────────────────────────────

    /// <summary>
    /// Finds all occurrences of <paramref name="query"/> in <paramref name="content"/>.
    /// Returns a list of starting indices. Non-overlapping matches only.
    /// Default behavior is case-insensitive with no word-boundary enforcement.
    /// </summary>
    internal static List<int> FindAllMatches(string content, string query, bool caseSensitive = false, bool wholeWord = false)
    {
        var matches = new List<int>();
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(content))
            return matches;

        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var contentSpan = content.AsSpan();
        var querySpan = query.AsSpan();
        int queryLen = query.Length;

        int offset = 0;
        while (offset < contentSpan.Length)
        {
            int rel = contentSpan[offset..].IndexOf(querySpan, comparison);
            if (rel < 0) break;
            int index = offset + rel;

            var accepted = !wholeWord || IsWholeWordMatch(contentSpan, index, queryLen);
            if (accepted)
                matches.Add(index);

            // Only accepted matches consume the full span for replacement.
            offset = index + (accepted ? queryLen : 1);
        }
        return matches;
    }

    /// <summary>
    /// Tests whether a match at <paramref name="matchIndex"/> of <paramref name="matchLength"/> characters
    /// in <paramref name="content"/> falls on word boundaries (non-alphanumeric or string edge on both sides).
    /// </summary>
    private static bool IsWholeWordMatch(ReadOnlySpan<char> content, int matchIndex, int matchLength)
    {
        bool startOk = matchIndex == 0 || !char.IsLetterOrDigit(content[matchIndex - 1]);
        bool endOk = (matchIndex + matchLength) >= content.Length || !char.IsLetterOrDigit(content[matchIndex + matchLength]);
        return startOk && endOk;
    }

    /// <summary>
    /// Replaces all occurrences of <paramref name="query"/> in <paramref name="content"/> with
    /// <paramref name="replacement"/>. Supports case-sensitive and whole-word options.
    /// Returns the new content and the number of replacements made.
    /// </summary>
    internal static (string NewContent, int Count) ReplaceAll(string content, string query, string replacement, bool caseSensitive = false, bool wholeWord = false)
    {
        var positions = FindAllMatches(content, query, caseSensitive, wholeWord);
        if (positions.Count == 0)
            return (content, 0);

        // Build result by iterating forward through positions
        var sb = new System.Text.StringBuilder(content.Length);
        var contentSpan = content.AsSpan();
        int lastEnd = 0;
        foreach (int pos in positions)
        {
            sb.Append(contentSpan.Slice(lastEnd, pos - lastEnd));
            sb.Append(replacement);
            lastEnd = pos + query.Length;
        }
        sb.Append(contentSpan[lastEnd..]);

        return (sb.ToString(), positions.Count);
    }

    /// <summary>
    /// Replaces the match at the given index with <paramref name="replacement"/>.
    /// Simple string surgery: content[..matchIndex] + replacement + content[(matchIndex + queryLength)..].
    /// </summary>
    internal static string ReplaceSingle(string content, int matchIndex, int queryLength, string replacement)
    {
        var sb = new System.Text.StringBuilder(content.Length - queryLength + replacement.Length);
        sb.Append(content.AsSpan(0, matchIndex));
        sb.Append(replacement);
        sb.Append(content.AsSpan(matchIndex + queryLength));
        return sb.ToString();
    }

    /// <summary>
    /// Cycles a match index forward or backward with wrapping.
    /// Returns -1 if total is 0.
    /// </summary>
    internal static int CycleIndex(int current, int total, bool forward)
    {
        if (total == 0) return -1;
        return forward
            ? (current + 1) % total
            : (current - 1 + total) % total;
    }

    /// <summary>
    /// Formats the find bar count text (e.g. "1/5" or "No matches").
    /// </summary>
    internal static string FormatFindCountText(int currentIndex, int totalMatches)
    {
        return totalMatches > 0
            ? $"{currentIndex + 1}/{totalMatches}"
            : Strings.Find_NoMatches;
    }

    // ─── Font Size ──────────────────────────────────────────────────────

    internal const int FontSizeMin = 8;
    internal const int FontSizeMax = 32;
    internal const int FontSizeDefault = 13;

    /// <summary>
    /// Parses a stored font size preference string, clamping to [8, 32].
    /// Returns 13 (default) if the value is null, empty, or non-numeric.
    /// </summary>
    internal static int ParseFontSize(string? saved) =>
        int.TryParse(saved, out var fs) ? Math.Clamp(fs, FontSizeMin, FontSizeMax) : FontSizeDefault;

    /// <summary>
    /// Computes a new font size by applying a delta, clamped to [8, 32].
    /// </summary>
    internal static int ClampFontSize(int current, int delta) =>
        Math.Clamp(current + delta, FontSizeMin, FontSizeMax);

    // ─── Editor State ───────────────────────────────────────────────────

    private bool _isRestoringContent;

    /// <summary>
    /// True when programmatically setting editor content (suppresses autosave triggers).
    /// Replaces the old _suppressTextChanged field.
    /// </summary>
    public bool IsRestoringContent
    {
        get => _isRestoringContent;
        set => SetProperty(ref _isRestoringContent, value);
    }

    /// <summary>
    /// Saves current editor state to the active tab model before switching away.
    /// Returns false if there's no active tab.
    /// </summary>
    internal bool SaveEditorStateToTab(string editorContent, int caretIndex, int scrollOffset)
    {
        if (ActiveTab is null) return false;

        bool contentChanged = ActiveTab.Content != editorContent;
        ActiveTab.Content = editorContent;
        ActiveTab.CursorPosition = caretIndex;
        ActiveTab.EditorScrollOffset = scrollOffset;
        if (contentChanged)
            ActiveTab.UpdatedAt = DateTime.Now;

        return contentChanged;
    }

    /// <summary>
    /// Generates a default filename for Save As.
    /// Priority: tab name → first 45 chars of content → "JoJot note YYYY-MM-DD".
    /// </summary>
    internal static string GetDefaultFilename(NoteTab tab)
    {
        if (!string.IsNullOrWhiteSpace(tab.Name))
            return SanitizeFilename(tab.Name) + ".txt";

        if (!string.IsNullOrWhiteSpace(tab.Content))
        {
            string preview = tab.Content.Trim();
            if (preview.Length > 45)
                preview = preview[..45];
            return SanitizeFilename(preview) + ".txt";
        }

        return string.Format(Strings.Title_DefaultFilename, DateTime.Now.ToString("yyyy-MM-dd"));
    }

    /// <summary>
    /// Removes characters illegal in Windows filenames.
    /// </summary>
    internal static string SanitizeFilename(string name)
    {
        char[] invalid = System.IO.Path.GetInvalidFileNameChars();
        var sanitized = new System.Text.StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (Array.IndexOf(invalid, c) < 0)
                sanitized.Append(c);
            else
                sanitized.Append('_');
        }
        while (sanitized.Length > 0 && sanitized[sanitized.Length - 1] is '.' or ' ')
            sanitized.Length--;
        return sanitized.Length == 0 ? Strings.Title_DefaultFilenameFallback : sanitized.ToString();
    }

    private void OnTabsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(FilteredTabs));
    }

    // ─── Panel State ────────────────────────────────────────────────────

    private bool _isPreferencesOpen;
    private bool _isCleanupOpen;
    private bool _isRecoveryOpen;
    private bool _isHelpOpen;
    private bool _isFindPanelOpen;

    /// <summary>
    /// Whether the preferences side panel is open.
    /// </summary>
    public bool IsPreferencesOpen
    {
        get => _isPreferencesOpen;
        set => SetProperty(ref _isPreferencesOpen, value);
    }

    /// <summary>
    /// Whether the cleanup side panel is open.
    /// </summary>
    public bool IsCleanupOpen
    {
        get => _isCleanupOpen;
        set => SetProperty(ref _isCleanupOpen, value);
    }

    /// <summary>
    /// Whether the recovery side panel is open.
    /// </summary>
    public bool IsRecoveryOpen
    {
        get => _isRecoveryOpen;
        set => SetProperty(ref _isRecoveryOpen, value);
    }

    /// <summary>
    /// Whether the help overlay is visible.
    /// </summary>
    public bool IsHelpOpen
    {
        get => _isHelpOpen;
        set => SetProperty(ref _isHelpOpen, value);
    }

    /// <summary>
    /// Whether the find/replace side panel is open.
    /// </summary>
    public bool IsFindPanelOpen
    {
        get => _isFindPanelOpen;
        set => SetProperty(ref _isFindPanelOpen, value);
    }

    /// <summary>
    /// Closes all side panels (preferences, cleanup, recovery, find).
    /// Help overlay is not a side panel and is excluded.
    /// </summary>
    internal void CloseAllSidePanels()
    {
        IsPreferencesOpen = false;
        IsCleanupOpen = false;
        IsRecoveryOpen = false;
        IsFindPanelOpen = false;
    }

    // ─── Cleanup Logic ──────────────────────────────────────────────────

    /// <summary>
    /// Computes the cutoff DateTime for cleanup filtering.
    /// Returns null if age is less than 1.
    /// </summary>
    /// <param name="age">Number of time units.</param>
    /// <param name="unitIndex">0=days, 1=hours, 2=weeks, 3=months.</param>
    /// <param name="now">Current time (pass DateTime.Now; explicit for testability).</param>
    internal static DateTime? GetCleanupCutoffDate(int age, int unitIndex, DateTime now)
    {
        if (age < 1) return null;

        var span = unitIndex switch
        {
            0 => TimeSpan.FromDays(age),        // days
            1 => TimeSpan.FromHours(age),       // hours
            2 => TimeSpan.FromDays(age * 7),    // weeks
            3 => TimeSpan.FromDays(age * 30),   // months (approximate)
            _ => TimeSpan.FromDays(age)
        };

        return now - span;
    }

    /// <summary>
    /// Returns tabs matching the cleanup filter criteria.
    /// </summary>
    internal List<NoteTab> GetCleanupCandidates(DateTime cutoff, bool includePinned)
    {
        return Tabs
            .Where(t => t.UpdatedAt < cutoff && (includePinned || !t.Pinned))
            .ToList();
    }

    /// <summary>
    /// Extracts a ~50 char content excerpt for cleanup preview rows.
    /// Returns empty if tab has no custom name (DisplayLabel already shows content).
    /// </summary>
    internal static string GetCleanupExcerpt(NoteTab tab)
    {
        if (string.IsNullOrWhiteSpace(tab.Content) || string.IsNullOrWhiteSpace(tab.Name))
            return "";

        // Single-pass: trim leading whitespace, replace newlines, cap at 50 chars
        var span = tab.Content.AsSpan().TrimStart();
        int limit = Math.Min(span.Length, 50);
        var sb = new System.Text.StringBuilder(limit + 3);
        for (int i = 0; i < limit; i++)
        {
            char c = span[i];
            sb.Append(c is '\n' or '\r' ? ' ' : c);
        }
        if (span.Length > 50) sb.Append("...");
        return sb.ToString();
    }

    // ─── Desktop Drag State ─────────────────────────────────────────────

    private bool _isDragOverlayActive;
    private string? _dragFromDesktopGuid;
    private string? _dragToDesktopGuid;
    private string? _dragToDesktopName;
    private bool _isMisplaced;

    /// <summary>
    /// Whether the drag resolution overlay is currently showing.
    /// </summary>
    public bool IsDragOverlayActive
    {
        get => _isDragOverlayActive;
        set => SetProperty(ref _isDragOverlayActive, value);
    }

    /// <summary>
    /// Origin desktop GUID when a window drag is in progress.
    /// </summary>
    public string? DragFromDesktopGuid
    {
        get => _dragFromDesktopGuid;
        set => SetProperty(ref _dragFromDesktopGuid, value);
    }

    /// <summary>
    /// Target desktop GUID when a window drag is in progress.
    /// </summary>
    public string? DragToDesktopGuid
    {
        get => _dragToDesktopGuid;
        set => SetProperty(ref _dragToDesktopGuid, value);
    }

    /// <summary>
    /// Target desktop display name when a window drag is in progress.
    /// </summary>
    public string? DragToDesktopName
    {
        get => _dragToDesktopName;
        set => SetProperty(ref _dragToDesktopName, value);
    }

    /// <summary>
    /// Whether this window's stored desktop GUID doesn't match where it's currently located.
    /// </summary>
    public bool IsMisplaced
    {
        get => _isMisplaced;
        set => SetProperty(ref _isMisplaced, value);
    }

    /// <summary>
    /// Actions the UI should take when a window drag is detected.
    /// </summary>
    internal enum DragAction
    {
        /// <summary>Window moved back to original desktop — dismiss overlay.</summary>
        Dismiss,
        /// <summary>Same target as current — do nothing.</summary>
        NoOp,
        /// <summary>Different target while overlay is already showing — update in place.</summary>
        UpdateTarget,
        /// <summary>First drag detection — show overlay.</summary>
        ShowNew
    }

    /// <summary>
    /// Evaluates what action to take when a window drag to a new desktop is detected.
    /// Pure logic — no side effects.
    /// </summary>
    internal DragAction EvaluateDrag(string toGuid)
    {
        if (IsDragOverlayActive)
        {
            if (toGuid.Equals(DragFromDesktopGuid, StringComparison.OrdinalIgnoreCase))
                return DragAction.Dismiss;
            if (toGuid.Equals(DragToDesktopGuid, StringComparison.OrdinalIgnoreCase))
                return DragAction.NoOp;
            return DragAction.UpdateTarget;
        }
        return DragAction.ShowNew;
    }

    /// <summary>
    /// Sets initial drag state when a new drag begins.
    /// </summary>
    internal void BeginDrag(string fromGuid, string toGuid, string toName)
    {
        IsDragOverlayActive = true;
        DragFromDesktopGuid = fromGuid;
        DragToDesktopGuid = toGuid;
        DragToDesktopName = toName;
    }

    /// <summary>
    /// Updates the drag target when the window is moved to a different desktop
    /// while the overlay is already showing.
    /// </summary>
    internal void UpdateDragTarget(string toGuid, string toName)
    {
        DragToDesktopGuid = toGuid;
        DragToDesktopName = toName;
    }

    /// <summary>
    /// Clears all drag state after resolution (keep/merge/cancel/dismiss).
    /// </summary>
    internal void ResetDragState()
    {
        IsDragOverlayActive = false;
        DragFromDesktopGuid = null;
        DragToDesktopGuid = null;
        DragToDesktopName = null;
    }

    /// <summary>
    /// Tests whether this window is on a different desktop than expected.
    /// </summary>
    internal bool IsMisplacedOnDesktop(string currentDesktopGuid)
    {
        return !currentDesktopGuid.Equals(DesktopGuid, StringComparison.OrdinalIgnoreCase);
    }
}
