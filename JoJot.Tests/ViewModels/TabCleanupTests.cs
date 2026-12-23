using JoJot.Models;
using JoJot.ViewModels;

namespace JoJot.Tests.ViewModels;

public sealed class TabCleanupTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void HugeCleanupAgeSaturatesAtEarliestDate(int unitIndex)
    {
        var cutoff = MainWindowViewModel.GetTabCleanupCutoff(int.MaxValue.ToString(), unitIndex, Now);
        cutoff.Should().Be(DateTime.MinValue);
        MainWindowViewModel.GetTabCleanupCandidates([new NoteTab { UpdatedAt = DateTime.MinValue }], cutoff, true)
            .Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, 48)]
    [InlineData(1, 2)]
    [InlineData(2, 336)]
    [InlineData(3, 1440)]
    [InlineData(99, 48)]
    public void AgeUsesSelectedUnitsAndDefaultsToDays(int unitIndex, int hours)
    {
        MainWindowViewModel.GetTabCleanupCutoff("2", unitIndex, Now).Should().Be(Now.AddHours(-hours));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("2147483648")]
    public void InvalidAgeNeverSelectsNotes(string? age)
    {
        var cutoff = MainWindowViewModel.GetTabCleanupCutoff(age, 0, Now);
        cutoff.Should().BeNull();
        MainWindowViewModel.GetTabCleanupCandidates([new NoteTab { UpdatedAt = Now.AddDays(-1) }], cutoff, true)
            .Should().BeEmpty();
    }

    [Fact]
    public void CandidatesPreserveOrderAndOnlyIncludePinnedOnRequest()
    {
        var old = new NoteTab { UpdatedAt = Now.AddDays(-10) };
        var pinned = new NoteTab { UpdatedAt = Now.AddDays(-2), Pinned = true };
        var older = new NoteTab { UpdatedAt = Now.AddDays(-20) };
        var exact = new NoteTab { UpdatedAt = Now };
        var recent = new NoteTab { UpdatedAt = Now.AddMinutes(1) };
        NoteTab[] notes = [old, pinned, exact, older, recent];

        MainWindowViewModel.GetTabCleanupCandidates(notes, Now, false).Should().Equal(old, older);
        MainWindowViewModel.GetTabCleanupCandidates(notes, Now, true).Should().Equal(old, pinned, older);
        MainWindowViewModel.GetTabCleanupCandidates([], Now, true).Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(" \t\r\n", "")]
    [InlineData("  Short content", "Short content")]
    [InlineData("Line 1\nLine 2\rLine 3", "Line 1 Line 2 Line 3")]
    public void ExcerptsTrimLeadingWhitespaceAndStayOnOneLine(string content, string expected)
    {
        MainWindowViewModel.Excerpt(content).Should().Be(expected);
    }

    [Fact]
    public void ExcerptsOnlyAppendEllipsisWhenTruncated()
    {
        var limit = new string('x', 50);
        MainWindowViewModel.Excerpt("  " + limit).Should().Be(limit);
        MainWindowViewModel.Excerpt("  " + limit + "y").Should().Be(limit + "...");
    }
}
