using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using JoJot.Models;
using JoJot.Resources;
using JoJot.Services;
using JoJot.ViewModels;
using static JoJot.Services.FileDropService;

namespace JoJot.AvaloniaExperiment;

public sealed partial class MainWindow
{
    private readonly ConditionalWeakTable<NoteTab, FileBaseline> _fileBaselines = new();
    private sealed record Unavailable;
    private sealed record Conflicting(Encoding? PreviousEncoding);
    private union BaselineState(TextNoteFiles.Document, Unavailable, Conflicting);

    // Absence from the table means "not read yet". A failed read is a completed attempt.
    private sealed record FileBaseline(string Path, BaselineState State)
    {
        internal Encoding? Encoding => State switch
        {
            TextNoteFiles.Document known => known.Encoding,
            Conflicting conflict => conflict.PreviousEncoding,
            Unavailable => null,
        };

        internal int ContentLength => State is TextNoteFiles.Document known ? known.Content.Length : 0;
        internal bool Matches(string text) => State is TextNoteFiles.Document known && known.Content == text;
    }

    private string? _lastSaveDirectory;

    private void SetFileBaseline(NoteTab note, string path, BaselineState state)
    {
        _fileBaselines.AddOrUpdate(note, new FileBaseline(path, state));
        UpdateFileDirtyState(note);
    }

    private void UpdateFileDirtyState(NoteTab note)
    {
        note.HasUnsavedFileChanges = note.FilePath is { } path &&
            _fileBaselines.TryGetValue(note, out var baseline) &&
            string.Equals(path, baseline.Path, StringComparison.Ordinal) && !baseline.Matches(note.Content);
    }

    private readonly HashSet<NoteTab> _baselineReads = [];
    private bool _activeBaselineWorker;
    private bool _backgroundBaselineWorker;
    private bool _backgroundBaselineRefresh;

    private async Task LoadActiveFileBaselineAsync()
    {
        if (_activeBaselineWorker)
            return;
        _activeBaselineWorker = true;
        try
        {
            while (!_closing && !_closed && _active is { } note && NeedsFileBaseline(note))
                await LoadFileBaselineAsync(note);
        }
        finally { _activeBaselineWorker = false; }
    }

    private async Task LoadBackgroundFileBaselinesAsync()
    {
        _backgroundBaselineRefresh = true;
        if (_backgroundBaselineWorker)
            return;
        _backgroundBaselineWorker = true;
        try
        {
            while (_backgroundBaselineRefresh && !_closing && !_closed)
            {
                _backgroundBaselineRefresh = false;
                var pending = _notes.Where(NeedsFileBaseline).ToArray();
                foreach (var note in pending)
                {
                    if (_backgroundBaselineRefresh || _closing || _closed)
                        break;
                    if (!ReferenceEquals(note, _active) && NeedsFileBaseline(note))
                        await LoadFileBaselineAsync(note);
                }
            }
        }
        finally { _backgroundBaselineWorker = false; }
    }

    private bool NeedsFileBaseline(NoteTab note) => note.FilePath is { } path &&
        !_baselineReads.Contains(note) &&
        (!_fileBaselines.TryGetValue(note, out var baseline) || baseline.Path != path);

    private async Task LoadFileBaselineAsync(NoteTab note)
    {
        var path = note.FilePath!;
        var contentLength = note.Content.Length;
        _baselineReads.Add(note);
        try
        {
            var preferred = await ReadPreferredEncodingAsync(path);
            var version = await PreferenceStore.GetPreferenceAsync(FileVersionKey(note.Id, path));
            var saved = await Task.Run(() => ReadFileBaselineAsync(path, contentLength, preferred, version));
            if (!_closing && !_closed && note.FilePath == path &&
                (!_fileBaselines.TryGetValue(note, out var current) || current.Path != path))
                SetFileBaseline(note, path, saved);
        }
        catch (Exception ex)
        {
            LogService.Warn("Could not load the external file baseline for note {NoteId}", note.Id, ex);
            if (!_closing && !_closed && note.FilePath == path &&
                (!_fileBaselines.TryGetValue(note, out var current) || current.Path != path))
                SetFileBaseline(note, path, new Unavailable());
        }
        finally { _baselineReads.Remove(note); }
    }

    private static int FileInspectionLimit(int contentLength) =>
        Math.Max(TextNoteFiles.ImportLimit, (int)Math.Min(int.MaxValue, 4L * contentLength + 4));

    private static async Task<BaselineState> ReadFileBaselineAsync(string path, int contentLength, Encoding? preferred, string? version)
    {
        try { return await TextNoteFiles.ReadAsync(path, FileInspectionLimit(contentLength), preferred, version).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The note remains available from SQLite even when its external file cannot be read.
            return new Unavailable();
        }
    }

    private bool _filePickerOpen;

    // The synchronous OS callback cannot wait for UI continuations (notably a
    // file replacement followed by its SQLite version commit). Menu exit can.
    internal bool BlocksSessionEnd => _busy || _queuedNewTabs.Count != 0 || HasShutdownBlockingInteraction || !Ready.IsCompletedSuccessfully;

    internal bool HasShutdownBlockingInteraction => _filePickerOpen || OwnedWindows.Any(dialog => dialog.IsVisible);

    private void InitializeFileDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => FileDropHost.IsVisible = false, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnFileDrop, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
            return;
        var canImport = _ready && !_busy;
        FileDropHost.IsVisible = canImport;
        e.DragEffects = canImport ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
        FileDropHost.IsVisible = false;
        if (e.DataTransfer.TryGetFiles() is not { Length: > 0 } files)
            return;
        e.Handled = true;
        await ImportPathsAsync(GetLocalPaths(files));
    }

    private static string[] GetLocalPaths(IEnumerable<IStorageItem> files) =>
        files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();

    private async void OnOpenFiles(object? sender, RoutedEventArgs e) => await OpenFilesAsync();

    private async Task OpenFilesAsync()
    {
        await RunActionAsync(async () =>
        {
            var selected = await ShowFilePickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Strings.Menu_OpenFiles,
                AllowMultiple = true,
                FileTypeFilter = [FilePickerFileTypes.All],
            }));
            await ImportFilesCoreAsync(GetLocalPaths(selected));
        });
        FocusEditorIfIdle();
    }

    internal async Task ImportPathsAsync(string[] paths)
    {
        await RunActionAsync(() => ImportFilesCoreAsync(paths));
        FocusEditorIfIdle();
    }

    private static async Task<FileDropResult<TextNoteFiles.Document>> ReadImportAsync(string path)
    {
        try
        {
            var preferred = await ReadPreferredEncodingAsync(path);
            var version = await PreferenceStore.GetPreferenceAsync(TextNoteFiles.EncodingKey(path));
            var document = await Task.Run(() => TextNoteFiles.ReadAsync(path, preferred: preferred, version: version));
            return new OpenedFile<TextNoteFiles.Document>(path, document);
        }
        catch (Exception ex) when (ex is InvalidDataException or TextNoteFiles.FileTooLargeException)
        {
            return new RejectedFile(Path.GetFileName(path), ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            var name = Path.GetFileName(path);
            return new RejectedFile(name, string.Format(Strings.Drop_ReadFailed, name));
        }
    }

    private async Task ImportFilesCoreAsync(string[] paths)
    {
        var batch = await ReadBatchAsync(paths, ReadImportAsync);
        var files = batch.ValidFiles;
        if (files.Count > 0)
        {
            await FlushEditsAsync();
            var index = _notes.Count(note => note.Pinned);
            var firstOrder = _notes.Skip(index).Select(note => note.SortOrder).DefaultIfEmpty(0).Min() - files.Count;
            foreach (var (path, document) in files)
                await RememberEncodingAsync(path, document.Encoding, document.Content);
            var imports = files.Select(file => (file.FilePath, file.Document.Content,
                TextNoteFiles.Fingerprint(file.Document.Content, file.Document.Encoding))).ToArray();
            var tabs = await NoteStore.ImportFilesAsync(DesktopGuid, firstOrder, imports, FileVersionKey);
            for (int i = 0; i < tabs.Length; i++)
            {
                var (path, document) = files[i];
                SetFileBaseline(tabs[i], path, document);
                _notes.Insert(index++, tabs[i]);
            }
            SearchBox.Clear();
            ShowNote(tabs[0]);
        }
        if (batch.CombinedErrorMessage is { } message)
            ShowInfoToast(message);
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_active is { } note)
            await SaveNoteAsync(note, false);
    }

    private async void OnSaveAs(object? sender, RoutedEventArgs e)
    {
        if (_active is { } note)
            await SaveNoteAsync(note, true);
    }

    internal sealed record Saved(string Path);
    internal sealed record SaveCancelled;
    internal sealed record ExternalConflict(string Path);
    internal sealed record SaveFailed(Exception Error);
    internal union SaveResult(Saved, SaveCancelled, ExternalConflict, SaveFailed);

    private async Task SaveNoteAsync(NoteTab note, bool forceDialog)
    {
        await RunActionAsync(async () =>
        {
            await SelectForActionAsync(note);
            await FlushEditsAsync();
            var result = await TrySaveFileAsync(note, forceDialog, () => PickSavePathAsync(note));
            Action? feedback = result switch
            {
                Saved or SaveCancelled => null,
                ExternalConflict => () => ShowInfoToast(Strings.File_SaveConflict),
                SaveFailed failure => () => ReportError(failure.Error),
            };
            feedback?.Invoke();
        });
        FocusEditorIfIdle();
    }

    internal async Task<SaveResult> TrySaveFileAsync(NoteTab note, bool forceDialog, Func<Task<string?>> chooseTarget)
    {
        try
        {
            if (forceDialog || note.FilePath is not { } existing)
            {
                var target = await ShowFilePickerAsync(chooseTarget);
                if (target is null) return new SaveCancelled();
                await SaveNoteToPathCoreAsync(note, target);
                return new Saved(target);
            }

            // Only a confirmed Save As may write without this note's expected version.
            var content = note.Content;
            var expected = await PreferenceStore.GetPreferenceAsync(FileVersionKey(note.Id, existing));
            if (string.IsNullOrEmpty(expected))
                return MarkConflict(note, existing);

            try
            {
                var encoding = await WriteFileAsync(note, existing, content, expected);
                SetFileBaseline(note, existing, new TextNoteFiles.Document(content, encoding));
                return new Saved(existing);
            }
            catch (TextNoteFiles.SaveConflictException)
            {
                return MarkConflict(note, existing);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            return new SaveFailed(ex);
        }
    }

    private ExternalConflict MarkConflict(NoteTab note, string path)
    {
        _fileBaselines.TryGetValue(note, out var previous);
        SetFileBaseline(note, path, new Conflicting(previous?.Encoding));
        return new ExternalConflict(path);
    }

    private async Task<string?> PickSavePathAsync(NoteTab note)
    {
        var directory = note.FilePath is { } sourcePath ? Path.GetDirectoryName(sourcePath) : _lastSaveDirectory;
        var suggested = directory is null ? null : await StorageProvider.TryGetFolderFromPathAsync(directory);
        var selected = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.Ctx_SaveAs,
            SuggestedStartLocation = suggested,
            SuggestedFileName = note.FilePath is { } path ? Path.GetFileName(path) : MainWindowViewModel.GetDefaultFilename(note),
            DefaultExtension = "txt",
            FileTypeChoices = [FilePickerFileTypes.All],
            ShowOverwritePrompt = true,
        });
        return selected?.TryGetLocalPath();
    }

    internal async Task SaveNoteToPathCoreAsync(NoteTab note, string target)
    {
        var content = note.Content;
        var encoding = await WriteFileAsync(note, target, content);
        var name = Path.GetFileName(target);
        note.UpdatedAt = await NoteStore.LinkSavedFileAsync(note.Id, target, name,
            FileVersionKey(note.Id, target), TextNoteFiles.Fingerprint(content, encoding));
        _lastSaveDirectory = Path.GetDirectoryName(target);
        note.FilePath = target;
        note.Name = name;
        SetFileBaseline(note, target, new TextNoteFiles.Document(content, encoding));
        UpdateEditorTitle();
    }

    private async Task<T> ShowFilePickerAsync<T>(Func<Task<T>> picker)
    {
        _filePickerOpen = true;
        try { return await picker(); }
        finally { _filePickerOpen = false; }
    }

    internal Task ReopenWithLegacyEncodingAsync(NoteTab note, int codePage) => RunActionAsync(async () =>
    {
        if (note.FilePath is not { } path || TextNoteFiles.GetLegacyEncoding(codePage) is not { } encoding)
            return;

        await SelectForActionAsync(note);
        CaptureEditorText();
        var original = note.Content;
        var limit = FileInspectionLimit(original.Length);
        var preferred = await ReadPreferredEncodingAsync(path);
        var version = await PreferenceStore.GetPreferenceAsync(FileVersionKey(note.Id, path));
        var (current, corrected) = await Task.Run(() => TextNoteFiles.ReadLegacyCorrectionAsync(path, limit, preferred, encoding, version));
        if (corrected is null)
        {
            ShowInfoToast(Strings.File_UsesUnicode);
            return;
        }
        CaptureEditorText();
        if (note.Content != original || original != current.Content || note.FilePath != path)
        {
            ShowInfoToast(Strings.File_SaveBeforeChangingEncoding);
            return;
        }

        await RememberEncodingAsync(path, encoding, corrected.Content);
        if (version == TextNoteFiles.Fingerprint(current.Content, current.Encoding))
            await RememberFileVersionAsync(note, path, corrected.Content, encoding);
        FlushUndoSnapshot();
        Editor.Text = corrected.Content;
        CaptureEditorText();
        SetFileBaseline(note, path, corrected);
        await FlushEditsAsync();
    });

    private static async Task<Encoding?> ReadPreferredEncodingAsync(string path)
    {
        var value = await PreferenceStore.GetPreferenceAsync(TextNoteFiles.EncodingKey(path));
        // Also accept the original code-page-only preference.
        return int.TryParse(value?.Split(':')[^1], out var codePage) ? TextNoteFiles.GetLegacyEncoding(codePage) : null;
    }

    private static async Task RememberEncodingAsync(string path, Encoding encoding, string content)
    {
        var key = TextNoteFiles.EncodingKey(path);
        if (TextNoteFiles.GetLegacyEncoding(encoding.CodePage) is not null)
            await PreferenceStore.SetPreferenceAsync(key, TextNoteFiles.Fingerprint(content, encoding));
        else if (!string.IsNullOrEmpty(await PreferenceStore.GetPreferenceAsync(key)))
            await PreferenceStore.SetPreferenceAsync(key, "");
    }

    // Two tabs may edit the same path independently. A background read after restart
    // must not silently authorize overwriting a version the user never opened.
    // Connection-local triggers cover all deletion paths, including session and age cleanup.
    // Reconcile obsolete keys from older builds before loading the preference cache.
    internal static Task InitializeFileVersionsAsync() => DatabaseCore.RunOnDbThreadAsync(async () =>
    {
        await using var anchor = DatabaseCore.CreateCommand("SELECT 1");
        anchor.Connection!.CreateFunction<long, string?, string?>("jojot_version_key", static (id, path) =>
        {
            if (string.IsNullOrEmpty(path)) return null;
            try { return FileVersionKey(id, path); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
        });
        await DatabaseCore.ExecuteNonQueryAsync("""
            CREATE TEMP TRIGGER IF NOT EXISTS forget_deleted_file AFTER DELETE ON main.notes
            WHEN OLD.file_path IS NOT NULL BEGIN
                DELETE FROM preferences WHERE key = jojot_version_key(OLD.id, OLD.file_path);
            END;
            CREATE TEMP TRIGGER IF NOT EXISTS forget_previous_file AFTER UPDATE OF file_path ON main.notes
            WHEN OLD.file_path IS NOT NULL AND OLD.file_path IS NOT NEW.file_path BEGIN
                DELETE FROM preferences WHERE key = jojot_version_key(OLD.id, OLD.file_path);
            END;
            DELETE FROM preferences WHERE key GLOB 'file_version_*' AND NOT EXISTS (
                SELECT 1 FROM notes WHERE id = CAST(substr(preferences.key, 14) AS INTEGER)
                AND file_path IS NOT NULL AND preferences.key = jojot_version_key(id, file_path)
            );
            """).ConfigureAwait(false);
    });

    private static string FileVersionKey(long id, string path) =>
        $"file_version_{id}_{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path))))}";

    private static Task RememberFileVersionAsync(NoteTab note, string path, string content, Encoding encoding) =>
        PreferenceStore.SetPreferenceAsync(FileVersionKey(note.Id, path), TextNoteFiles.Fingerprint(content, encoding));

    private async Task<Encoding> WriteFileAsync(NoteTab note, string path, string content, string? expected = null)
    {
        _fileBaselines.TryGetValue(note, out var baseline);
        var source = baseline?.Encoding ?? (note.FilePath is { } sourcePath ? await ReadPreferredEncodingAsync(sourcePath) : null);
        var preferred = await ReadPreferredEncodingAsync(path);
        var pathVersion = expected is null ? await PreferenceStore.GetPreferenceAsync(TextNoteFiles.EncodingKey(path)) : null;
        var fallback = source ?? TextNoteFiles.DefaultEncoding;
        var limit = FileInspectionLimit(Math.Max(content.Length, baseline?.ContentLength ?? 0));
        var encoding = await Task.Run(() => TextNoteFiles.WriteAsync(path, content, fallback, limit, preferred,
            expectedFingerprint: expected, allowNewFileUtf8: expected is null, encodingVersion: pathVersion));
        if (expected is not null) await RememberFileVersionAsync(note, path, content, encoding);
        await RememberEncodingAsync(path, encoding, content);
        return encoding;
    }
}
