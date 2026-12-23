using JoJot.Models;
using JoJot.ViewModels;

namespace JoJot.Tests.ViewModels;

public class EditorStateTests
{
    // ─── GetDefaultFilename ──────────────────────────────────────────

    [Fact]
    public void GetDefaultFilename_UsesTabName()
    {
        var tab = new NoteTab { Name = "My Note", Content = "stuff" };

        var filename = MainWindowViewModel.GetDefaultFilename(tab);

        filename.Should().Be("My Note.txt");
    }

    [Fact]
    public void GetDefaultFilename_FallsToContentPreview()
    {
        var tab = new NoteTab { Content = "Short content" };

        var filename = MainWindowViewModel.GetDefaultFilename(tab);

        filename.Should().Be("Short content.txt");
    }

    [Fact]
    public void GetDefaultFilename_TruncatesLongContent()
    {
        var tab = new NoteTab { Content = new string('a', 50) };

        var filename = MainWindowViewModel.GetDefaultFilename(tab);

        filename.Should().Be(new string('a', 45) + ".txt");
    }

    [Fact]
    public void GetDefaultFilename_FallsToDateFormat()
    {
        var tab = new NoteTab();

        var filename = MainWindowViewModel.GetDefaultFilename(tab);

        filename.Should().StartWith("JoJot note ");
        filename.Should().EndWith(".txt");
    }

    // ─── SanitizeFilename ────────────────────────────────────────────

    [Fact]
    public void SanitizeFilename_RemovesIllegalChars()
    {
        var result = MainWindowViewModel.SanitizeFilename("file/name:test");

        result.Should().Be("file_name_test");
    }

    [Fact]
    public void SanitizeFilename_TrimsTrailingDotsAndSpaces()
    {
        var result = MainWindowViewModel.SanitizeFilename("test...");

        result.Should().Be("test");
    }

    [Fact]
    public void SanitizeFilename_FallbackForEmpty()
    {
        var result = MainWindowViewModel.SanitizeFilename("...");

        result.Should().Be("JoJot note");
    }
}
