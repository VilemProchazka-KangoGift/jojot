using System.Text;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using JoJot.Resources;

namespace JoJot.AvaloniaExperiment;

internal static partial class TextNoteFiles
{
    internal const int ImportLimit = 500 * 1024;
    internal static readonly Encoding DefaultEncoding = new UTF8Encoding(true, true);
    private static readonly Encoding[] BomEncodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        DefaultEncoding, new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true),
    ];
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    private static readonly Encoding Windows1250 = Legacy(1250);
    private static readonly Encoding Windows1252 = Legacy(1252);

    internal static string EncodingKey(string path)
    {
        var full = Path.GetFullPath(path);
        // Keep existing Windows preferences. Old case-folded Unix hints are ambiguous.
        var key = OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
        var prefix = OperatingSystem.IsWindows() ? "file_encoding_" : "file_encoding_exact_";
        return prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    internal static Encoding? GetLegacyEncoding(int codePage) => codePage switch
    {
        1250 => Windows1250,
        1252 => Windows1252,
        _ => null,
    };

    private static Encoding Legacy(int codePage)
    {
        var encoding = (Encoding)CodePagesEncodingProvider.Instance.GetEncoding(codePage)!.Clone();
        encoding.EncoderFallback = EncoderFallback.ExceptionFallback;
        encoding.DecoderFallback = DecoderFallback.ExceptionFallback;
        return encoding;
    }

    internal sealed class FileTooLargeException(string message) : IOException(message);
    internal sealed class SaveConflictException() : IOException("The destination changed during save. Please retry.");
    internal sealed record Document(string Content, Encoding Encoding);

    internal static string Fingerprint(string content, Encoding encoding)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(encoding.GetPreamble());
        hash.AppendData(encoding.GetBytes(content));
        var digest = Convert.ToHexString(hash.GetHashAndReset());
        return GetLegacyEncoding(encoding.CodePage) is null ? digest : $"{digest}:{encoding.CodePage}";
    }

    // Some legacy byte sequences are also valid UTF-8. Trust the per-note code
    // page only for the exact bytes we imported or wrote.
    private static Encoding? VerifiedLegacy(string? version, string? digest) =>
        version is { Length: 69 } && version[64] == ':' && version[..64] == digest &&
        int.TryParse(version.AsSpan(65), out var codePage) ? GetLegacyEncoding(codePage) : null;

    internal static async Task<Document> ReadAsync(string path, int limit = ImportLimit, Encoding? preferred = null,
        string? version = null)
    {
        await using var file = Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Detect(await ReadBytesAsync(file, path, limit).ConfigureAwait(false), path, preferred, version);
    }

    internal static async Task<Encoding> WriteAsync(string path, string content, Encoding fallback, int inspectionLimit,
        Encoding? preferred = null, Action? beforeCommit = null, string? expectedFingerprint = null, Action? beforeReplace = null,
        bool allowNewFileUtf8 = false, string? encodingVersion = null)
    {
        path = Path.GetFullPath(path);
        await using var original = OpenExisting(path);
        var identity = original is null ? default : GetIdentity(original);
        UnixFileMode? unixMode = !OperatingSystem.IsWindows() && original is not null
            ? File.GetUnixFileMode(path) : null;
        // Compare the exact bytes on the handle used for the replacement check. Only
        // an explicit Save As (with the picker overwrite prompt) may omit the baseline.
        var initial = original is null ? null : await HashFileAsync(original).ConfigureAwait(false);
        var verified = VerifiedLegacy(expectedFingerprint, initial);
        if (verified is null && expectedFingerprint is not null && initial != expectedFingerprint)
            throw new SaveConflictException();
        verified ??= VerifiedLegacy(encodingVersion, initial);
        var encoding = verified ?? fallback;
        if (verified is null && original is { Length: > 0 })
        {
            original.Position = 0;
            encoding = original.Length <= Math.Min(inspectionLimit, ImportLimit)
                ? Detect(await ReadBytesAsync(original, path, inspectionLimit).ConfigureAwait(false), path, preferred).Encoding
                : await DetectLargeFileAsync(original, path, preferred).ConfigureAwait(false);
        }
        byte[] bytes;
        try { bytes = encoding.GetBytes(content); }
        catch (EncoderFallbackException) when (allowNewFileUtf8 && original is null && GetLegacyEncoding(encoding.CodePage) is not null)
        {
            // Save As to a new file can represent the complete draft without
            // changing an existing file's encoding or replacing characters.
            encoding = DefaultEncoding;
            bytes = encoding.GetBytes(content);
        }
        var stagingPath = Path.Combine(Path.GetDirectoryName(path)!, $".jojot-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var staging = CreateStagingFile(stagingPath, unixMode.HasValue))
            {
                created = true;
                await staging.WriteAsync(encoding.GetPreamble()).ConfigureAwait(false);
                await staging.WriteAsync(bytes).ConfigureAwait(false);
                staging.Flush(flushToDisk: true);
            }
            if (unixMode is { } mode && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(stagingPath, mode);

            beforeCommit?.Invoke();
            if (original is null)
                File.Move(stagingPath, path, overwrite: false);
            else
            {
                using var current = OpenExisting(path);
                if (current is null || GetIdentity(current) != identity)
                    throw new IOException($"The destination changed while saving {Path.GetFileName(path)}.");

                if (await HashFileAsync(current).ConfigureAwait(false) != initial)
                    throw new SaveConflictException();

                // Release Windows handles for replacement, then verify the displaced
                // bytes so a last-moment change remains recoverable.
                current.Dispose();
                original.Dispose();
                var backup = stagingPath + ".bak";
                beforeReplace?.Invoke();
                File.Replace(stagingPath, path, backup);
                try
                {
                    await using var displaced = Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (await HashFileAsync(displaced).ConfigureAwait(false) != initial)
                        throw new SaveConflictException();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Saved, but the previous file could not be verified. Recovery copy: {backup}", ex);
                }
                File.Delete(backup);
            }
            return encoding;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(stagingPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    JoJot.Services.LogService.Warn("Could not remove the external save staging file {Path}", stagingPath, ex);
                }
            }
        }
    }

    private static async Task<string> HashFileAsync(FileStream file) =>
        Convert.ToHexString(await SHA256.HashDataAsync(file).ConfigureAwait(false));

    // The import limit bounds allocations, not the size of an existing save target.
    private static async Task<Encoding> DetectLargeFileAsync(FileStream file, string path, Encoding? preferred)
    {
        var prefix = new byte[(int)Math.Min(4, file.Length)];
        await file.ReadExactlyAsync(prefix).ConfigureAwait(false);
        var bom = Array.Find(BomEncodings, e => prefix.AsSpan().StartsWith(e.GetPreamble()));
        var buffer = new char[8192];
        async Task<int?> InspectAsync(Encoding encoding, string distinctive = "")
        {
            file.Position = bom?.GetPreamble().Length ?? 0;
            using var reader = new StreamReader(file, encoding, false, 8192, leaveOpen: true);
            int score = 0;
            try
            {
                int count;
                while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        var c = buffer[i];
                        if (IsBinaryControl(c)) return null;
                        if (distinctive.Contains(c)) score++;
                        if (encoding == Utf8 && c >= 128) score = 1;
                    }
                }
                return score;
            }
            catch (DecoderFallbackException) { return null; }
        }

        if (bom is not null)
            return await InspectAsync(bom).ConfigureAwait(false) is null ? throw BinaryFile(path) : bom;
        var utf8 = await InspectAsync(Utf8).ConfigureAwait(false);
        if (utf8.HasValue && (preferred is null || utf8 > 0)) return Utf8;
        if (preferred is not null && await InspectAsync(preferred).ConfigureAwait(false) is not null) return preferred;
        var central = await InspectAsync(Windows1250, "ąĄćĆęĘłŁńŃőŐřŘśŚťŤůŮűŰźŹżŻ").ConfigureAwait(false);
        var western = await InspectAsync(Windows1252, "œŒÿŸ").ConfigureAwait(false);
        if (western.HasValue && (!central.HasValue || western > central)) return Windows1252;
        return central.HasValue ? Windows1250 : throw BinaryFile(path);
    }

    private static bool IsBinaryControl(char c) =>
        char.IsControl(c) && c is not ('\t' or '\n' or '\r' or '\f' or '\v' or '\u001b');

    private static FileStream? OpenExisting(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
                throw new UnauthorizedAccessException($"Cannot replace {Path.GetFileName(path)}.");
            return Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException) { return null; }
    }

    private static unsafe (ulong Volume, ulong Low, ulong High) GetIdentity(FileStream file)
    {
        if (!OperatingSystem.IsWindows())
        {
            // POSIX fstat identifies the open file even if its path is renamed.
            // Darwin and Linux put st_ino at offset 8; Darwin's st_dev is 32-bit.
            byte* buffer = stackalloc byte[512];
            if (FStat(checked((int)file.SafeFileHandle.DangerousGetHandle()), buffer) != 0)
                throw new IOException("Could not determine the destination file identity.",
                    new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
            var device = OperatingSystem.IsMacOS() ? *(uint*)buffer : *(ulong*)buffer;
            return (device, *(ulong*)(buffer + 8), 0);
        }
        if (!GetFileInformationByHandleEx(file.SafeFileHandle, 18, out var identity, 24))
            throw new IOException("Could not determine the destination file identity.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        return (identity.Volume, identity.Low, identity.High);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity
    {
        public ulong Volume;
        public ulong Low;
        public ulong High;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out FileIdentity identity, uint size);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int FStat(int file, byte* stat);

    internal static FileStream CreateStagingFile(string path, bool replacing)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (replacing && !OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share) =>
        new(path, mode, access, share, bufferSize: 4096, useAsync: true);

    internal static async Task<(Document Current, Document? Corrected)> ReadLegacyCorrectionAsync(
        string path, int limit, Encoding? preferred, Encoding requested, string? version = null)
    {
        await using var file = Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = await ReadBytesAsync(file, path, limit).ConfigureAwait(false);
        var current = Detect(bytes, path, preferred, version);
        return (current, GetLegacyEncoding(current.Encoding.CodePage) is null ? null : Decode(bytes, 0, requested, path));
    }

    private static async Task<byte[]> ReadBytesAsync(FileStream file, string path, int limit)
    {
        if (file.Length > limit)
            throw new FileTooLargeException(string.Format(Strings.Drop_TooLarge, Path.GetFileName(path)));

        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes).ConfigureAwait(false);
        return bytes;
    }

    private static Document Detect(byte[] bytes, string path, Encoding? preferred, string? version = null)
    {
        if (version is { Length: 69 } && VerifiedLegacy(version, Convert.ToHexString(SHA256.HashData(bytes))) is { } known)
            return Decode(bytes, 0, known, path);
        foreach (var encoding in BomEncodings)
        {
            var preamble = encoding.GetPreamble();
            if (bytes.AsSpan().StartsWith(preamble))
                return Decode(bytes, preamble.Length, encoding, path);
        }
        var utf8 = TryDecode(bytes, 0, Utf8);
        if (utf8 is not null && (preferred is null || Array.Exists(bytes, value => value >= 0x80)))
            return new Document(utf8, Utf8);

        if (preferred is not null && TryDecode(bytes, 0, preferred) is { } remembered)
            return new Document(remembered, preferred);

        var central = TryDecode(bytes, 0, Windows1250);
        var western = TryDecode(bytes, 0, Windows1252);
        if (western is not null && (central is null || Score(western, "œŒÿŸ") > Score(central, "ąĄćĆęĘłŁńŃőŐřŘśŚťŤůŮűŰźŹżŻ")))
            return new Document(western, Windows1252);
        if (central is not null)
            return new Document(central, Windows1250);
        throw BinaryFile(path);
    }

    private static int Score(string text, string distinctiveLetters) =>
        text.Count(character => distinctiveLetters.Contains(character));

    private static Document Decode(byte[] bytes, int offset, Encoding encoding, string path) =>
        TryDecode(bytes, offset, encoding) is { } text ? new Document(text, encoding) : throw BinaryFile(path);

    private static string? TryDecode(byte[] bytes, int offset, Encoding encoding)
    {
        string text;
        try
        {
            text = encoding.GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        foreach (var character in text)
            if (IsBinaryControl(character))
                return null;
        return text;
    }

    private static InvalidDataException BinaryFile(string path) =>
        new(string.Format(Strings.Drop_Binary, Path.GetFileName(path)));
}
