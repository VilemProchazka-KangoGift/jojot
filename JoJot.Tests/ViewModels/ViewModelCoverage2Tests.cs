using JoJot.Models;
using JoJot.ViewModels;

namespace JoJot.Tests.ViewModels;

/// <summary>
/// Additional MainWindowViewModel coverage: MoveTab edge cases, RemoveMultiple,
/// RestoreTabs and editor state edge cases.
/// </summary>
public class ViewModelCoverage2Tests
{
    private static MainWindowViewModel CreateVm() => new("test-desktop");

    private static NoteTab MakeTab(long id, string? name = null, string content = "", bool pinned = false, int sort = 0)
        => new() { Id = id, Name = name, Content = content, Pinned = pinned, SortOrder = sort };

    // ─── MoveTab edge cases ─────────────────────────────────────────

    [Fact]
    public void MoveTab_NegativeOldIndex_ReturnsFalse()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1));
        vm.MoveTab(-1, 0).Should().BeFalse();
    }

    [Fact]
    public void MoveTab_NewIndexBeyondCount_ReturnsFalse()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1));
        vm.MoveTab(0, 5).Should().BeFalse();
    }

    [Fact]
    public void MoveTab_SameIndex_ReturnsFalse()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1));
        vm.MoveTab(0, 0).Should().BeFalse();
    }

    [Fact]
    public void MoveTab_ForwardAdjustment_SameAfterShift_ReturnsFalse()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1, sort: 0));
        vm.Tabs.Add(MakeTab(2, sort: 1));
        // Move index 0 to index 1: after removal shift, effective target = 0 = old, so false
        vm.MoveTab(0, 1).Should().BeFalse();
    }

    [Fact]
    public void MoveTab_PinnedToUnpinnedZone_ReturnsFalse()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1, pinned: true, sort: 0));
        vm.Tabs.Add(MakeTab(2, pinned: false, sort: 1));
        vm.MoveTab(0, 2).Should().BeFalse();
    }

    [Fact]
    public void MoveTab_ValidForwardMove_ReturnsTrue()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1, sort: 0));
        vm.Tabs.Add(MakeTab(2, sort: 1));
        vm.Tabs.Add(MakeTab(3, sort: 2));
        vm.MoveTab(0, 2).Should().BeTrue();
        vm.Tabs[0].Id.Should().Be(2);
    }

    // ─── RemoveMultiple ─────────────────────────────────────────────

    [Fact]
    public void RemoveMultiple_SkipsPinned()
    {
        var vm = CreateVm();
        var pinned = MakeTab(1, pinned: true);
        var unpinned = MakeTab(2);
        vm.Tabs.Add(pinned);
        vm.Tabs.Add(unpinned);

        var (removed, _, _) = vm.RemoveMultiple([pinned, unpinned]);
        removed.Should().ContainSingle().Which.Id.Should().Be(2);
        vm.Tabs.Should().ContainSingle().Which.Id.Should().Be(1);
    }

    [Fact]
    public void RemoveMultiple_ReturnsFocusTarget_WhenActiveRemoved()
    {
        var vm = CreateVm();
        var t1 = MakeTab(1, content: "a");
        var t2 = MakeTab(2, content: "b");
        var t3 = MakeTab(3, content: "c");
        vm.Tabs.Add(t1);
        vm.Tabs.Add(t2);
        vm.Tabs.Add(t3);
        vm.ActiveTab = t2;

        var (_, _, focus) = vm.RemoveMultiple([t2]);
        focus.Should().NotBeNull();
    }

    [Fact]
    public void RemoveMultiple_EmptyCandidates_ReturnsEmpty()
    {
        var vm = CreateVm();
        var (removed, indexes, focus) = vm.RemoveMultiple([]);
        removed.Should().BeEmpty();
        indexes.Should().BeEmpty();
        focus.Should().BeNull();
    }

    // ─── RestoreTabs ────────────────────────────────────────────────

    [Fact]
    public void RestoreTabs_InsertsAtOriginalPositions()
    {
        var vm = CreateVm();
        var t1 = MakeTab(1);
        var t2 = MakeTab(2);
        var t3 = MakeTab(3);
        vm.Tabs.Add(t1);
        vm.Tabs.Add(t2);
        vm.Tabs.Add(t3);

        vm.Tabs.Remove(t2);
        vm.RestoreTabs([t2], [1]);

        vm.Tabs[1].Id.Should().Be(2);
    }

    // ─── GetDefaultFilename ─────────────────────────────────────────

    [Fact]
    public void GetDefaultFilename_EmptyTab_UsesDateFallback()
    {
        var tab = MakeTab(1);
        var filename = MainWindowViewModel.GetDefaultFilename(tab);
        filename.Should().StartWith("JoJot note ");
        filename.Should().EndWith(".txt");
    }

    [Fact]
    public void GetDefaultFilename_ContentOnly_UsesPreview()
    {
        var tab = MakeTab(1, content: "My important note");
        var filename = MainWindowViewModel.GetDefaultFilename(tab);
        filename.Should().Be("My important note.txt");
    }

    [Fact]
    public void GetDefaultFilename_LongContent_Truncates()
    {
        var tab = MakeTab(1, content: new string('A', 60));
        var filename = MainWindowViewModel.GetDefaultFilename(tab);
        filename.Should().Be(new string('A', 45) + ".txt");
    }

    // ─── SanitizeFilename ───────────────────────────────────────────

    [Fact]
    public void SanitizeFilename_ReplacesIllegalChars()
    {
        var result = MainWindowViewModel.SanitizeFilename("file<>name");
        result.Should().Be("file__name");
    }

    [Fact]
    public void SanitizeFilename_TrimsTrailingDots()
    {
        var result = MainWindowViewModel.SanitizeFilename("name...");
        result.Should().Be("name");
    }

    [Fact]
    public void SanitizeFilename_AllInvalid_ReturnsFallback()
    {
        var result = MainWindowViewModel.SanitizeFilename("...");
        result.Should().Be("JoJot note");
    }

    // ─── InsertNewTab ───────────────────────────────────────────────

    [Fact]
    public void InsertNewTab_BeyondCount_AppendsToEnd()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1));
        var newTab = MakeTab(2);

        vm.InsertNewTab(newTab, 999);
        vm.Tabs.Should().HaveCount(2);
        vm.Tabs[1].Id.Should().Be(2);
    }

    // ─── GetNewTabPosition ──────────────────────────────────────────

    [Fact]
    public void GetNewTabPosition_EmptyTabs_ReturnsIndexZero()
    {
        var vm = CreateVm();
        var (placeholder, index, sort) = vm.GetNewTabPosition();
        placeholder.Should().BeNull();
        index.Should().Be(0);
    }

    [Fact]
    public void GetNewTabPosition_ReusesPlaceholder()
    {
        var vm = CreateVm();
        var placeholder = MakeTab(1); // IsPlaceholder = true (no name, empty content)
        vm.Tabs.Add(placeholder);

        var (existing, _, _) = vm.GetNewTabPosition();
        existing.Should().BeSameAs(placeholder);
    }

    // ─── ReorderAfterPinToggle ──────────────────────────────────────

    [Fact]
    public void ReorderAfterPinToggle_PinnedTabsFirst()
    {
        var vm = CreateVm();
        vm.Tabs.Add(MakeTab(1, sort: 0));
        vm.Tabs.Add(MakeTab(2, pinned: true, sort: 1));

        vm.ReorderAfterPinToggle();

        vm.Tabs[0].Pinned.Should().BeTrue();
        vm.Tabs[1].Pinned.Should().BeFalse();
    }

    // ─── GetClonePosition ───────────────────────────────────────────

    [Fact]
    public void GetClonePosition_InsertsAfterSource()
    {
        var vm = CreateVm();
        var t1 = MakeTab(1, sort: 0);
        var t2 = MakeTab(2, sort: 1);
        vm.Tabs.Add(t1);
        vm.Tabs.Add(t2);

        var (idx, sort) = vm.GetClonePosition(t1);
        idx.Should().Be(1);
        sort.Should().Be(1);
        t2.SortOrder.Should().Be(2); // shifted
    }
}
