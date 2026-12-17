using Avalonia.Headless.XUnit;
using JoJot.AvaloniaExperiment.Platform;
using JoJot.Services;
using Xunit;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class DesktopSessionMatcherTests
{
    [AvaloniaFact]
    public async Task NewDatabaseWelcomeDecisionSurvivesEarlyDesktopMatching()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await DatabaseCore.ExecuteNonQueryAsync("DELETE FROM notes; DELETE FROM app_state; DELETE FROM preferences WHERE key='avalonia_welcome_initialized';");
        PreferenceStore.ResetCacheForTests();
        await PreferenceStore.InitializeCacheAsync();
        try
        {
            var needsWelcome = await ExperimentApp.IsNewDatabaseForWelcomeAsync();
            Assert.True(needsWelcome);
            var desktop = Guid.NewGuid().ToString();
            await DesktopSessionMatcher.MatchAsync([new(desktop, "Desktop", 0)]);
            Assert.False(await ExperimentApp.IsNewDatabaseForWelcomeAsync());
            var welcome = await ExperimentApp.InsertWelcomeNoteIfEmptyAsync(desktop, needsWelcome);
            Assert.NotNull(welcome);
            Assert.Contains(await NoteStore.GetNotesForDesktopAsync(desktop), note => note.Id == welcome);
            Assert.Null(await ExperimentApp.InsertWelcomeNoteIfEmptyAsync(desktop, needsWelcome));
        }
        finally { PreferenceStore.ResetCacheForTests(); }
    }
    [AvaloniaFact]
    public async Task MatchesGuidNameAndIndexAndPreservesNonemptyOrphans()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var exact = Guid.NewGuid().ToString();
        var byName = Guid.NewGuid().ToString();
        var byIndex = Guid.NewGuid().ToString();
        await SessionStore.CreateSessionAsync(exact, "old", 9);
        await SessionStore.CreateSessionAsync("old-name", "Named", 8);
        await SessionStore.CreateSessionAsync("old-index", null, 2);
        await SessionStore.CreateSessionAsync("orphan", "lost", 40);
        var nameNote = await NoteStore.InsertNoteAsync("old-name", "name", "content", true, 0);
        var indexNote = await NoteStore.InsertNoteAsync("old-index", "index", "content", false, 0);
        await NoteStore.InsertNoteAsync("orphan", "lost", "content", false, 0);
        var orphans = await DesktopSessionMatcher.MatchAsync([
            new(exact, "updated", 0), new(byName, "Named", 1), new(byIndex, "", 2)]);
        Assert.Contains("orphan", orphans);
        Assert.Contains(await NoteStore.GetNotesForDesktopAsync(byName), n => n.Id == nameNote && n.Pinned);
        Assert.Contains(await NoteStore.GetNotesForDesktopAsync(byIndex), n => n.Id == indexNote);
        var sessions = await SessionStore.GetAllSessionsAsync();
        Assert.Contains(sessions, s => s.DesktopGuid == exact && s.DesktopName == "updated" && s.DesktopIndex == 0);
    }

    [AvaloniaFact]
    public async Task InterruptedMoveWithoutDestinationSessionRemainsRecoverableAfterReview()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        await fixture.Open().Ready;
        var target = Guid.NewGuid().ToString();
        await PendingMoveStore.InsertPendingMoveAsync("move", "default", target);
        await NoteStore.InsertNoteAsync(target, "work", "saved", true, 0);
        Assert.False(await SessionStore.SessionExistsAsync(target));
        await SessionStore.NormalizeDesktopKeysAsync();
        await PendingMoveStore.DeletePendingMoveAsync("move");
        VirtualDesktop.Desktop[] live = [new(Guid.NewGuid().ToString(), "Work", 0)];
        Assert.Contains(target, await ExperimentApp.FindUnmatchedSessionsAsync(live));
        Assert.Contains(target, await DesktopSessionMatcher.MatchAsync(live));
    }

    [AvaloniaFact]
    public async Task UnavailableWindowsListKeepsFallbackNotesAccessible()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        await fixture.Open().Ready;
        await SessionStore.CreateSessionAsync("default", null, null);
        await NoteStore.InsertNoteAsync("default", "fallback", "saved", false, 0);
        Assert.Contains("default", await ExperimentApp.FindUnmatchedSessionsAsync([], includeDefault: true));
        Assert.DoesNotContain("default", await ExperimentApp.FindUnmatchedSessionsAsync([]));
    }

    [Fact]
    public void WindowsRecoveryRequiresEveryDesktopIdentity()
    {
        VirtualDesktop.Desktop first = new(Guid.NewGuid().ToString(), "Work", 0);
        Assert.Empty(VirtualDesktop.CompleteWindowsList([first], 2));
        Assert.Empty(VirtualDesktop.CompleteWindowsList([first, first], 2));
        Assert.False(ExperimentApp.IsUsableTopology([new("default", "", 0)], false));
        Assert.True(ExperimentApp.IsUsableTopology(VirtualDesktop.CompleteWindowsList([first], 1), false));
    }

    [AvaloniaFact]
    public async Task X11CanShrinkToOneWorkspaceWithoutTreatingFailedReadsAsRemoval()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        await fixture.Open().Ready;
        const string second = "x11-workspace-2";
        await SessionStore.CreateSessionAsync(second, null, 1);
        await NoteStore.InsertNoteAsync(second, "work", "saved", true, 0);
        VirtualDesktop.Desktop[] single = [new("default", "", 0)];
        Assert.False(ExperimentApp.IsUsableTopology([], true));
        Assert.False(ExperimentApp.IsUsableTopology(single, false));
        Assert.True(ExperimentApp.IsUsableTopology(single, true));
        Assert.Contains(second, await ExperimentApp.FindUnmatchedSessionsAsync(single));
        VirtualDesktop.Desktop[] both = [single[0], new(second, "", 1)];
        Assert.Empty(await ExperimentApp.FindUnmatchedSessionsAsync(both));
        Assert.Equal(second, Assert.Single(await ExperimentApp.FindUnmatchedSessionsAsync([])));
        Assert.Empty(await ExperimentApp.FindUnmatchedSessionsAsync(both));
    }

    [AvaloniaFact]
    public async Task ReviewingFinalMoveOnlyListsOrphansEvenWhenNameAndIndexMatch()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        await fixture.Open().Ready;
        await SessionStore.CreateSessionAsync("missing", "Work", 1);
        var id = await NoteStore.InsertNoteAsync("missing", "saved", "content", true, 0);
        var live = Guid.NewGuid().ToString();
        var orphans = await ExperimentApp.FindUnmatchedSessionsAsync([new("default", "", 0), new(live, "Work", 1)]);
        Assert.Contains("missing", orphans);
        Assert.Equal(id, Assert.Single(await NoteStore.GetNotesForDesktopAsync("missing")).Id);
        Assert.Empty(await NoteStore.GetNotesForDesktopAsync(live));
    }

    [AvaloniaFact]
    public async Task AmbiguousIndexDoesNotReassignSessions()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await SessionStore.CreateSessionAsync("one", null, 7);
        await SessionStore.CreateSessionAsync("two", null, 7);
        await NoteStore.InsertNoteAsync("one", "one", "", false, 0);
        await NoteStore.InsertNoteAsync("two", "two", "", false, 0);
        var target = Guid.NewGuid().ToString();
        var orphans = await DesktopSessionMatcher.MatchAsync([new(target, "", 7)]);
        Assert.Contains("one", orphans);
        Assert.Contains("two", orphans);
        Assert.Empty(await NoteStore.GetNotesForDesktopAsync(target));
    }

    [AvaloniaFact]
    public async Task RestartUnifiesGuidCaseAndPreservesAllNotesWhenSessionsCollide()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        const string lower = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        var upper = lower.ToUpperInvariant();
        await SessionStore.CreateSessionAsync(upper, "legacy", 1);
        await SessionStore.CreateSessionAsync(lower, "canonical", 2);
        var original = await NoteStore.InsertNoteAsync(upper, "legacy", "preserved", true, 0);
        var newer = await NoteStore.InsertNoteAsync(lower, "new", "kept", false, 1);
        window.Close();
        await MainWindowTests.WaitForAsync(() => !window.IsVisible, "close mixed-case store");
        await fixture.Open().Ready;
        var sessions = await SessionStore.GetAllSessionsAsync();
        Assert.DoesNotContain(sessions, session => session.DesktopGuid == upper);
        Assert.Contains(sessions, session => session.DesktopGuid == lower && session.DesktopName == "canonical");
        Assert.Equal(new[] { original, newer }, (await NoteStore.GetNotesForDesktopAsync(lower)).Select(n => n.Id));
    }

    [AvaloniaFact]
    public async Task LiveSessionWaitsForMoveDecisionAndCannotBePruned()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        await fixture.Open().Ready;
        var source = Guid.NewGuid().ToString();
        var target = Guid.NewGuid().ToString();
        var empty = Guid.NewGuid().ToString();
        await SessionStore.CreateSessionAsync(source, "Work", 1);
        await SessionStore.CreateSessionAsync(empty, "Empty", 2);
        var note = await NoteStore.InsertNoteAsync(source, "draft", "saved", true, 0);
        var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source, empty };
        await DesktopSessionMatcher.MatchAsync([new(target, "Work", 1)], owners);
        Assert.True(await SessionStore.SessionExistsAsync(empty));
        Assert.Equal(note, Assert.Single(await NoteStore.GetNotesForDesktopAsync(source)).Id);
        Assert.Empty(await NoteStore.GetNotesForDesktopAsync(target));
        await PendingMoveStore.InsertPendingMoveAsync(source, source, null);
        await DesktopMoveStore.ResolveAsync(source, target, false, "Work", 1);
        Assert.True(await SessionStore.SessionExistsAsync(target));
        Assert.False(await SessionStore.SessionExistsAsync(source));
        Assert.Equal(note, Assert.Single(await NoteStore.GetNotesForDesktopAsync(target)).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DesktopMoveStore.ResolveAsync(source, target, false, "Work", 1));
        Assert.True(await SessionStore.SessionExistsAsync(target));
    }

    [AvaloniaFact]
    public async Task DuplicateSavedNamesDoNotClaimTheOnlyMatchingDesktop()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await SessionStore.CreateSessionAsync("name-one", "Shared", null);
        await SessionStore.CreateSessionAsync("name-two", "Shared", null);
        await NoteStore.InsertNoteAsync("name-one", "one", "first", false, 0);
        await NoteStore.InsertNoteAsync("name-two", "two", "second", false, 0);
        var target = Guid.NewGuid().ToString();
        var orphans = await DesktopSessionMatcher.MatchAsync([new(target, "Shared", 3)]);
        Assert.Contains("name-one", orphans);
        Assert.Contains("name-two", orphans);
        Assert.Empty(await NoteStore.GetNotesForDesktopAsync(target));
    }

    [AvaloniaFact]
    public async Task DuplicateSavedNamesCanStillMatchAnUnambiguousIndex()
    {
        await using var fixture = new MainWindowTests.WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        await SessionStore.CreateSessionAsync("index-one", "Shared", 1);
        await SessionStore.CreateSessionAsync("index-two", "Shared", 2);
        var note = await NoteStore.InsertNoteAsync("index-two", "second", "content", false, 0);
        await NoteStore.InsertNoteAsync("index-one", "first", "content", false, 0);
        var target = Guid.NewGuid().ToString();
        var orphans = await DesktopSessionMatcher.MatchAsync([new(target, "Shared", 2)]);
        Assert.Contains("index-one", orphans);
        Assert.Contains(await NoteStore.GetNotesForDesktopAsync(target), n => n.Id == note);
    }
}
