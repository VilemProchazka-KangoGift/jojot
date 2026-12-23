using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using JoJot.Models;
using JoJot.Services;
using JoJot.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed partial class MainWindowTests
{
    [AvaloniaFact]
    public async Task UnpinOthersKeepsTheContextTabPinnedAndPreservesTheActiveEditorAndOrder()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var list = Find<ListBox>(window, "NoteList");
        var editor = Find<TextBox>(window, "Editor");
        var active = Assert.IsType<NoteTab>(list.SelectedItem);
        editor.Text = "active note";
        await window.FlushWindowAsync();
        MenuItem? Command(NoteTab tab) => window.BuildTabContextMenu(tab).Items.OfType<MenuItem>()
            .SingleOrDefault(item => Equals(item.Header, JoJot.Resources.Strings.Ctx_UnpinOthers));
        Assert.Null(Command(active));

        Click(Find<Button>(window, "PinButton"));
        await WaitForAsync(() => active.Pinned && editor.IsEffectivelyEnabled, "first pin");
        Assert.False(Assert.IsType<MenuItem>(Command(active)).IsEnabled);
        var keepId = await NoteStore.InsertNoteAsync(window.DesktopGuid, "Keep", "context note", true, 1);
        var lastId = await NoteStore.InsertNoteAsync(window.DesktopGuid, "Last", "last pin", true, 2);
        var normalId = await NoteStore.InsertNoteAsync(window.DesktopGuid, "Normal", "ordinary", false, -5);
        await window.ReloadNotesAsync();
        var keep = list.Items.OfType<NoteTab>().Single(n => n.Id == keepId);
        var command = Assert.IsType<MenuItem>(Command(keep));
        Assert.True(command.IsEnabled);
        editor.Text = "pending edit";
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, command));
        await WaitForAsync(() => !active.Pinned && editor.IsEffectivelyEnabled, "other pins cleared");

        Assert.Same(active, list.SelectedItem);
        Assert.Equal("pending edit", editor.Text);
        Assert.True(active.ShowUnpinnedSeparator);
        Assert.Null(Command(active));
        Assert.False(Assert.IsType<MenuItem>(Command(keep)).IsEnabled);
        long[] expected = [keepId, active.Id, lastId, normalId];
        Assert.Equal(expected, list.Items.OfType<NoteTab>().Select(n => n.Id));
        await window.FlushWindowAsync();
        var saved = await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid);
        Assert.Equal(expected, saved.Select(n => n.Id));
        Assert.Equal(keepId, Assert.Single(saved, n => n.Pinned).Id);
        Assert.Equal("context note", saved[0].Content);
        Assert.Equal("pending edit", saved[1].Content);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalEditSurvivesDirectSave(bool reopen)
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var path = Path.Combine(fixture.Directory, "shared.txt");
        await File.WriteAllTextAsync(path, "first");
        await window.ImportPathsAsync([path]);
        var editor = Find<TextBox>(window, "Editor");
        editor.Text = "local";
        await window.FlushWindowAsync();
        await File.WriteAllTextAsync(path, "external");
        if (reopen)
        {
            window.Close();
            await WaitForAsync(() => !window.IsVisible, "closed");
            window = fixture.Open();
            await window.Ready;
            editor = Find<TextBox>(window, "Editor");
        }
        Assert.Equal("local", editor.Text);
        Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await WaitForAsync(() => editor.IsEffectivelyEnabled, "save finished");
        Assert.Equal("external", await File.ReadAllTextAsync(path));
        Assert.Contains("Save As", Find<TextBlock>(window, "ToastText").Text);
        Assert.Equal("local", editor.Text);
    }

    [AvaloniaFact]
    public async Task UnpinOthersRollsBackWhenAPinMovedToAnotherDesktop()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var desktop = window.DesktopGuid;
        var first = await NoteStore.InsertNoteAsync(desktop, "First", "a", true, 5);
        var moved = await NoteStore.InsertNoteAsync("elsewhere", "Moved", "b", true, 6);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NoteStore.UnpinNotesAsync(desktop, [(first, 0), (moved, 1)], DatabaseCore.Clock.Now));
        var original = Assert.Single(await NoteStore.GetNotesForDesktopAsync(desktop), n => n.Id == first);
        Assert.True(original.Pinned);
        Assert.Equal(5, original.SortOrder);
        Assert.True(Assert.Single(await NoteStore.GetNotesForDesktopAsync("elsewhere")).Pinned);
    }

    [AvaloniaFact]
    public async Task DeleteBelowPreservesHiddenSearchResults()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var list = Find<ListBox>(window, "NoteList");
        var editor = Find<TextBox>(window, "Editor");
        editor.Text = "match A";
        await window.FlushWindowAsync();
        var hidden = await NoteStore.InsertNoteAsync(window.DesktopGuid, "Hidden", "private B", false, 10);
        var visible = await NoteStore.InsertNoteAsync(window.DesktopGuid, "match C", "match C", false, 11);
        await window.ReloadNotesAsync();
        Find<TextBox>(window, "SearchBox").Text = "match";
        await WaitForAsync(() => list.ItemCount == 2, "filtered to A and C");
        window.UpdateLayout();
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.Equal("match A", Assert.IsType<NoteTab>(row.DataContext).Content);
        var item = window.CreateDeleteBelowItem(Assert.IsType<NoteTab>(row.DataContext));
        Assert.Equal(JoJot.Resources.Strings.Ctx_DeleteAllBelow, item.Header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        await WaitForAsync(() => list.ItemCount == 1 && editor.IsEffectivelyEnabled, "deletion");
        await window.FlushWindowAsync();
        var remaining = await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid);
        Assert.DoesNotContain(remaining, n => n.Id == visible);
        Assert.Contains(remaining, n => n.Id == hidden);
    }

    [AvaloniaFact]
    public async Task EmptiedFileDraftSurvivesRestart()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        Find<TextBox>(window, "Editor").Text = "keep";
        await window.FlushWindowAsync();
        var path = Path.Combine(fixture.Directory, "sample.txt");
        await File.WriteAllTextAsync(path, "meaningful file");
        await window.ImportPathsAsync([path]);
        var note = Assert.IsType<NoteTab>(Find<ListBox>(window, "NoteList").SelectedItem);
        Assert.Equal(path, note.FilePath);
        Find<TextBox>(window, "Editor").Text = "";
        await window.FlushWindowAsync();
        Assert.True(note.HasUnsavedFileChanges);
        window.Close();
        await WaitForAsync(() => !window.IsVisible, "closed");
        window = fixture.Open();
        await window.Ready;
        var restored = Assert.Single(Find<ListBox>(window, "NoteList").Items.OfType<NoteTab>(), n => n.Id == note.Id);
        Assert.Equal(path, restored.FilePath);
        Assert.Equal("", restored.Content);
        Assert.Equal("meaningful file", await File.ReadAllTextAsync(path));
    }


    [AvaloniaFact]
    public async Task FailedCountCannotDeleteOrphanNotes()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await SessionStore.CreateSessionAsync("offscreen", "Old desktop", 9);
        var id = await NoteStore.InsertNoteAsync("offscreen", "Pin", "important", true, 0);
        Assert.Equal("important", ReadContent(fixture.Directory, id));
        int calls = 0;
        await DatabaseCore.RunOnDbThreadAsync(() =>
        {
            using var cmd = DatabaseCore.CreateCommand("SELECT 1");
            cmd.Connection!.CreateFunction<long>("count", () => { calls++; throw new InvalidOperationException("Simulated unavailable count"); });
            return Task.CompletedTask;
        });
        await Assert.ThrowsAsync<SqliteException>(() => Platform.DesktopSessionMatcher.MatchAsync([new("default", "Default", 0)]));
        Assert.True(calls > 0);
        Assert.Equal("important", ReadContent(fixture.Directory, id));
    }

    [AvaloniaFact]
    public async Task NewerSchemaIsNeverRestamped()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await DatabaseCore.ExecuteNonQueryAsync("PRAGMA user_version=3;");
        Assert.Equal(3, await DatabaseCore.GetUserVersionAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => DatabaseCore.EnsureSchemaAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => DatabaseCore.RunPendingMigrationsAsync());
        Assert.Equal(3, await DatabaseCore.GetUserVersionAsync());
    }

    [AvaloniaFact]
    public async Task UndoAfterPinPreservesPinnedPrefixAndPersistedOrder()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var list = Find<ListBox>(window, "NoteList");
        var a = Assert.IsType<NoteTab>(list.SelectedItem);
        Find<TextBox>(window, "Editor").Text = "A";
        await window.FlushWindowAsync();
        await NoteStore.InsertNoteAsync(window.DesktopGuid, "B", "B", false, 10);
        await NoteStore.InsertNoteAsync(window.DesktopGuid, "C", "C", false, 11);
        await window.ReloadNotesAsync();
        Assert.Same(a, list.Items[0]);
        await window.DeleteNotesWithUndoAsync([a]);
        var b = Assert.IsType<NoteTab>(list.SelectedItem);
        Assert.Equal("B", b.Name);
        var pin = Find<Button>(window, "PinButton");
        Click(pin);
        await WaitForAsync(() => b.Pinned && pin.IsEffectivelyEnabled, "pinned B");
        Click(Find<Button>(window, "UndoToastButton"));
        Assert.Equal(3, list.ItemCount);
        await WaitForAsync(() => pin.IsEffectivelyEnabled, "restore saved");
        Assert.Same(b, list.Items[0]);
        Assert.Equal(new[] { b.Id, a.Id }, (await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid)).Take(2).Select(n => n.Id));
        window.RequestNewTab();
        await WaitForAsync(() => list.ItemCount == 4 && list.SelectedIndex == 1, "new tab follows pins");
    }

    [AvaloniaFact]
    public async Task RenamingAnOldNoteExcludesItFromCleanup()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var id = await NoteStore.InsertNoteAsync(window.DesktopGuid, "old", "contents", false, 10);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@time WHERE id=@id", ("@time", DateTime.Now.AddDays(-14)), ("@id", id));
        await window.ReloadNotesAsync();
        var tab = Find<ListBox>(window, "NoteList").Items.OfType<NoteTab>().Single(n => n.Id == id);
        var cutoff = DateTime.Now.AddDays(-7);
        Assert.True(tab.UpdatedAt < cutoff);
        await window.RenameNoteAsync(tab, "new title");
        var stored = (await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid)).Single(n => n.Id == id);
        Assert.True(stored.UpdatedAt > cutoff);
        Assert.Empty(MainWindowViewModel.GetTabCleanupCandidates([tab], cutoff, false));
    }

    [AvaloniaFact]
    public async Task MissingNoteRecoversDraftAndUndoWithoutBlockingNewTabOrClose()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var list = Find<ListBox>(window, "NoteList");
        var tab = Assert.IsType<NoteTab>(list.SelectedItem);
        var oldId = tab.Id;
        var stack = UndoManager.Instance.GetOrCreateStack(oldId);
        await NoteStore.DeleteNotesAsync([oldId]);
        Find<TextBox>(window, "Editor").Text = "unsaved draft";
        await window.FlushWindowAsync();
        Assert.NotEqual(oldId, tab.Id);
        Assert.Same(stack, UndoManager.Instance.GetStack(tab.Id));
        Assert.Equal("unsaved draft", ReadContent(fixture.Directory, tab.Id));
        window.RequestNewTab();
        await WaitForAsync(() => list.ItemCount == 2, "new tab after recovery");
        window.Close();
        await WaitForAsync(() => !window.IsVisible, "close after recovery");
    }

    [AvaloniaFact]
    public async Task ShrunkDraftCanOverwriteLargeOriginalAfterRestart()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var note = Assert.IsType<NoteTab>(Find<ListBox>(window, "NoteList").SelectedItem);
        var path = Path.Combine(fixture.Directory, "large.txt");
        Find<TextBox>(window, "Editor").Text = new string('a', TextNoteFiles.ImportLimit + 1);
        await window.FlushWindowAsync();
        await window.SaveNoteToPathCoreAsync(note, path);
        Find<TextBox>(window, "Editor").Text = "tiny";
        await window.FlushWindowAsync();
        window.Close();
        await WaitForAsync(() => !window.IsVisible, "closed");
        window = fixture.Open();
        await window.Ready;
        var editor = Find<TextBox>(window, "Editor");
        Assert.Equal("tiny", editor.Text);
        Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await WaitForAsync(() => editor.IsEffectivelyEnabled, "saved");
        Assert.Equal("tiny", await File.ReadAllTextAsync(path));
    }

    [AvaloniaFact]
    public async Task FailedVersionInsertRollsBackWholeImportAndRetryDoesNotDuplicate()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var files = new[] { "one.txt", "two.txt" }.Select(name => Path.Combine(fixture.Directory, name)).ToArray();
        foreach (var path in files) await File.WriteAllTextAsync(path, "content");
        await DatabaseCore.ExecuteNonQueryAsync("""
            CREATE TEMP TRIGGER fail_second BEFORE INSERT ON preferences
            WHEN NEW.key GLOB 'file_version_*' AND EXISTS (SELECT 1 FROM preferences WHERE key GLOB 'file_version_*')
            BEGIN SELECT RAISE(ABORT, 'second version failed'); END;
            """);
        await window.ImportPathsAsync(files);
        Assert.DoesNotContain(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid), note => note.IsFileBacked);
        Assert.DoesNotContain(Find<ListBox>(window, "NoteList").Items.OfType<NoteTab>(), note => note.IsFileBacked);
        await DatabaseCore.ExecuteNonQueryAsync("DROP TRIGGER fail_second");
        await window.ImportPathsAsync(files);
        var stored = await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid);
        Assert.Equal(files, stored.Where(note => note.IsFileBacked).Select(note => note.FilePath));
    }

    [AvaloniaFact]
    public async Task SaveAsRefreshesCleanupAgeAndRetiresObsoleteVersions()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var id = await NoteStore.InsertNoteAsync(window.DesktopGuid, "old", "contents", false, 10);
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@time WHERE id=@id", ("@time", DateTime.Now.AddDays(-14)), ("@id", id));
        await window.ReloadNotesAsync();
        var tab = Find<ListBox>(window, "NoteList").Items.OfType<NoteTab>().Single(n => n.Id == id);
        var first = Path.Combine(fixture.Directory, "first.txt");
        var second = Path.Combine(fixture.Directory, "second.txt");
        string KeyFor(string path) => $"file_version_{id}_" +
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)));
        await window.SaveNoteToPathCoreAsync(tab, first);
        var cutoff = DateTime.Now.AddDays(-7);
        Assert.Empty(MainWindowViewModel.GetTabCleanupCandidates([tab], cutoff, false));
        Assert.Empty(await NoteStore.DeleteCleanupNotesAsync([id], window.DesktopGuid, cutoff, true));
        Assert.NotNull(await PreferenceStore.GetPreferenceAsync(KeyFor(first)));
        try { Assert.DoesNotContain(KeyFor(first), (await PreferenceStore.InitializeCacheAsync()).Keys); }
        finally { PreferenceStore.ResetCacheForTests(); }
        await DatabaseCore.ExecuteNonQueryAsync("""
            CREATE TEMP TRIGGER fail_version BEFORE INSERT ON preferences WHEN NEW.key GLOB 'file_version_*'
            BEGIN SELECT RAISE(ABORT, 'version write failed'); END;
            """);
        await Assert.ThrowsAsync<SqliteException>(() => window.SaveNoteToPathCoreAsync(tab, second));
        await DatabaseCore.ExecuteNonQueryAsync("DROP TRIGGER fail_version");
        Assert.Equal(first, (await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid)).Single(n => n.Id == id).FilePath);
        Assert.NotNull(await PreferenceStore.GetPreferenceAsync(KeyFor(first)));
        await window.SaveNoteToPathCoreAsync(tab, second);
        Assert.Null(await PreferenceStore.GetPreferenceAsync(KeyFor(first)));
        Assert.NotNull(await PreferenceStore.GetPreferenceAsync(KeyFor(second)));
        await NoteStore.DeleteNotesAsync([id]);
        Assert.Null(await PreferenceStore.GetPreferenceAsync(KeyFor(second)));
    }

    [AvaloniaFact]
    public async Task ConflictDuringUndoRemainsVisibleWithoutLosingUndo()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var path = Path.Combine(fixture.Directory, "conflict.txt");
        await File.WriteAllTextAsync(path, "original");
        var list = Find<ListBox>(window, "NoteList");
        var other = Assert.IsType<NoteTab>(list.SelectedItem);
        await window.ImportPathsAsync([path]);
        await File.WriteAllTextAsync(path, "external");
        await window.DeleteNotesWithUndoAsync([other]);
        var editor = Find<TextBox>(window, "Editor");
        Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await WaitForAsync(() => editor.IsEffectivelyEnabled, "save finished");
        var status = Find<TextBlock>(window, "Status");
        Assert.True(status.IsVisible);
        Assert.Contains("Save As", status.Text);
        await DatabaseCore.ExecuteNonQueryAsync("CREATE TEMP TRIGGER fail_save BEFORE UPDATE OF content ON notes BEGIN SELECT RAISE(ABORT, 'save failed'); END");
        editor.Text = "unsaved draft";
        Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await WaitForAsync(() => editor.IsEffectivelyEnabled, "failed save");
        await DatabaseCore.ExecuteNonQueryAsync("DROP TRIGGER fail_save");
        Assert.True(status.IsVisible);
        Assert.Contains("save failed", status.Text);
        var undo = Find<Button>(window, "UndoToastButton");
        Assert.True(undo.IsEffectivelyVisible);
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForAsync(() => list.ItemCount == 2 && editor.IsEffectivelyEnabled, "undo");
    }

    [AvaloniaFact]
    public async Task ExitFlushWaitsForEveryAcceptedNewTab()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = DatabaseCore.RunOnDbThreadAsync(() => release.Task);
        Task flush;
        try
        {
            window.RequestNewTab("launch one");
            window.RequestNewTab("launch two");
            window.RequestNewTab("launch three");
            Assert.True(window.BlocksSessionEnd);
            flush = window.FlushWindowAsync();
            Assert.False(flush.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await barrier;
        await flush.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(window.BlocksSessionEnd);
        var notes = await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid);
        foreach (var text in new[] { "launch one", "launch two", "launch three" })
            Assert.Contains(notes, note => note.Content == text);
    }

    [AvaloniaFact]
    public async Task CloseAfterBusyCommandPersistsPreviouslyAcceptedNewTab()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = DatabaseCore.RunOnDbThreadAsync(() => release.Task);
        try
        {
            window.RequestNewTab("first launch");
            window.RequestNewTab("queued launch");
            window.Close();
            Assert.True(window.IsClosingForDispatch);
        }
        finally { release.TrySetResult(); }
        await barrier;
        await WaitForAsync(() => !window.IsVisible, "close after queue drained");
        await fixture.Open().Ready;
        var notes = await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid);
        Assert.Contains(notes, note => note.Content == "first launch");
        Assert.Contains(notes, note => note.Content == "queued launch");
    }

    [AvaloniaFact]
    public async Task ClosingOwnerRejectsDispatchUntilFailedCloseReleasesIt()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var previous = MainWindow.SaveWindowGeometryAsync;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        MainWindow.SaveWindowGeometryAsync = _ => release.Task;
        var replayed = false;
        window.CloseFailed += () =>
        {
            if (window.IsClosingForDispatch) return;
            replayed = true;
            window.RequestNewTab("deferred command");
        };
        try
        {
            window.Close();
            Assert.True(window.IsClosingForDispatch);
            release.SetException(new IOException("geometry failure"));
            await WaitForAsync(() => replayed && Find<TextBox>(window, "Editor").Text == "deferred command", "replay on close failure");
            Assert.False(window.IsClosingForDispatch);
        }
        finally { MainWindow.SaveWindowGeometryAsync = previous; }
    }

    [AvaloniaFact]
    public async Task SessionEndWaitsForExternalSaveAndVersionCommit()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var path = Path.Combine(fixture.Directory, "saving.txt");
        await File.WriteAllTextAsync(path, "old");
        await window.ImportPathsAsync([path]);
        var editor = Find<TextBox>(window, "Editor");
        editor.Text = "new";
        await window.FlushWindowAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = DatabaseCore.RunOnDbThreadAsync(() => release.Task);
        try
        {
            Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
            Assert.True(window.BlocksSessionEnd);
        }
        finally { release.TrySetResult(); }
        await barrier;
        await WaitForAsync(() => !window.BlocksSessionEnd, "save finished");
        Assert.Equal("new", await File.ReadAllTextAsync(path));
    }

    [AvaloniaFact]
    public async Task VetoedShutdownCannotUndoAnAlreadyCommittedDeletion()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var note = Assert.IsType<NoteTab>(Find<ListBox>(window, "NoteList").SelectedItem);
        Find<TextBox>(window, "Editor").Text = "delete me";
        await window.DeleteNotesWithUndoAsync([note]);
        var undo = Find<Button>(window, "UndoToastButton");
        Assert.True(undo.IsEffectivelyVisible);
        window.FlushForOsShutdown();
        Assert.False(undo.IsEffectivelyVisible);
        Assert.Null(UndoManager.Instance.GetStack(note.Id));
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.DoesNotContain(note, Find<ListBox>(window, "NoteList").Items.OfType<NoteTab>());
        window.Close();
        await WaitForAsync(() => !window.IsVisible, "closed");
        window = fixture.Open();
        await window.Ready;
        Assert.DoesNotContain(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid), item => item.Id == note.Id);
    }

    [AvaloniaFact]
    public async Task ShutdownDuringRecoveryUsesOnlyOneReplacementRow()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var tab = Assert.IsType<NoteTab>(Find<ListBox>(window, "NoteList").SelectedItem);
        await NoteStore.DeleteNotesAsync([tab.Id]);
        var editor = Find<TextBox>(window, "Editor");
        editor.Text = "draft";
        var flush = window.FlushWindowAsync();
        editor.Text = "latest";
        window.FlushForOsShutdown();
        await flush;
        var saved = Assert.Single(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid));
        Assert.Equal(tab.Id, saved.Id);
        Assert.Equal("latest", saved.Content);
    }

    [AvaloniaFact]
    public async Task EmptySessionPruneRechecksAfterInterveningInsert()
    {
        await using var fixture = new WindowFixture();
        await fixture.Open().Ready;
        await SessionStore.CreateSessionAsync("old", "Old", 2);
        Assert.Empty(await NoteStore.GetNoteCountsForDesktopsAsync(["old"]));
        var id = await NoteStore.InsertNoteAsync("old", null, "added", true, 0);
        Assert.False(await SessionStore.TryDeleteEmptySessionAsync("old"));
        Assert.True(await SessionStore.SessionExistsAsync("old"));
        Assert.Equal("added", ReadContent(fixture.Directory, id));
        await NoteStore.DeleteNotesAsync([id]);
        Assert.True(await SessionStore.TryDeleteEmptySessionAsync("old"));
    }

    [AvaloniaFact]
    public async Task LastFailedStartupWindowExitsAndNextLaunchCanOpenStorage()
    {
        await using var fixture = new WindowFixture();
        Directory.CreateDirectory(fixture.Directory);
        using (var held = File.Open(Path.Combine(fixture.Directory, ".experiment-lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var failed = fixture.Open();
            await Assert.ThrowsAnyAsync<IOException>(() => failed.Ready);
            Assert.True(ExperimentApp.ShouldExitAfterClose(failed.Ready, 0));
            Assert.False(ExperimentApp.ShouldExitAfterClose(failed.Ready, 1));
            failed.Close();
            await WaitForAsync(() => !failed.IsVisible, "failed window closed");
        }
        var healthy = fixture.Open();
        await healthy.Ready;
        Assert.False(ExperimentApp.ShouldExitAfterClose(healthy.Ready, 0));
    }

    [AvaloniaFact]
    public async Task SavingAnotherTabCannotAuthorizeAStaleWriter()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var path = Path.Combine(fixture.Directory, "shared.txt");
        await File.WriteAllTextAsync(path, "initial");
        await window.ImportPathsAsync([path]);
        var list = Find<ListBox>(window, "NoteList");
        var first = Assert.IsType<NoteTab>(list.SelectedItem);
        await window.ImportPathsAsync([path]);
        Assert.NotSame(first, list.SelectedItem);
        var editor = Find<TextBox>(window, "Editor");
        editor.Text = "second";
        await window.FlushWindowAsync();
        Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await WaitForAsync(() => editor.IsEffectivelyEnabled && File.ReadAllText(path) == "second", "second tab saved");
        list.SelectedItem = first;
        await WaitForAsync(() => editor.IsEffectivelyEnabled && editor.Text == "initial", "first tab selected");
        editor.Text = "stale";
        await window.FlushWindowAsync();
        Press(window, editor, Key.S, PhysicalKey.S, RawInputModifiers.Control);
        await WaitForAsync(() => editor.IsEffectivelyEnabled, "conflict detected");
        Assert.Equal("second", await File.ReadAllTextAsync(path));
        var alternate = Path.Combine(fixture.Directory, "alternate.txt");
        await window.SaveNoteToPathCoreAsync(first, alternate);
        Assert.Equal("stale", await File.ReadAllTextAsync(alternate));
    }

    [AvaloniaFact]
    public async Task CleanupRechecksPersistedAgePinsAndSessionAtCommit()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var ids = new List<long>();
        foreach (var name in new[] { "old", "renamed", "pinned", "moved" })
        {
            long id = await NoteStore.InsertNoteAsync(window.DesktopGuid, name, "text", false, ids.Count);
            ids.Add(id);
            await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET updated_at=@old WHERE id=@id",
                ("@old", DateTime.Now.AddDays(-14)), ("@id", id));
        }
        await NoteStore.UpdateNoteNameAsync(ids[1], "changed");
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET pinned=1 WHERE id=@id", ("@id", ids[2]));
        await DatabaseCore.ExecuteNonQueryAsync("UPDATE notes SET desktop_guid=@other WHERE id=@id",
            ("@other", "other"), ("@id", ids[3]));
        var removed = await NoteStore.DeleteCleanupNotesAsync(ids, window.DesktopGuid, DateTime.Now.AddDays(-7), true);
        Assert.Equal(ids[0], Assert.Single(removed));
        foreach (var id in ids.Skip(1))
            Assert.Equal("text", ReadContent(fixture.Directory, id));
    }
}
