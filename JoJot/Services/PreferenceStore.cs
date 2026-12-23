
using System.Globalization;

namespace JoJot.Services;

/// <summary>
/// CRUD operations for the preferences table.
/// </summary>
public static class PreferenceStore
{
    private static Dictionary<string, string>? _cache;
    private static readonly Lock _cacheLock = new();

    /// <summary>
    /// Loads every preference row into the in-memory cache. Called once at startup after the
    /// schema is ensured. Returns the loaded map so callers can reconcile external snapshots.
    /// </summary>
    public static Task<IReadOnlyDictionary<string, string>> InitializeCacheAsync(CancellationToken ct = default) =>
        DatabaseCore.RunOnDbThreadAsync(() => InitializeCacheCoreAsync(ct));

    private static async Task<IReadOnlyDictionary<string, string>> InitializeCacheCoreAsync(CancellationToken ct = default)
    {
        await using var cmd = DatabaseCore.CreateCommand("SELECT key, value FROM preferences WHERE key NOT GLOB 'file_version_*';");
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var all = new Dictionary<string, string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            all.Add(reader.GetString(0), reader.GetString(1));
        lock (_cacheLock)
        {
            _cache = new Dictionary<string, string>(all);
        }
        return (IReadOnlyDictionary<string, string>)all;
    }

    /// <summary>
    /// Seeds the cache from a disk snapshot before the database is open, so language/theme
    /// reads during early startup are instant. A later InitializeCacheAsync replaces it with
    /// database truth. No-op if the real cache is already loaded.
    /// </summary>
    public static void PreloadProvisional(IReadOnlyDictionary<string, string> snapshot)
    {
        lock (_cacheLock)
        {
            _cache ??= new Dictionary<string, string>(snapshot);
        }
    }

    /// <summary>Clears the cache so tests start from an uncached state.</summary>
    internal static void ResetCacheForTests()
    {
        lock (_cacheLock)
        {
            _cache = null;
        }
    }

    /// <summary>
    /// Gets a preference value by key. Returns null if the key doesn't exist.
    /// </summary>
    public static Task<string?> GetPreferenceAsync(string key, CancellationToken ct = default)
    {
        // File versions follow note lifetime via SQLite triggers and never belong in the UI cache.
        if (key.StartsWith("file_version_", StringComparison.Ordinal))
            return DatabaseCore.RunOnDbThreadAsync(() => GetPreferenceCoreAsync(key, ct));
        // Cache hit: answered synchronously on the caller's thread (no DB hop, no thread switch).
        lock (_cacheLock)
        {
            if (_cache is not null)
                return Task.FromResult<string?>(_cache.TryGetValue(key, out var cached) ? cached : null);
        }
        return DatabaseCore.RunOnDbThreadAsync(() => GetPreferenceCoreAsync(key, ct));
    }

    private static async Task<string?> GetPreferenceCoreAsync(string key, CancellationToken ct)
    {
        try
        {
            await using var cmd = DatabaseCore.CreateCommand("SELECT value FROM preferences WHERE key=@key LIMIT 1;", ("@key", key));
            var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            LogService.Error("GetPreferenceAsync failed for key: {Key}", key, ex);
            return null;
        }
    }

    /// <summary>
    /// Upserts a preference value. Uses raw SQL for ON CONFLICT upsert.
    /// </summary>
    public static Task SetPreferenceAsync(string key, string value) =>
        DatabaseCore.RunOnDbThreadAsync(() => SetPreferenceCoreAsync(key, value));

    internal const string ShortcutModifiers = "hotkey_modifiers";
    internal const string ShortcutKey = "hotkey_vk";

    internal static Task SetGlobalShortcutAsync(uint modifiers, uint key) =>
        DatabaseCore.RunOnDbThreadAsync(() => SetGlobalShortcutCoreAsync(
            modifiers.ToString(CultureInfo.InvariantCulture), key.ToString(CultureInfo.InvariantCulture)));

    private static async Task SetGlobalShortcutCoreAsync(string modifiers, string key)
    {
        await DatabaseCore.AcquireWriteLockAsync().ConfigureAwait(false);
        try
        {
            // A single SQLite statement commits both rows or neither. Publish only after success.
            await using var cmd = DatabaseCore.CreateCommand("""
                INSERT INTO preferences (key, value) VALUES (@modifiersKey, @modifiers), (@vkKey, @vk)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """, ("@modifiersKey", ShortcutModifiers), ("@modifiers", modifiers), ("@vkKey", ShortcutKey), ("@vk", key));
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            Publish((ShortcutModifiers, modifiers), (ShortcutKey, key));
        }
        finally
        {
            DatabaseCore.ReleaseWriteLock();
        }
    }

    private static void Publish(params ReadOnlySpan<(string Key, string Value)> changes)
    {
        lock (_cacheLock)
        {
            if (_cache is not null)
                foreach (var (key, value) in changes)
                    _cache[key] = value;
        }
        StartupSnapshot.UpdatePreferences(changes);
    }

    private static async Task SetPreferenceCoreAsync(string key, string value)
    {
        await DatabaseCore.AcquireWriteLockAsync().ConfigureAwait(false);
        try
        {
            await using var cmd = DatabaseCore.CreateCommand(
                "INSERT INTO preferences (key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value=@value;",
                ("@key", key), ("@value", value));
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            if (key.StartsWith("file_version_", StringComparison.Ordinal)) return;
            Publish((key, value));
        }
        catch (Exception ex)
        {
            LogService.Error("SetPreferenceAsync failed for key: {Key}", key, ex);
            throw;
        }
        finally
        {
            DatabaseCore.ReleaseWriteLock();
        }
    }
}
