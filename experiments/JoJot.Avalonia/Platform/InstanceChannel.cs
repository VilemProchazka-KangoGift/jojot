using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JoJot.Models;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace JoJot.AvaloniaExperiment.Platform;

// Separate namespace per data directory keeps the experiment isolated from installed JoJot.
internal sealed partial class InstanceChannel : IDisposable
{
    private readonly Mutex? _mutex;
    private readonly string _pipeName;
    private readonly string _ownerPath;
    private CancellationTokenSource _stop = new();
    private Action<IpcMessage>? _command;
    private bool _production;
    private Task? _server;
    private FileStream? _ownerFile;
    public bool IsPrimary { get; private set; }
    internal string PipeNameForTests => _pipeName;
    internal string? LastError { get; private set; }

    public InstanceChannel(string dataDirectory)
    {
        var directoryKey = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? dataDirectory.ToUpperInvariant() : dataDirectory;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directoryKey)))[..24];
        using var process = System.Diagnostics.Process.GetCurrentProcess();
#if DEBUG
        const string suffix = ".Dev";
#else
        const string suffix = "";
#endif
        _pipeName = OperatingSystem.IsWindows()
            ? $"JoJot_Avalonia_{process.SessionId}_{hash}{suffix}"
            : $"JoJot_Avalonia_{hash}{suffix}";
        _ownerPath = Path.Combine(dataDirectory, $".experiment-owner{suffix}");
        if (!OperatingSystem.IsWindows())
        {
            IsPrimary = TryAcquireUnixOwner();
            return;
        }

        _mutex = new Mutex(true, $"Local\\{_pipeName}", out var created);
        IsPrimary = created;
        if (created)
        {
            try { WriteOwnerIdentity(); }
            catch { _mutex.ReleaseMutex(); _mutex.Dispose(); throw; }
        }
    }

    private bool TryAcquireUnixOwner()
    {
        try
        {
            // Keep the same inode for subsequent contenders; deleting an owned
            // marker would let a second process open and lock a different inode.
            _ownerFile = new FileStream(_ownerPath, FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private void WriteOwnerIdentity()
    {
        _ownerFile = new FileStream(_ownerPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        using var process = Process.GetCurrentProcess();
        using var writer = new StreamWriter(_ownerFile, leaveOpen: true) { AutoFlush = true };
        writer.WriteLine(process.Id);
        writer.WriteLine(process.StartTime.ToUniversalTime().Ticks);
        writer.WriteLine(Environment.ProcessPath);
    }

    public void Start(Action<IpcMessage> command, bool production = false)
    {
        _command = command;
        _production = production;
        _server = production
            ? Task.WhenAll(ListenAsync(_pipeName, command), ListenAsync(LegacyPipeName(), command))
            : ListenAsync(_pipeName, command);
    }

    // Stop accepting new clients but allow an already connected writer to
    // finish. Windows clients can return as soon as their write succeeds.
    internal async Task PauseAsync()
    {
        _stop.Cancel();
        if (_server is not null) await _server.ConfigureAwait(false);
    }

    internal void Resume()
    {
        if (!_stop.IsCancellationRequested || _command is null) return;
        _stop.Dispose();
        _stop = new CancellationTokenSource();
        Start(_command, _production);
    }

    private static string LegacyPipeName()
    {
        using var process = Process.GetCurrentProcess();
        return $"JoJot_IPC_S{process.SessionId}";
    }

    private Task ListenAsync(string pipeName, Action<IpcMessage> command)
    {
        return Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var direction = OperatingSystem.IsWindows() ? PipeDirection.In : PipeDirection.InOut;
                    await using var pipe = new NamedPipeServerStream(pipeName, direction, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    using var reader = new StreamReader(pipe);
                    using var readDeadline = new CancellationTokenSource();
                    readDeadline.CancelAfter(TimeSpan.FromSeconds(2));
                    var line = await reader.ReadLineAsync(readDeadline.Token).ConfigureAwait(false);
                    if (line is not null && JsonSerializer.Deserialize(line, IpcMessageContext.Default.IpcMessage) is { } message)
                    {
                        command(message);
                        if (!OperatingSystem.IsWindows())
                            await pipe.WriteAsync(new byte[] { 1 }, readDeadline.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (JsonException) { }
            }
        });
    }

    public enum SendResult { Delivered, Failed, Takeover }

    public SendResult Send(IpcMessage message)
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < TimeSpan.FromSeconds(20))
        {
            try
            {
                var direction = OperatingSystem.IsWindows() ? PipeDirection.Out : PipeDirection.InOut;
                using var pipe = new NamedPipeClientStream(".", _pipeName, direction);
                pipe.Connect(1000);
                // A shell-launched second instance can transfer its foreground permission
                // to the actual pipe server before requesting activation.
                var serverProcessId = GetServerProcessId(pipe);
                if (OperatingSystem.IsWindows() && serverProcessId != 0) AllowSetForegroundWindow(serverProcessId);
                using var writer = new StreamWriter(pipe) { AutoFlush = true };
                writer.WriteLine(JsonSerializer.Serialize(message, IpcMessageContext.Default.IpcMessage));
                if (!OperatingSystem.IsWindows() && !ReceiveAcknowledgement(pipe))
                    continue;
                return SendResult.Delivered;
            }
            catch (TimeoutException)
            {
                if (TryTakeAbandonedMutex()) return SendResult.Takeover;
                if (OperatingSystem.IsWindows() && waited.Elapsed >= TimeSpan.FromSeconds(5) &&
                    TryRecoverOwner(waited.Elapsed))
                    return SendResult.Takeover;
            }
            catch (IOException ex)
            {
                LastError = ex.ToString();
                JoJot.Services.LogService.Warn("IPC send failed", ex);
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException ex) { LastError = ex.ToString(); return SendResult.Failed; }
        }
        return SendResult.Failed;
    }

    private static bool ReceiveAcknowledgement(NamedPipeClientStream pipe)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var response = new byte[1];
        try { return pipe.ReadAsync(response, deadline.Token).AsTask().GetAwaiter().GetResult() == 1 && response[0] == 1; }
        catch (OperationCanceledException) { return false; }
    }

    internal static bool IsEligibleOwner(DateTime startUtc, DateTime nowUtc, TimeSpan waited) =>
        waited >= TimeSpan.FromSeconds(5) && nowUtc - startUtc >= TimeSpan.FromSeconds(10);

    internal static uint GetServerProcessId(NamedPipeClientStream pipe) =>
        OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var id) ? id : 0;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(nint pipe, out uint serverProcessId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    private bool TryTakeAbandonedMutex()
    {
        if (_mutex is null)
        {
            IsPrimary = TryAcquireUnixOwner();
            return IsPrimary;
        }
        try { if (!_mutex.WaitOne(0)) return false; }
        catch (AbandonedMutexException) { }
        try { WriteOwnerIdentity(); IsPrimary = true; return true; }
        catch { _mutex.ReleaseMutex(); throw; }
    }

    private bool TryRecoverOwner(TimeSpan waited)
    {
        if (_mutex is null)
            return false;

        try
        {
            string[] lines;
            int[] holders;
            using (var file = new FileStream(_ownerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(file))
            {
                lines = [reader.ReadLine() ?? "", reader.ReadLine() ?? "", reader.ReadLine() ?? ""];
                holders = GetFileOwners(file);
            }
            if (!int.TryParse(lines[0], out var pid) || !long.TryParse(lines[1], out var ticks) ||
                !IdentityMatches(pid, ticks, lines[2], holders, Environment.ProcessId, Environment.ProcessPath))
                return false;
            using var process = Process.GetProcessById(pid);
            if (process.StartTime.ToUniversalTime().Ticks != ticks ||
                !string.Equals(process.MainModule?.FileName, lines[2], StringComparison.OrdinalIgnoreCase) ||
                !IsEligibleOwner(process.StartTime.ToUniversalTime(), DateTime.UtcNow, waited)) return false;
            // Verify the identity file is still held exclusively against writes by its owner.
            try { using var probe = new FileStream(_ownerPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); return false; }
            catch (IOException) { }
            process.Kill();
            if (!process.WaitForExit(2000)) return false;
            try { if (!_mutex.WaitOne(2000)) return false; }
            catch (AbandonedMutexException) { }
            IsPrimary = true;
            WriteOwnerIdentity();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OverflowException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    internal static bool IdentityMatches(int pid, long ticks, string path, IReadOnlyCollection<int> holders,
        int currentPid, string? currentPath) => pid > 0 && pid != currentPid && ticks > 0 &&
        !string.IsNullOrWhiteSpace(path) && holders.Contains(pid) &&
        !holders.Any(holder => holder != pid && holder != currentPid) &&
        string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase);

    private static unsafe int[] GetFileOwners(FileStream file)
    {
        // FileProcessIdsUsingFileInformation returns the actual processes holding this file,
        // rather than trusting a PID written to a stale or forged marker.
        byte* buffer = stackalloc byte[4096];
        nint* status = stackalloc nint[2];
        var result = NtQueryInformationFile(file.SafeFileHandle.DangerousGetHandle(), status, buffer, 4096, 47);
        if (result < 0) return [];
        var count = *(uint*)buffer;
        if (count > 511) return [];
        var ids = (nuint*)(buffer + (IntPtr.Size == 8 ? 8 : 4));
        var owners = new int[count];
        for (var i = 0; i < count; i++) owners[i] = checked((int)ids[i]);
        return owners;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationFile(nint file, nint* ioStatus, byte* information, uint length, int informationClass);

    public void Dispose()
    {
        _stop.Cancel();
        _server?.GetAwaiter().GetResult();
        _stop.Dispose();
        _ownerFile?.Dispose();
        if (IsPrimary)
            _mutex?.ReleaseMutex();
        _mutex?.Dispose();
    }
}
