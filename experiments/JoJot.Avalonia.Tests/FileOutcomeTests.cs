using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using JoJot.Models;
using JoJot.Resources;
using JoJot.Services;
using Xunit;
using static JoJot.AvaloniaExperiment.Tests.MainWindowTests;

namespace JoJot.AvaloniaExperiment.Tests;

public sealed class FileOutcomeTests
{
    private static Task<string?> UnexpectedPicker() => throw new InvalidOperationException("Unexpected file picker");

    [AvaloniaFact]
    public async Task CancellingNewAndLinkedNotesNeverChangesTheLinkOrDraft()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var editor = window.FindControl<TextBox>("Editor")!;
        var note = Assert.IsType<NoteTab>(window.FindControl<ListBox>("NoteList")!.SelectedItem);
        var path = Path.Combine(fixture.Directory, "my-note.txt");
        Task<string?> Cancel()
        {
            Assert.True(window.HasShutdownBlockingInteraction);
            return Task.FromResult<string?>(null);
        }

        editor.Text = "draft";
        await window.FlushWindowAsync();
        Assert.IsType<MainWindow.SaveCancelled>((await window.TrySaveFileAsync(note, false, Cancel)).Value);
        Assert.False(window.HasShutdownBlockingInteraction);
        Assert.Null(note.FilePath);
        Assert.Equal("draft", note.Content);

        var first = await window.TrySaveFileAsync(note, false, () => Task.FromResult<string?>(path));
        Assert.Equal(path, Assert.IsType<MainWindow.Saved>(first.Value).Path);
        Assert.False(note.HasUnsavedFileChanges);
        editor.Text = "updated";
        await window.FlushWindowAsync();
        Assert.IsType<MainWindow.SaveCancelled>((await window.TrySaveFileAsync(note, true, Cancel)).Value);
        Assert.True(note.HasUnsavedFileChanges);
        Assert.Equal(path, note.FilePath);
        Assert.Equal("draft", await File.ReadAllTextAsync(path));
        var direct = await window.TrySaveFileAsync(note, false, UnexpectedPicker);
        Assert.Equal(path, Assert.IsType<MainWindow.Saved>(direct.Value).Path);
        Assert.Equal("updated", await File.ReadAllTextAsync(path));
        Assert.False(note.HasUnsavedFileChanges);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictKeepsTheOriginalFileAndEncodingUntilExplicitSaveAs(bool changedOnDisk)
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = Path.Combine(fixture.Directory, "original.txt");
        var alternate = Path.Combine(fixture.Directory, "recovered.txt");
        var utf16 = Encoding.BigEndianUnicode;
        await File.WriteAllTextAsync(source, "original", utf16);
        await window.ImportPathsAsync([source]);
        var note = Assert.IsType<NoteTab>(window.FindControl<ListBox>("NoteList")!.SelectedItem);
        if (changedOnDisk)
            await File.WriteAllTextAsync(source, "external");
        else
            await DatabaseCore.ExecuteNonQueryAsync("DELETE FROM preferences WHERE key GLOB 'file_version_*'");
        var bytes = await File.ReadAllBytesAsync(source);
        var result = await window.TrySaveFileAsync(note, false, UnexpectedPicker);
        Assert.Equal(source, Assert.IsType<MainWindow.ExternalConflict>(result.Value).Path);
        Assert.True(note.HasUnsavedFileChanges);
        Assert.Equal(source, note.FilePath);
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = "my edits";
        await window.FlushWindowAsync();
        window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
        window.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
        await WaitForAsync(() => editor.IsEffectivelyEnabled &&
            window.FindControl<TextBlock>("ToastText")!.Text == Strings.File_SaveConflict, "conflict toast");
        Assert.True(note.HasUnsavedFileChanges);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));

        var saved = await window.TrySaveFileAsync(note, true, () => Task.FromResult<string?>(alternate));
        Assert.Equal(alternate, Assert.IsType<MainWindow.Saved>(saved.Value).Path);
        Assert.Equal(utf16.GetPreamble().Concat(utf16.GetBytes("my edits")), await File.ReadAllBytesAsync(alternate));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(source));
        Assert.False(note.HasUnsavedFileChanges);
    }

    [AvaloniaFact]
    public async Task FailedSavePreservesTheCurrentBaselineAndReturnsTheOriginalError()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = Path.Combine(fixture.Directory, "original.txt");
        var target = Path.Combine(fixture.Directory, "binary.txt");
        byte[] binary = [0, 0, 0, 0];
        await File.WriteAllTextAsync(source, "original");
        await File.WriteAllBytesAsync(target, binary);
        await window.ImportPathsAsync([source]);
        var note = Assert.IsType<NoteTab>(window.FindControl<ListBox>("NoteList")!.SelectedItem);
        var editor = window.FindControl<TextBox>("Editor")!;
        editor.Text = "draft";
        await window.FlushWindowAsync();

        var failed = await window.TrySaveFileAsync(note, true, () => Task.FromResult<string?>(target));
        Assert.IsType<InvalidDataException>(Assert.IsType<MainWindow.SaveFailed>(failed.Value).Error);
        Assert.Equal(binary, await File.ReadAllBytesAsync(target));
        Assert.Equal(source, note.FilePath);
        Assert.Equal("draft", note.Content);
        Assert.True(note.HasUnsavedFileChanges);
        editor.Text = "original";
        await window.FlushWindowAsync();
        Assert.False(note.HasUnsavedFileChanges);
        var pickerFailure = new UnauthorizedAccessException("simulated picker failure");
        var denied = await window.TrySaveFileAsync(note, true, () => Task.FromException<string?>(pickerFailure));
        Assert.Same(pickerFailure, Assert.IsType<MainWindow.SaveFailed>(denied.Value).Error);
        Assert.False(window.HasShutdownBlockingInteraction);
    }

    [AvaloniaFact]
    public async Task LockedFileShowsASaveErrorAndCanBeRetriedWithoutLosingEdits()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var source = Path.Combine(fixture.Directory, "locked.txt");
        await File.WriteAllTextAsync(source, "original");
        await window.ImportPathsAsync([source]);
        var note = Assert.IsType<NoteTab>(window.FindControl<ListBox>("NoteList")!.SelectedItem);
        var editor = window.FindControl<TextBox>("Editor")!;
        var status = window.FindControl<TextBlock>("Status")!;
        editor.Text = "draft";
        await window.FlushWindowAsync();
        var previous = status.Text;
        using (File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            window.KeyPress(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            window.KeyRelease(Key.S, RawInputModifiers.Control, PhysicalKey.S, null);
            await WaitForAsync(() => editor.IsEffectivelyEnabled && status.IsVisible &&
                !string.IsNullOrEmpty(status.Text) && status.Text != previous, "file save error");
        }
        Assert.Equal("original", await File.ReadAllTextAsync(source));
        Assert.Equal("draft", note.Content);
        Assert.True(note.HasUnsavedFileChanges);
        Assert.IsType<MainWindow.Saved>((await window.TrySaveFileAsync(note, false, UnexpectedPicker)).Value);
        Assert.Equal("draft", await File.ReadAllTextAsync(source));
        Assert.False(note.HasUnsavedFileChanges);
    }

    [AvaloniaFact]
    public async Task MissingExternalFileKeepsDraftAndCannotBeRecreatedByOrdinarySave()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var path = Path.Combine(fixture.Directory, "missing.txt");
        var id = await NoteStore.InsertNoteAsync(window.DesktopGuid, "draft", "from database", true, 0, path);
        await window.ReloadNotesAsync();
        var note = Assert.Single(window.FindControl<ListBox>("NoteList")!.Items.OfType<NoteTab>(), n => n.Id == id);
        await WaitForAsync(() => note.HasUnsavedFileChanges, "unavailable file marker");
        Assert.Equal("from database", note.Content);
        Assert.IsType<MainWindow.ExternalConflict>((await window.TrySaveFileAsync(note, false, UnexpectedPicker)).Value);
        Assert.False(File.Exists(path));
        Assert.Equal("from database", note.Content);
    }

    [AvaloniaFact]
    public async Task MixedImportKeepsOrderAndOnlyCountsFailuresInTheSummary()
    {
        await using var fixture = new WindowFixture();
        var window = fixture.Open();
        await window.Ready;
        var first = Path.Combine(fixture.Directory, "a");
        var last = Path.Combine(fixture.Directory, "b");
        var large = Path.Combine(fixture.Directory, "large");
        var missing = Path.Combine(fixture.Directory, "missing");
        await File.WriteAllTextAsync(first, "one");
        await File.WriteAllTextAsync(last, "two", Encoding.Unicode);
        await File.WriteAllBytesAsync(large, new byte[TextNoteFiles.ImportLimit + 1]);

        var toast = window.FindControl<TextBlock>("ToastText")!;
        var list = window.FindControl<ListBox>("NoteList")!;
        var initial = list.SelectedItem;
        await window.ImportPathsAsync([large]);
        Assert.Same(initial, list.SelectedItem);
        Assert.Equal(string.Format(Strings.Drop_TooLarge, "large"), toast.Text);
        await window.ImportPathsAsync([first, large, missing, last]);
        var files = list.Items.OfType<NoteTab>().Where(n => n.IsFileBacked).ToArray();
        Assert.Equal(new[] { first, last }, files.Select(n => n.FilePath));
        Assert.Equal(new[] { "one", "two" }, files.Select(n => n.Content));
        Assert.Same(files[0], list.SelectedItem);
        Assert.All(files, n => Assert.False(n.HasUnsavedFileChanges));
        var lastError = string.Format(Strings.Drop_ReadFailed, "missing");
        Assert.Equal(string.Format(Strings.Drop_PartialSuccess, 2, 2, lastError), toast.Text);
    }
}
