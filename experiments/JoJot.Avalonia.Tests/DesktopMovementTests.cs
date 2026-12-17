using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using JoJot.Resources;
using JoJot.AvaloniaExperiment.Platform;
using JoJot.Services;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class DesktopMovementTests
{
    [AvaloniaFact]
    public async Task KeepHerePreservesExistingTargetNotesAndClearsPendingMove()
    {
        var oldHasWindow = MainWindow.DesktopHasWindow;
        var oldReparent = MainWindow.DesktopReparent;
        var oldResolved = MainWindow.OrphanSessionResolved;
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            var source = window.DesktopGuid;
            var target = Guid.NewGuid().ToString();
            await SessionStore.CreateSessionAsync(target, "target", 1);
            var existing = await NoteStore.InsertNoteAsync(target, "existing", "destination", true, 0);
            var moved = await NoteStore.InsertNoteAsync(source, "moved", "source", true, -5);
            await window.ReloadNotesAsync();
            MainWindow.DesktopHasWindow = _ => false;
            MainWindow.DesktopReparent = (_, _) => { };
            string? resolved = null;
            MainWindow.OrphanSessionResolved = guid => resolved = guid;
            var resolution = window.ResolveDesktopMoveAsync(0, target);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            Assert.Contains(await PendingMoveStore.GetPendingMovesAsync(), m => m.WindowId == source && m.ToDesktop is null);
            var dialog = Assert.Single(window.OwnedWindows);
            var button = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_KeepHere));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await resolution;
            Assert.Equal(target, window.DesktopGuid);
            Assert.Equal(source, resolved);
            var notes = await NoteStore.GetNotesForDesktopAsync(target);
            Assert.Contains(notes, n => n.Id == existing && n.Pinned && n.Content == "destination");
            Assert.Contains(notes, n => n.Id == moved && n.Pinned && n.Content == "source");
            Assert.True(notes.Single(n => n.Id == moved).SortOrder > notes.Single(n => n.Id == existing).SortOrder);
            Assert.DoesNotContain(await PendingMoveStore.GetPendingMovesAsync(), m => m.WindowId == source);
        }
        finally
        {
            MainWindow.DesktopHasWindow = oldHasWindow;
            MainWindow.DesktopReparent = oldReparent;
            MainWindow.OrphanSessionResolved = oldResolved;
        }
    }
    [AvaloniaFact]
    public async Task OpeningRemoteSessionVerifiesPlacementBeforeAllowingMoveDetection()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var target = Guid.NewGuid().ToString();
        ExperimentApp.Options = ExperimentOptions.Parse(["--data-dir", fixture.Directory]);
        var window = new MainWindow(target);
        var previousRead = MainWindow.ReadWindowDesktop;
        var previousMove = MainWindow.DesktopMoveWindow;
        try
        {
            window.Show();
            await window.Ready;
            var actual = Guid.NewGuid().ToString();
            MainWindow.ReadWindowDesktop = _ => actual;
            MainWindow.DesktopMoveWindow = (_, _) => true;
            window.VerifyNewWindowPlacement(1);
            Assert.True(window.PlacementUnverified);
            window.CheckForDesktopMovement();
            Assert.True(window.PlacementUnverified);
            MainWindow.DesktopMoveWindow = (_, guid) => { actual = guid; return true; };
            window.VerifyNewWindowPlacement(1);
            Assert.False(window.PlacementUnverified);
            Assert.Equal(target, actual);
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
        }
        finally
        {
            MainWindow.ReadWindowDesktop = previousRead;
            MainWindow.DesktopMoveWindow = previousMove;
            window.Close();
            await MainWindowTests.WaitForAsync(() => !window.IsVisible, "remote session closed");
        }
    }

    [AvaloniaFact]
    public async Task MoveRechecksPhysicalDesktopBeforePromptAndBeforeCommit()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = window.DesktopGuid;
        var target = Guid.NewGuid().ToString();
        var other = Guid.NewGuid().ToString();
        var previousRead = MainWindow.ReadWindowDesktop;
        var previousRelease = MainWindow.DesktopReleaseTarget;
        var previousReserve = MainWindow.DesktopReserveTarget;
        try
        {
            var current = source;
            MainWindow.ReadWindowDesktop = _ => current;
            await window.ResolveDesktopMoveAsync(1, target);
            Assert.Empty(window.OwnedWindows);
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
            string? released = null;
            var held = new HashSet<string>();
            MainWindow.DesktopReserveTarget = held.Add;
            MainWindow.DesktopReleaseTarget = id =>
            {
                held.Remove(id);
                if (id != source) released = id;
            };
            current = target;
            var resolution = window.ResolveDesktopMoveAsync(1, target);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            var dialog = Assert.Single(window.OwnedWindows);
            var keep = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_KeepHere));
            current = other;
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await MainWindowTests.WaitForAsync(() => released is not null, "release previous destination");
            Assert.Equal(target, released);
            Assert.Empty(held);
            Assert.True(dialog.IsVisible);
            Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
            current = source;
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await resolution;
            Assert.Equal(source, window.DesktopGuid);
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
            Assert.Empty(await NoteStore.GetNotesForDesktopAsync(target));
            Assert.Empty(await NoteStore.GetNotesForDesktopAsync(other));
        }
        finally
        {
            MainWindow.ReadWindowDesktop = previousRead;
            MainWindow.DesktopReleaseTarget = previousRelease;
            MainWindow.DesktopReserveTarget = previousReserve;
        }
    }

    [AvaloniaFact]
    public async Task UndoDuringMovePreparationKeepsTheRestoredRow()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var note = Assert.IsType<JoJot.Models.NoteTab>(window.FindControl<ListBox>("NoteList")!.SelectedItem);
        window.FindControl<TextBox>("Editor")!.Text = "restore me";
        await window.DeleteNotesWithUndoAsync([note]);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var barrier = DatabaseCore.RunOnDbThreadAsync(() => release.Task);
        var resolution = window.ResolveDesktopMoveAsync(0, Guid.NewGuid().ToString());
        try { window.FindControl<Button>("UndoToastButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        finally { release.TrySetResult(); }
        await barrier;
        await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
        await window.NotifyDesktopMoveTargetAsync(window.DesktopGuid);
        await resolution;
        await window.FlushWindowAsync();
        Assert.Contains(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid), n => n.Id == note.Id && n.Content == "restore me");
    }

    [AvaloniaFact]
    public async Task RetargetAndReturnDismissesPendingMove()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = window.DesktopGuid;
        var first = Guid.NewGuid().ToString();
        var second = Guid.NewGuid().ToString();
        var existing = await NoteStore.InsertNoteAsync(second, "destination", "keep me", true, 0);
        var resolution = window.ResolveDesktopMoveAsync(0, first);
        await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
        await window.NotifyDesktopMoveTargetAsync(second);
        var pending = Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
        Assert.Null(pending.ToDesktop);
        // Emulate WPF App.ShouldRecoverMove and its recovery branch against this marker.
        if (pending.ToDesktop is not null && !pending.FromDesktop.Equals(pending.ToDesktop, StringComparison.OrdinalIgnoreCase))
            await NoteStore.MigrateTabsPreservePinsAsync(pending.ToDesktop, pending.FromDesktop);
        Assert.Contains(await NoteStore.GetNotesForDesktopAsync(second), n => n.Id == existing && n.Pinned && n.Content == "keep me");
        await window.NotifyDesktopMoveTargetAsync(source);
        await resolution;
        Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
    }

    [AvaloniaFact]
    public async Task LostShellAllowsReviewLaterWithoutReopeningDialogOrMovingNotes()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var target = Guid.NewGuid().ToString();
        var previousRead = MainWindow.ReadWindowDesktop;
        var previousMove = MainWindow.DesktopMoveWindow;
        try
        {
            MainWindow.ReadWindowDesktop = _ => target;
            MainWindow.DesktopMoveWindow = (_, _) => false;
            var resolution = window.ResolveDesktopMoveAsync(1, target);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            var dialog = Assert.Single(window.OwnedWindows);
            Button Find(string label) => Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, label));
            MainWindow.ReadWindowDesktop = _ => null;
            var keep = Find(Strings.Drag_KeepHere);
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await MainWindowTests.WaitForAsync(() => keep.IsEnabled, "verification failed");
            Find(Strings.Drag_GoBack).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var later = Find("Review later");
            Assert.True(later.IsVisible);
            later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await resolution;
            MainWindow.ReadWindowDesktop = _ => target;
            await window.ResolveDesktopMoveAsync(1, target);
            Assert.Empty(window.OwnedWindows);
            Assert.False(window.BlocksSessionEnd);
            Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
            Assert.Single(await NoteStore.GetNotesForDesktopAsync(window.DesktopGuid));
            Assert.Empty(await NoteStore.GetNotesForDesktopAsync(target));
        }
        finally
        {
            MainWindow.ReadWindowDesktop = previousRead;
            MainWindow.DesktopMoveWindow = previousMove;
        }
    }

    [AvaloniaFact]
    public async Task GoBackShowsRetryAfterFailureAndClearsPendingAfterSuccess()
    {
        var previousMove = MainWindow.DesktopMoveWindow;
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            var attempts = 0;
            MainWindow.DesktopMoveWindow = (_, _) => ++attempts > 1;
            var resolution = window.ResolveDesktopMoveAsync(0, Guid.NewGuid().ToString());
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            var dialog = Assert.Single(window.OwnedWindows);
            var button = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_GoBack));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Strings.Drag_Retry, button.Content);
            Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var barrier = DatabaseCore.RunOnDbThreadAsync(() => release.Task);
            try
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var keep = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_KeepHere));
                Assert.False(button.IsEnabled);
                Assert.False(keep.IsEnabled);
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { release.TrySetResult(); }
            await barrier;
            await resolution;
            Assert.Equal("default", window.DesktopGuid);
            Assert.Equal(2, attempts);
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
        }
        finally { MainWindow.DesktopMoveWindow = previousMove; }
    }
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TargetWindowAppearingChangesChoiceAndMergesPinnedNotes(bool retry)
    {
        var oldHas = MainWindow.DesktopHasWindow;
        var oldReload = MainWindow.DesktopReloadTarget;
        var oldGeometry = MainWindow.SaveWindowGeometryAsync;
        var previousRefresh = MainWindow.DesktopRefreshPending;
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            var source = window.DesktopGuid;
            var target = Guid.NewGuid().ToString();
            var pinned = await NoteStore.InsertNoteAsync(source, "moved", "content", true, 0);
            await window.ReloadNotesAsync();
            var targetOpen = false;
            var reloaded = false;
            var attemptedStaleWrite = false;
            MainWindow.DesktopHasWindow = _ => targetOpen;
            window.SetAutosaveInterval(60000);
            MainWindow.DesktopRefreshPending = () =>
            {
                if (!reloaded) window.FindControl<TextBox>("Editor")!.Text = "late source edit";
                return Task.CompletedTask;
            };
            string? observed = null;
            MainWindow.DesktopReloadTarget = async guid =>
            {
                observed = (await NoteStore.GetNotesForDesktopAsync(guid)).Single(n => n.Id != pinned).Content;
                reloaded = true;
            };
            MainWindow.SaveWindowGeometryAsync = owner =>
            {
                if (!reloaded || owner != window) return Task.CompletedTask;
                attemptedStaleWrite = true;
                throw new IOException("stale source flush");
            };
            var resolution = window.ResolveDesktopMoveAsync(0, target);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            var dialog = Assert.Single(window.OwnedWindows);
            if (retry)
            {
                await DatabaseCore.ExecuteNonQueryAsync("CREATE TEMP TRIGGER fail_keep BEFORE UPDATE ON app_state BEGIN SELECT RAISE(ABORT, 'retry'); END");
                var keep = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_KeepHere));
                keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await MainWindowTests.WaitForAsync(() => keep.IsEnabled, "rolled back");
                await DatabaseCore.ExecuteNonQueryAsync("DROP TRIGGER fail_keep");
                Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
            }
            await SessionStore.CreateSessionAsync(target, "new owner", 3);
            targetOpen = true;
            if (retry)
                await window.NotifyDesktopMoveTargetAsync(target);
            else
            {
                var stale = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_KeepHere));
                stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await MainWindowTests.WaitForAsync(() => stale.IsEnabled, "choice refreshed");
                Assert.True(dialog.IsVisible);
                Assert.False(reloaded);
                Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
            }
            var button = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, Strings.Drag_MergeNotes));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await resolution;
            await MainWindowTests.WaitForAsync(() => !window.IsVisible, "source retired");
            await fixture.Open().Ready;
            Assert.Contains(await SessionStore.GetAllSessionsAsync(), s => s.DesktopGuid == target && s.DesktopName == "new owner");
            Assert.True(reloaded);
            Assert.Equal("late source edit", observed);
            Assert.False(attemptedStaleWrite);
            Assert.Contains(await NoteStore.GetNotesForDesktopAsync(target), n => n.Id == pinned && n.Pinned);
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
        }
        finally
        {
            MainWindow.DesktopHasWindow = oldHas;
            MainWindow.DesktopReloadTarget = oldReload;
            MainWindow.SaveWindowGeometryAsync = oldGeometry;
            MainWindow.DesktopRefreshPending = previousRefresh;
        }
    }
    [AvaloniaFact]
    public async Task CommittedMergeCanCloseAfterPersistentReloadFailure()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var target = Guid.NewGuid().ToString();
        await SessionStore.CreateSessionAsync(target, "destination", 1);
        window.FindControl<TextBox>("Editor")!.Text = "committed";
        var oldHas = MainWindow.DesktopHasWindow;
        var oldReload = MainWindow.DesktopReloadTarget;
        try
        {
            MainWindow.DesktopHasWindow = _ => true;
            MainWindow.DesktopReloadTarget = _ => throw new IOException("reload unavailable");
            var resolution = window.ResolveDesktopMoveAsync(0, target);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            var dialog = Assert.Single(window.OwnedWindows);
            Button Find(string label) => Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, label));
            var merge = Find(Strings.Drag_MergeNotes);
            merge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await MainWindowTests.WaitForAsync(() => merge.IsEnabled && Equals(merge.Content, Strings.Drag_Retry), "reload failed");
            Assert.True(window.IsClosingForDispatch);
            Assert.Empty(await PendingMoveStore.GetPendingMovesAsync());
            Assert.Equal("committed", Assert.Single(await NoteStore.GetNotesForDesktopAsync(target)).Content);
            Find("Close window").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await resolution;
            await MainWindowTests.WaitForAsync(() => !window.IsVisible, "close obsolete source");
            await fixture.Open().Ready;
            Assert.Equal("committed", Assert.Single(await NoteStore.GetNotesForDesktopAsync(target)).Content);
        }
        finally
        {
            MainWindow.DesktopHasWindow = oldHas;
            MainWindow.DesktopReloadTarget = oldReload;
        }
    }

    [AvaloniaFact]
    public async Task MergeIntoMissingSessionKeepsSourceAndMarker()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = window.DesktopGuid;
        var target = Guid.NewGuid().ToString();
        await PendingMoveStore.InsertPendingMoveAsync(source, source, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DesktopMoveStore.ResolveAsync(source, target, true, null, null));
        Assert.Single(await NoteStore.GetNotesForDesktopAsync(source));
        Assert.Empty(await NoteStore.GetNotesForDesktopAsync(target));
        Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
    }

    [AvaloniaFact]
    public async Task TransactionFailureRollsBackNotesSessionAndPendingMarker()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = window.DesktopGuid;
        var target = Guid.NewGuid().ToString();
        await SessionStore.CreateSessionAsync(target, "target", 1);
        var moved = await NoteStore.InsertNoteAsync(source, "source", "source text", true, 0);
        var existing = await NoteStore.InsertNoteAsync(target, "target", "target text", false, 0);
        await PendingMoveStore.InsertPendingMoveAsync(source, source, null);
        foreach (var statement in new[]
        {
            "CREATE TRIGGER fail_move BEFORE UPDATE ON app_state BEGIN SELECT RAISE(ABORT, 'injected'); END",
            "CREATE TRIGGER fail_move BEFORE DELETE ON pending_moves BEGIN SELECT RAISE(ABORT, 'injected'); END",
        })
        {
            await DatabaseCore.ExecuteNonQueryAsync(statement);
            try
            {
                await Assert.ThrowsAnyAsync<Exception>(() => DesktopMoveStore.ResolveAsync(source, target, false, "target", 1));
                Assert.Contains(await NoteStore.GetNotesForDesktopAsync(source), n => n.Id == moved && n.Pinned);
                Assert.Contains(await NoteStore.GetNotesForDesktopAsync(target), n => n.Id == existing);
                Assert.True(await SessionStore.SessionExistsAsync(source));
                Assert.True(await SessionStore.SessionExistsAsync(target));
                Assert.Contains(await PendingMoveStore.GetPendingMovesAsync(), m => m.WindowId == source && m.ToDesktop is null);
            }
            finally { await DatabaseCore.ExecuteNonQueryAsync("DROP TRIGGER fail_move"); }
        }
    }
    [AvaloniaFact]
    public async Task ShutdownClosesUndecidedDialogAndRetainsSafePendingMarker()
    {
        var oldShutdown = MainWindow.DesktopShutdownPending;
        var oldRefresh = MainWindow.DesktopRefreshPending;
        var oldReview = MainWindow.ReviewPendingMoves;
        try
        {
            await using var fixture = new MainWindowTests.WindowFixture();
            var window = fixture.Open();
            await window.Ready;
            var target = Guid.NewGuid().ToString();
            var existing = await NoteStore.InsertNoteAsync(target, "destination", "retained", true, 0);
            var refreshed = 0;
            MainWindow.DesktopShutdownPending = () => true;
            MainWindow.DesktopRefreshPending = async () =>
            {
                var moves = await PendingMoveStore.GetPendingMovesAsync();
                MainWindow.ReviewPendingMoves = () => moves;
                refreshed++;
            };
            var resolution = window.ResolveDesktopMoveAsync(0, target);
            await MainWindowTests.WaitForAsync(() => window.OwnedWindows.Count == 1, "desktop move dialog");
            Assert.Equal(1, refreshed);
            Assert.Single(await PendingMoveStore.GetPendingMovesAsync());
            Assert.Empty(MainWindow.ReviewableMoves());
            Assert.Single(window.OwnedWindows).Close();
            await resolution;
            Assert.Equal(2, refreshed);
            Assert.Single(MainWindow.ReviewableMoves());
            Assert.Contains(await PendingMoveStore.GetPendingMovesAsync(), move =>
                move.WindowId == window.DesktopGuid && move.ToDesktop is null);
            Assert.Contains(await NoteStore.GetNotesForDesktopAsync(target), note =>
                note.Id == existing && note.Pinned && note.Content == "retained");
        }
        finally
        {
            MainWindow.DesktopShutdownPending = oldShutdown;
            MainWindow.DesktopRefreshPending = oldRefresh;
            MainWindow.ReviewPendingMoves = oldReview;
        }
    }
}
