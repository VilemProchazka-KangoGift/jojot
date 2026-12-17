using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace JoJot.Services;

/// <summary>
/// Database infrastructure: connection lifecycle, schema, migrations, write lock, and the
/// dedicated DB worker thread. Domain operations live in NoteStore, SessionStore,
/// PreferenceStore, PendingMoveStore.
/// </summary>
/// <remarks>
/// Microsoft.Data.Sqlite has no real async I/O: every "Async" call completes synchronously, so an
/// <c>await</c> never leaves the calling thread. To keep the WPF dispatcher free, every public DB
/// entry point hops onto a single long-lived background thread ("JoJot-DB") via
/// <see cref="RunOnDbThreadAsync(Func{Task})"/>. Items run strictly in FIFO order, one at a time.
/// </remarks>
public static class DatabaseCore
{
    private static SqliteConnection? _rawConnection;
    private static readonly SemaphoreSlim _writeLock = new(1, 1);
    private static readonly TimeSpan WriteLockTimeout = TimeSpan.FromSeconds(10);
    private static string _dbPath = string.Empty;
    private static string _connectionString = string.Empty;
    private static IClock _clock = SystemClock.Instance;

    // ─── Clean-shutdown marker (quick_check policy) ─────────────────────

    /// <summary>
    /// File (next to the database) written after a successful close and deleted on open. Its
    /// presence at open means the previous session shut down cleanly; its content is the UTC date
    /// (ISO yyyy-MM-dd) of the last <c>PRAGMA quick_check</c>.
    /// </summary>
    internal const string CleanShutdownMarkerName = ".clean-shutdown";

    /// <summary>Maximum days between quick_checks, even across a run of clean shutdowns.</summary>
    internal const int QuickCheckMaxIntervalDays = 7;

    private const string MarkerDateFormat = "yyyy-MM-dd";

    /// <summary>Marker path for the open file database; null for in-memory/connection-string opens.</summary>
    private static string? _markerPath;

    /// <summary>Whether the marker existed when the current database was opened.</summary>
    private static bool _markerExisted;

    /// <summary>Date of the last quick_check (from the marker, or this session's run).</summary>
    private static DateOnly? _lastQuickCheck;

    /// <summary>True when the open database is in-memory (no WAL to checkpoint, no marker).</summary>
    private static bool _isInMemory;

    /// <summary>Replaces the clock used for timestamps. For testing only.</summary>
    internal static void SetClock(IClock clock) => _clock = clock;

    internal static IClock Clock => _clock;

    /// <summary>
    /// Optional UI-thread probe (set by App at startup; null in tests). When it returns true,
    /// DB entry points log a one-time warning per caller so the log shows which code paths
    /// still run database work on the WPF dispatcher thread.
    /// </summary>
    internal static Func<bool>? IsUiThread;

    private static readonly HashSet<string> _uiThreadCallersWarned = new(StringComparer.Ordinal);
    private static readonly Lock _uiThreadWarnLock = new();

    /// <summary>Logs a warning the first time <paramref name="caller"/> touches the DB on the UI thread.</summary>
    private static void WarnIfUiThread(string caller)
    {
        if (IsUiThread?.Invoke() != true) return;

        bool firstTime;
        lock (_uiThreadWarnLock)
        {
            firstTime = _uiThreadCallersWarned.Add(caller);
        }
        if (firstTime)
        {
            LogService.Warn("DB access on UI thread from {Caller}", caller);
        }
    }

    // ─── DB worker thread ───────────────────────────────────────────────

    /// <summary>Name of the dedicated database thread.</summary>
    internal const string DbThreadName = "JoJot-DB";

    private static readonly TimeSpan WorkerStopTimeout = TimeSpan.FromSeconds(10);
    private static readonly Lock _workerLock = new();
    private static DbWorker? _worker;

    /// <summary>True only on the dedicated DB worker thread.</summary>
    [ThreadStatic]
    private static bool _isDbThread;

    /// <summary>
    /// True inside DB work even after a (rare) real yield moves its continuation to the thread
    /// pool. Flows with the worker's ExecutionContext, never back to callers: they resume on their
    /// own captured context via a RunContinuationsAsynchronously completion source.
    /// </summary>
    private static readonly AsyncLocal<bool> _inDbWork = new();

    private sealed class DbWorker(Channel<Func<Task>> queue, Thread thread)
    {
        public Channel<Func<Task>> Queue { get; } = queue;
        public Thread Thread { get; } = thread;
    }

    /// <summary>True when the current thread is the dedicated "JoJot-DB" worker thread.</summary>
    internal static bool IsOnDbThread => _isDbThread;

    /// <summary>Nested hops from DB work run inline — enqueueing would self-deadlock the worker.</summary>
    private static bool ShouldRunInline => _isDbThread || _inDbWork.Value;

    /// <summary>
    /// Runs <paramref name="work"/> on the DB worker thread and returns a task that completes with
    /// its outcome (result, exception, or cancellation). Called from DB work itself, runs inline.
    /// </summary>
    internal static Task RunOnDbThreadAsync(Func<Task> work)
    {
        if (ShouldRunInline) return work();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(async () =>
        {
            Task task;
            try
            {
                task = work();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
                return;
            }
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            tcs.TrySetFromTask(task);
        });
        return tcs.Task;
    }

    /// <inheritdoc cref="RunOnDbThreadAsync(Func{Task})"/>
    internal static Task<T> RunOnDbThreadAsync<T>(Func<Task<T>> work)
    {
        if (ShouldRunInline) return work();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(async () =>
        {
            Task<T> task;
            try
            {
                task = work();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
                return;
            }
            await ((Task)task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            tcs.TrySetFromTask(task);
        });
        return tcs.Task;
    }

    private static void Enqueue(Func<Task> item)
    {
        while (true)
        {
            var worker = EnsureWorker();
            if (worker.Queue.Writer.TryWrite(item)) return;

            // A concurrent StopWorker completed this queue — drop it and start a fresh worker.
            lock (_workerLock)
            {
                if (ReferenceEquals(_worker, worker)) _worker = null;
            }
        }
    }

    /// <summary>Starts the DB worker thread if it is not already running.</summary>
    private static DbWorker EnsureWorker()
    {
        lock (_workerLock)
        {
            if (_worker is not null) return _worker;

            var queue = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });
            var thread = new Thread(WorkerLoop)
            {
                Name = DbThreadName,
                IsBackground = true,
            };
            _worker = new DbWorker(queue, thread);
            thread.Start(queue);
            return _worker;
        }
    }

    /// <summary>Completes the queue (already-queued items still drain) and joins the worker thread.</summary>
    private static void StopWorker()
    {
        DbWorker? worker;
        lock (_workerLock)
        {
            worker = _worker;
            _worker = null;
        }
        if (worker is null) return;

        worker.Queue.Writer.TryComplete();
        if (Thread.CurrentThread != worker.Thread && !worker.Thread.Join(WorkerStopTimeout))
        {
            LogService.Warn("DB worker thread did not stop within {TimeoutSeconds}s", WorkerStopTimeout.TotalSeconds);
        }
    }

    private static void WorkerLoop(object? state)
    {
        var reader = ((Channel<Func<Task>>)state!).Reader;
        _isDbThread = true;
        _inDbWork.Value = true;

        // Blocking waits are deliberate: this thread has no synchronization context, and each item
        // must finish before the next starts (FIFO, one at a time). Items capture their own outcome.
        while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (reader.TryRead(out var item))
            {
                try
                {
                    item().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    LogService.Error("DB worker item failed unexpectedly", ex);
                }
            }
        }
    }

    // ─── Write lock / contexts ──────────────────────────────────────────

    internal static async Task AcquireWriteLockAsync(CancellationToken ct = default, [CallerMemberName] string caller = "")
    {
        WarnIfUiThread(caller);

        // Fast path: no external cancellation token — skip linked CTS allocation
        if (ct == default)
        {
            if (!await _writeLock.WaitAsync(WriteLockTimeout).ConfigureAwait(false))
                throw new TimeoutException(
                    $"Failed to acquire database write lock within {WriteLockTimeout.TotalSeconds}s");
            return;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(WriteLockTimeout);
        try
        {
            await _writeLock.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"Failed to acquire database write lock within {WriteLockTimeout.TotalSeconds}s");
        }
    }

    internal static void ReleaseWriteLock() => _writeLock.Release();

    /// <summary>Creates a parameterized command on the connection owned by the DB worker.</summary>
    internal static SqliteCommand CreateCommand(string sql, params (string name, object? value)[] parameters)
    {
        if (!ShouldRunInline)
            throw new InvalidOperationException("Database commands must run on the DB worker.");
        var connection = _rawConnection ?? throw new InvalidOperationException("Database is not open.");
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    /// <summary>The current connection string. Exposed for test verification only.</summary>
    internal static string ConnectionString => _connectionString;

    // ─── Open / close ───────────────────────────────────────────────────

    /// <summary>
    /// Opens (or creates) the SQLite database at the specified path.
    /// Enables WAL journal mode, NORMAL synchronous, and foreign keys.
    /// Starts the DB worker thread first; the open itself runs on it.
    /// </summary>
    public static Task OpenAsync(string dbPath)
    {
        EnsureWorker();
        return RunOnDbThreadAsync(() => OpenCoreAsync(dbPath));
    }

    private static async Task OpenCoreAsync(string dbPath)
    {
        _dbPath = dbPath;
        var dbDirectory = Path.GetDirectoryName(dbPath)!;
        Directory.CreateDirectory(dbDirectory);

        _isInMemory = false;
        _markerPath = null;

        var connStrBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 5,
        };
        _connectionString = connStrBuilder.ToString();

        _rawConnection = new SqliteConnection(_connectionString);
        await _rawConnection.OpenAsync().ConfigureAwait(false);
        try { await ReadSupportedVersionAsync().ConfigureAwait(false); }
        catch
        {
            await _rawConnection.DisposeAsync().ConfigureAwait(false);
            _rawConnection = null;
            throw;
        }

        // Do not touch the marker or journal settings of a newer database.
        _markerPath = Path.Combine(dbDirectory, CleanShutdownMarkerName);
        (_markerExisted, _lastQuickCheck) = ConsumeCleanShutdownMarker(_markerPath);
        await ExecuteRawPragmaAsync(
            "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;")
            .ConfigureAwait(false);

        LogService.Info("Database opened: {DbPath}", dbPath);
    }

    /// <summary>
    /// Opens the database using a pre-built connection string (no file path processing).
    /// For integration tests with in-memory SQLite.
    /// </summary>
    internal static Task OpenWithConnectionStringAsync(string connectionString)
    {
        EnsureWorker();
        return RunOnDbThreadAsync(() => OpenWithConnectionStringCoreAsync(connectionString));
    }

    private static async Task OpenWithConnectionStringCoreAsync(string connectionString)
    {
        _dbPath = ":memory:";
        _connectionString = connectionString;
        _isInMemory = IsInMemoryConnectionString(connectionString);
        _markerPath = null;
        _markerExisted = false;
        _lastQuickCheck = null;

        _rawConnection = new SqliteConnection(_connectionString);
        await _rawConnection.OpenAsync().ConfigureAwait(false);

        await ExecuteRawPragmaAsync("PRAGMA foreign_keys=ON;").ConfigureAwait(false);

    }

    /// <summary>
    /// Closes and disposes the database connection, then stops the DB worker thread (work queued
    /// before the close still runs first). Safe to call repeatedly, and safe to block on from the
    /// UI thread: nothing on the worker ever marshals back to the dispatcher.
    /// </summary>
    public static async Task CloseAsync()
    {
        await RunOnDbThreadAsync(CloseCoreAsync).ConfigureAwait(false);

        // Called from DB work itself, the worker cannot join itself; it keeps serving the queue.
        if (!ShouldRunInline)
        {
            StopWorker();
        }
    }

    private static async Task CloseCoreAsync()
    {
        if (_rawConnection is not null)
        {
            if (!_isInMemory)
            {
                await CheckpointWalCoreAsync().ConfigureAwait(false);
            }

            await _rawConnection.CloseAsync().ConfigureAwait(false);
            _rawConnection.Dispose();
            _rawConnection = null;
            LogService.Info("Database connection closed.");

            if (_markerPath is not null)
            {
                WriteCleanShutdownMarker(_markerPath, _lastQuickCheck);
            }
        }
    }

    /// <summary>
    /// Folds the WAL back into the main file and truncates it, so the next startup does not replay
    /// a multi-MB log. Best-effort: a failure (e.g. a reader still holding the WAL) only logs.
    /// </summary>
    private static async Task CheckpointWalCoreAsync()
    {
        try
        {
            await ExecuteRawPragmaAsync("PRAGMA wal_checkpoint(TRUNCATE);").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogService.Warn("WAL checkpoint on close failed", ex);
        }
    }

    /// <summary>
    /// Reads and deletes the clean-shutdown marker. Returns whether it existed and the last
    /// quick_check date it recorded. If it cannot be deleted it is treated as absent (so the
    /// integrity check runs), because a marker left on disk would vouch for a later crash.
    /// </summary>
    private static (bool Existed, DateOnly? LastCheck) ConsumeCleanShutdownMarker(string markerPath)
    {
        try
        {
            if (!File.Exists(markerPath)) return (false, null);

            string content = File.ReadAllText(markerPath).Trim();
            File.Delete(markerPath);

            DateOnly? lastCheck = DateOnly.TryParseExact(
                content, MarkerDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed
                : null;
            return (true, lastCheck);
        }
        catch (Exception ex)
        {
            LogService.Warn("Could not consume clean-shutdown marker {MarkerPath}", markerPath, ex);
            return (false, null);
        }
    }

    /// <summary>Writes the clean-shutdown marker after a successful close. Best-effort.</summary>
    private static void WriteCleanShutdownMarker(string markerPath, DateOnly? lastCheck)
    {
        try
        {
            File.WriteAllText(markerPath, lastCheck?.ToString(MarkerDateFormat, CultureInfo.InvariantCulture) ?? string.Empty);
        }
        catch (Exception ex)
        {
            LogService.Warn("Could not write clean-shutdown marker {MarkerPath}", markerPath, ex);
        }
    }

    /// <summary>True for <c>:memory:</c>, empty data source, or <c>Mode=Memory</c> connection strings.</summary>
    private static bool IsInMemoryConnectionString(string connectionString)
    {
        var builder = new SqliteConnectionStringBuilder(connectionString);
        return builder.Mode == SqliteOpenMode.Memory
            || string.IsNullOrEmpty(builder.DataSource)
            || string.Equals(builder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The quick_check policy. Run it when the previous shutdown was not clean (no marker: crash,
    /// power loss, first run), when the last-check date is unknown or in the future (clock moved
    /// back), or when it is <see cref="QuickCheckMaxIntervalDays"/> or more days old.
    /// </summary>
    internal static bool ShouldRunQuickCheck(bool markerExisted, DateOnly? lastCheck, DateOnly today)
    {
        if (!markerExisted || lastCheck is not { } last) return true;

        int daysSince = today.DayNumber - last.DayNumber;
        return daysSince < 0 || daysSince >= QuickCheckMaxIntervalDays;
    }

    // ─── Schema ─────────────────────────────────────────────────────────

    /// <summary>
    /// Current schema version stamped into PRAGMA user_version after schema creation + migrations.
    /// v1 = base tables + window_state + file_path columns + idx_notes_desktop index.
    /// v2 = idx_notes_desktop recreated as (desktop_guid, pinned DESC, sort_order) to match the
    ///      tab-load ORDER BY pinned DESC, sort_order ASC (no temp b-tree sort).
    /// Increment when adding any schema change, and guard the new migration on the old version.
    /// </summary>
    internal const int CurrentSchemaVersion = 2;

    // Preserve the original EF-created column types, defaults, keys, and index names. This is
    // only used for empty databases; changing the storage implementation is not a schema upgrade.
    private const string SchemaSql = """
        CREATE TABLE "app_state" (
            "id" INTEGER NOT NULL CONSTRAINT "PK_app_state" PRIMARY KEY AUTOINCREMENT,
            "desktop_guid" TEXT NOT NULL,
            "desktop_name" TEXT NULL,
            "desktop_index" INTEGER NULL,
            "window_left" REAL NULL,
            "window_top" REAL NULL,
            "window_width" REAL NULL,
            "window_height" REAL NULL,
            "active_tab_id" INTEGER NULL,
            "scroll_offset" REAL NULL,
            "window_state" TEXT NULL
        );
        CREATE TABLE "notes" (
            "id" INTEGER NOT NULL CONSTRAINT "PK_notes" PRIMARY KEY AUTOINCREMENT,
            "desktop_guid" TEXT NOT NULL,
            "name" TEXT NULL,
            "content" TEXT NOT NULL DEFAULT '',
            "pinned" INTEGER NOT NULL DEFAULT 0,
            "created_at" TEXT NOT NULL DEFAULT (datetime('now')),
            "updated_at" TEXT NOT NULL DEFAULT (datetime('now')),
            "sort_order" INTEGER NOT NULL DEFAULT 0,
            "editor_scroll_offset" INTEGER NOT NULL DEFAULT 0,
            "cursor_position" INTEGER NOT NULL DEFAULT 0,
            "file_path" TEXT NULL
        );
        CREATE TABLE "pending_moves" (
            "id" INTEGER NOT NULL CONSTRAINT "PK_pending_moves" PRIMARY KEY AUTOINCREMENT,
            "window_id" TEXT NOT NULL,
            "from_desktop" TEXT NOT NULL,
            "to_desktop" TEXT NULL,
            "detected_at" TEXT NOT NULL DEFAULT (datetime('now'))
        );
        CREATE TABLE "preferences" (
            "key" TEXT NOT NULL CONSTRAINT "PK_preferences" PRIMARY KEY,
            "value" TEXT NOT NULL
        );
        CREATE UNIQUE INDEX "IX_app_state_desktop_guid" ON "app_state" ("desktop_guid");
        CREATE INDEX "idx_notes_desktop" ON "notes" ("desktop_guid", "pinned" DESC, "sort_order");
        """;

    /// <summary>Reads PRAGMA user_version (0 on a freshly created database).</summary>
    internal static Task<int> GetUserVersionAsync() => RunOnDbThreadAsync(GetUserVersionCoreAsync);

    private static async Task<int> GetUserVersionCoreAsync()
    {
        await using var cmd = _rawConnection!.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        var result = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
        return Convert.ToInt32(result);
    }

    private static async Task<int> ReadSupportedVersionAsync()
    {
        int version = await GetUserVersionCoreAsync().ConfigureAwait(false);
        if (version > CurrentSchemaVersion)
            throw new NotSupportedException($"This database uses schema version {version}. Open it with a newer version of JoJot.");
        return version;
    }

    private static async Task SetUserVersionCoreAsync(int version)
    {
        // PRAGMA does not support parameters; version is a compile-time constant at call sites.
        await ExecuteRawPragmaAsync($"PRAGMA user_version = {version};").ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the schema in an empty database. Existing databases are left to migrations and
    /// integrity checking: filling in missing tables would hide partial corruption.
    /// </summary>
    public static Task<bool> EnsureSchemaAsync() => RunOnDbThreadAsync(EnsureSchemaCoreAsync);

    private static async Task<bool> EnsureSchemaCoreAsync()
    {
        if (await ReadSupportedVersionAsync().ConfigureAwait(false) == CurrentSchemaVersion)
        {
            LogService.Info("Schema is current (v{Version}) — skipping schema creation", CurrentSchemaVersion);
            return false;
        }

        using var command = CreateCommand(
            "SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND rootpage IS NOT NULL AND substr(name, 1, 7) <> 'sqlite_');");
        if (Convert.ToInt64(await command.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) == 0)
        {
            using var transaction = command.Connection!.BeginTransaction();
            command.Transaction = transaction;
            command.CommandText = SchemaSql;
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            transaction.Commit();
        }
        LogService.Info("Schema creation checked for an unstamped database.");
        return true;
    }

    /// <summary>
    /// Checks page-level integrity (<c>PRAGMA quick_check</c>, when <see cref="ShouldRunQuickCheck"/>
    /// says it is due) and that all expected tables exist in sqlite_master.
    /// Returns true if the database is healthy; false if corrupt or tables are missing.
    /// </summary>
    public static Task<bool> VerifyIntegrityAsync(CancellationToken ct = default) =>
        RunOnDbThreadAsync(() => VerifyIntegrityCoreAsync(ct));

    private static readonly string[] RequiredTables = ["notes", "app_state", "pending_moves", "preferences"];

    private static async Task<bool> VerifyIntegrityCoreAsync(CancellationToken ct)
    {
        await AcquireWriteLockAsync(ct).ConfigureAwait(false);
        try
        {
            // Page-level integrity: quick_check catches on-disk corruption that a table-existence
            // check cannot, but it reads every page. Skip it after a clean shutdown unless the last
            // check is a week old; in-memory databases (tests) have no marker and always run it.
            var today = DateOnly.FromDateTime(_clock.UtcNow);
            bool runQuickCheck = _markerPath is null || ShouldRunQuickCheck(_markerExisted, _lastQuickCheck, today);
            if (runQuickCheck)
            {
                await using var checkCmd = _rawConnection!.CreateCommand();
                checkCmd.CommandText = "PRAGMA quick_check;";
                await using var reader = await checkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (!await reader.ReadAsync(ct).ConfigureAwait(false))
                    return false;
                string quickCheck = reader.GetString(0);
                if (!string.Equals(quickCheck, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    LogService.Error("PRAGMA quick_check returned: {Result}", quickCheck);
                    return false;
                }
                _lastQuickCheck = today;
            }
            else
            {
                LogService.Info("Skipping PRAGMA quick_check (clean shutdown, last check {LastCheck})", _lastQuickCheck);
            }

            // Schema completeness: every expected table must exist (one sqlite_master query).
            var present = new HashSet<string>(StringComparer.Ordinal);
            await using (var cmd = _rawConnection!.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT name FROM sqlite_master WHERE type='table' AND name IN ('notes','app_state','pending_moves','preferences');";
                await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    present.Add(reader.GetString(0));
                }
            }

            foreach (var table in RequiredTables)
            {
                if (!present.Contains(table))
                {
                    LogService.Warn("Expected table {Table} is missing", table);
                    return false;
                }
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is not corruption — never let it trigger destructive recovery.
            throw;
        }
        catch (Exception ex)
        {
            // Only DEFINITE corruption signals above (missing table / quick_check != ok) return false,
            // because the caller responds to false by moving the DB aside and creating an empty one.
            // An unexpected/transient error here (IO hiccup, etc.) must NOT nuke the user's database —
            // assume healthy and let the first real query surface any genuine problem.
            LogService.Error("VerifyIntegrityAsync failed unexpectedly — assuming healthy to avoid destructive recovery", ex);
            return true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Handles database corruption: closes the connection, renames the corrupt file to .corrupt,
    /// then recreates a fresh database with the full schema.
    /// </summary>
    public static Task HandleCorruptionAsync(string dbPath) =>
        RunOnDbThreadAsync(() => HandleCorruptionCoreAsync(dbPath));

    private static async Task HandleCorruptionCoreAsync(string dbPath)
    {
        LogService.Error("Database corruption detected — backing up and recreating");

        // Release the connection and the driver's pooled physical handles before moving the file.
        if (_rawConnection is not null)
        {
            await _rawConnection.DisposeAsync().ConfigureAwait(false);
            _rawConnection = null;
        }
        SqliteConnection.ClearAllPools();

        string corruptPath = dbPath + ".corrupt";
        MoveOrDeleteCorruptFile(dbPath, corruptPath);
        // The -wal and -shm sidecars belong to the corrupt DB. A stale WAL left next to the fresh
        // file would be replayed into it and re-corrupt it, so move them out of the way too.
        MoveOrDeleteCorruptFile(dbPath + "-wal", corruptPath + "-wal");
        MoveOrDeleteCorruptFile(dbPath + "-shm", corruptPath + "-shm");
        LogService.Warn("Corrupt database backed up to: {CorruptPath}", corruptPath);

        await OpenCoreAsync(dbPath).ConfigureAwait(false);
        await EnsureSchemaCoreAsync().ConfigureAwait(false);

        LogService.Info("Fresh database created after corruption recovery.");
    }

    /// <summary>Moves <paramref name="source"/> to <paramref name="dest"/> (replacing dest), if it exists.</summary>
    private static void MoveOrDeleteCorruptFile(string source, string dest)
    {
        if (!File.Exists(source)) return;
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(source, dest);
    }

    // ─── Raw SQL helpers ────────────────────────────────────────────────

    /// <summary>
    /// Executes a non-query SQL command. Serialized through the write lock.
    /// </summary>
    public static Task ExecuteNonQueryAsync(string sql) =>
        RunOnDbThreadAsync(() => ExecuteNonQueryCoreAsync(sql, []));

    /// <summary>
    /// Executes a parameterized non-query SQL command. Serialized through the write lock.
    /// </summary>
    public static Task ExecuteNonQueryAsync(string sql, params (string name, object? value)[] parameters) =>
        RunOnDbThreadAsync(() => ExecuteNonQueryCoreAsync(sql, parameters));

    private static async Task ExecuteNonQueryCoreAsync(string sql, (string name, object? value)[] parameters)
    {
        await AcquireWriteLockAsync().ConfigureAwait(false);
        try
        {
            await using var cmd = CreateCommand(sql, parameters);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogService.Error("ExecuteNonQueryAsync failed: {Sql}", sql, ex);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Executes a scalar SQL query. Serialized through the write lock.
    /// </summary>
    public static Task<T> ExecuteScalarAsync<T>(string sql) =>
        RunOnDbThreadAsync(() => ExecuteScalarCoreAsync<T>(sql));

    private static async Task<T> ExecuteScalarCoreAsync<T>(string sql)
    {
        await AcquireWriteLockAsync().ConfigureAwait(false);
        try
        {
            await using var cmd = _rawConnection!.CreateCommand();
            cmd.CommandText = sql;
            var result = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
            return (T)Convert.ChangeType(result!, typeof(T));
        }
        catch (Exception ex)
        {
            LogService.Error("ExecuteScalarAsync failed: {Sql}", sql, ex);
            throw;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    // ─── Migrations ─────────────────────────────────────────────────────

    /// <summary>
    /// Runs pending schema migrations. Idempotent — safe to run on every launch.
    /// </summary>
    public static Task RunPendingMigrationsAsync() => RunOnDbThreadAsync(RunPendingMigrationsCoreAsync);

    private static async Task RunPendingMigrationsCoreAsync()
    {
        int version = await ReadSupportedVersionAsync().ConfigureAwait(false);
        if (version == CurrentSchemaVersion)
        {
            LogService.Info("Schema stamp current (v{Version}) — skipping migration probes", CurrentSchemaVersion);
            return;
        }

        bool hasWindowState = await ColumnExistsCoreAsync("app_state", "window_state").ConfigureAwait(false);
        if (!hasWindowState)
        {
            await ExecuteNonQueryCoreAsync("ALTER TABLE app_state ADD COLUMN window_state TEXT;", []).ConfigureAwait(false);
            LogService.Info("Migration: added window_state column to app_state");
        }

        bool hasFilePath = await ColumnExistsCoreAsync("notes", "file_path").ConfigureAwait(false);
        if (!hasFilePath)
        {
            await ExecuteNonQueryCoreAsync("ALTER TABLE notes ADD COLUMN file_path TEXT;", []).ConfigureAwait(false);
            LogService.Info("Migration: added file_path column to notes");
        }

        // Index for the hot per-desktop note queries. Existing installs need this explicit,
        // idempotent creation using the same name as the original EF-created schema.
        // v1 → v2: v1 created it all-ascending; drop and recreate with pinned DESC so the load query's
        // ORDER BY pinned DESC, sort_order walks the index. Version 0 also rebuilds: it may be a
        // pre-stamp install carrying the ascending index (on a fresh DB the rebuild is trivially cheap).
        if (version < 2)
        {
            await ExecuteNonQueryCoreAsync("DROP INDEX IF EXISTS idx_notes_desktop;", []).ConfigureAwait(false);
            LogService.Info("Migration v{FromVersion}→v2: rebuilding idx_notes_desktop with pinned DESC", version);
        }
        await ExecuteNonQueryCoreAsync(
            "CREATE INDEX IF NOT EXISTS idx_notes_desktop ON notes(desktop_guid, pinned DESC, sort_order);", [])
            .ConfigureAwait(false);

        if (hasWindowState && hasFilePath)
        {
            LogService.Info("No pending column migrations.");
        }

        await SetUserVersionCoreAsync(CurrentSchemaVersion).ConfigureAwait(false);
        LogService.Info("Schema stamped at v{Version}", CurrentSchemaVersion);
    }

    // ─── Private helpers ────────────────────────────────────────────────

    private static async Task<bool> ColumnExistsCoreAsync(string table, string column)
    {
        bool found = false;
        await AcquireWriteLockAsync().ConfigureAwait(false);
        try
        {
            await using var cmd = _rawConnection!.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info({table});";
            await using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            while (reader.Read())
            {
                if (reader.GetString(1) == column)
                {
                    found = true;
                    break;
                }
            }
        }
        finally
        {
            _writeLock.Release();
        }
        return found;
    }

    private static async Task ExecuteRawPragmaAsync(string sql, [CallerMemberName] string caller = "")
    {
        WarnIfUiThread(caller);
        await using var cmd = _rawConnection!.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}
