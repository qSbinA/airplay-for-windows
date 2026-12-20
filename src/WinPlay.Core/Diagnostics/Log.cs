// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace WinPlay.Core.Diagnostics;

/// <summary>Severity of a log entry. <see cref="None"/> as a minimum level turns logging off.</summary>
public enum LogLevel { Trace = 0, Debug = 1, Info = 2, Warning = 3, Error = 4, None = 5 }

/// <summary>One log line. <see cref="Time"/> is local time.</summary>
public readonly record struct LogEntry(DateTime Time, LogLevel Level, string Category, string Message, string? Exception)
{
    public static string LevelTag(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Info => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        _ => "---",
    };

    /// <summary>"2026-12-19 22:41:03.123 INF [mirror] message" plus the exception on following lines.</summary>
    public string Format()
    {
        var sb = new StringBuilder(64 + (Message?.Length ?? 0));
        // Invariant: ':' in a custom format is the culture's time separator otherwise.
        sb.Append(Time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(' ')
          .Append(LevelTag(Level)).Append(" [").Append(Category).Append("] ").Append(Message);
        if (Exception is { Length: > 0 }) sb.AppendLine().Append(Exception);
        return sb.ToString();
    }
}

/// <summary>
/// Process-wide logger shared by Core, Capture and the app.
/// <list type="bullet">
/// <item>Cheap when filtered out: a level check and nothing else.</item>
/// <item>Keeps the last <see cref="RingCapacity"/> entries in memory for the in-panel log viewer.</item>
/// <item>Optionally writes rotating files (airplay.log, airplay.1.log … ) on one background task,
/// so callers never block on disk.</item>
/// </list>
/// <see cref="EntryWritten"/> is raised on the calling thread: subscribers must marshal to their UI thread
/// and must be quick.
/// </summary>
public static class Log
{
    public const int RingCapacity = 2000;
    public const string BaseFileName = "airplay";

    private const int QueueCapacity = 10_000;
    private const int ReopenBackoffMs = 500;
    private const int RotateRetryMs = 5000;

    private static readonly object RingLock = new();
    private static readonly LogEntry[] Ring = new LogEntry[RingCapacity];
    private static int _ringStart, _ringCount;
    private static volatile LogLevel _minimum = LogLevel.Info;

    // ---- file sink state (changed under SinkLock; read lock-free by Write and the writer task) ----
    private static readonly object SinkLock = new();
    private static volatile Channel<object>? _channel;     // LogEntry or TaskCompletionSource (flush marker)
    private static Task? _writerTask;
    private static volatile string? _directory;
    private static long _maxFileBytes = 1_000_000;
    private static volatile int _maxFiles = 5;

    /// <summary>Entries below this level are dropped. Default <see cref="LogLevel.Info"/>.</summary>
    public static LogLevel MinimumLevel { get => _minimum; set => _minimum = value; }

    /// <summary>Raised for every entry that passes the level filter, on the writing thread.</summary>
    public static event Action<LogEntry>? EntryWritten;

    public static bool IsEnabled(LogLevel level) => level != LogLevel.None && level >= _minimum;

    public static void Trace(string category, string message) => Write(LogLevel.Trace, category, message);
    public static void Debug(string category, string message) => Write(LogLevel.Debug, category, message);
    public static void Info(string category, string message) => Write(LogLevel.Info, category, message);
    public static void Warn(string category, string message, Exception? ex = null) => Write(LogLevel.Warning, category, message, ex);
    public static void Error(string category, string message, Exception? ex = null) => Write(LogLevel.Error, category, message, ex);

    public static void Write(LogLevel level, string category, string message, Exception? ex = null)
    {
        if (!IsEnabled(level)) return;
        string? exText = null;
        try { exText = ex?.ToString(); } catch { exText = ex?.GetType().FullName; }
        var entry = new LogEntry(DateTime.Now, level, category ?? "", message ?? "", exText);

        lock (RingLock)
        {
            int index = (_ringStart + _ringCount) % RingCapacity;
            Ring[index] = entry;
            if (_ringCount < RingCapacity) _ringCount++;
            else _ringStart = (_ringStart + 1) % RingCapacity;
        }

        _channel?.Writer.TryWrite(entry);

        try { EntryWritten?.Invoke(entry); }
        catch { /* a broken subscriber must never break logging */ }
    }

    /// <summary>Copy of the in-memory buffer, oldest first.</summary>
    public static IReadOnlyList<LogEntry> Snapshot()
    {
        lock (RingLock)
        {
            var copy = new LogEntry[_ringCount];
            for (int i = 0; i < _ringCount; i++) copy[i] = Ring[(_ringStart + i) % RingCapacity];
            return copy;
        }
    }

    /// <summary>Empties the in-memory buffer (files are untouched).</summary>
    public static void ClearBuffer()
    {
        lock (RingLock) { _ringStart = 0; _ringCount = 0; Array.Clear(Ring); }
    }

    // ------------------------------------------------------------ file sink

    /// <summary>Folder that holds the log files, or null when file logging was never configured.</summary>
    public static string? Directory => _directory;

    /// <summary>Path of the file being written now (airplay.log).</summary>
    public static string? CurrentFilePath => _directory is { } d ? Path.Combine(d, BaseFileName + ".log") : null;

    public static bool FileEnabled => _channel is not null;

    /// <summary>
    /// Starts, reconfigures or stops (<paramref name="enabled"/> false) the rotating file sink.
    /// Keeps at most <paramref name="maxFiles"/> files of about <paramref name="maxFileBytes"/> each.
    /// </summary>
    public static void ConfigureFile(string directory, bool enabled = true, long maxFileBytes = 1_000_000, int maxFiles = 5)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        lock (SinkLock)
        {
            string? previous = _directory;
            _directory = directory;
            Volatile.Write(ref _maxFileBytes, Math.Max(16 * 1024, maxFileBytes));
            _maxFiles = Math.Clamp(maxFiles, 1, 20);

            if (!enabled) { StopSinkLocked(); return; }
            if (_channel is not null)
            {
                // Same folder: new limits apply on the next write. New folder: the open file
                // belongs to the old one, so restart the writer there.
                if (SamePath(previous, directory)) return;
                StopSinkLocked();
            }

            var channel = Channel.CreateBounded<object>(new BoundedChannelOptions(QueueCapacity)
            {
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest,
            },
            // A flush marker pushed out by an overflowing queue must still release its waiter.
            static dropped => { if (dropped is TaskCompletionSource tcs) tcs.TrySetResult(); });
            _channel = channel;
            _writerTask = Task.Run(() => WriterLoopAsync(channel, directory));
        }
    }

    /// <summary>Waits (up to <paramref name="timeoutMs"/>) until everything queued so far is on disk.</summary>
    public static void Flush(int timeoutMs = 2000)
    {
        var channel = _channel;
        if (channel is null) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!channel.Writer.TryWrite(done)) return;
        try { done.Task.Wait(timeoutMs); } catch { }
    }

    /// <summary>Flushes and stops the file sink. Call once at exit.</summary>
    public static void Shutdown()
    {
        lock (SinkLock) StopSinkLocked();
    }

    /// <summary>Existing log files, newest first.</summary>
    public static IReadOnlyList<string> LogFiles()
    {
        string? dir = _directory;
        if (dir is null || !System.IO.Directory.Exists(dir)) return [];
        var files = new List<string>();
        string current = Path.Combine(dir, BaseFileName + ".log");
        if (File.Exists(current)) files.Add(current);
        for (int i = 1; i < 50; i++)
        {
            string p = Path.Combine(dir, $"{BaseFileName}.{i}.log");
            if (File.Exists(p)) files.Add(p);
        }
        return files;
    }

    private static bool SamePath(string? a, string? b)
    {
        if (a is null || b is null) return false;
        try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private static void StopSinkLocked()
    {
        var channel = _channel;
        if (channel is null) return;
        _channel = null;
        channel.Writer.TryComplete();
        try { _writerTask?.Wait(3000); } catch { }
        _writerTask = null;
    }

    /// <param name="dir">Fixed for this writer: a folder change starts a new writer.</param>
    private static async Task WriterLoopAsync(Channel<object> channel, string dir)
    {
        StreamWriter? writer = null;
        long size = 0;
        long lost = 0;
        long nextOpenTicks = 0;
        long nextRotateTicks = 0;
        try
        {
            while (await channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out var item))
                {
                    if (item is TaskCompletionSource flush)
                    {
                        try { writer?.Flush(); }
                        catch { DisposeQuietly(ref writer); }
                        flush.TrySetResult();
                        continue;
                    }
                    if (item is not LogEntry entry) continue;
                    try
                    {
                        if (writer is null)
                        {
                            // Disk full, folder deleted, file locked: retry a little later
                            // instead of hammering the disk for every entry.
                            if (Environment.TickCount64 < nextOpenTicks) { lost++; continue; }
                            writer = OpenWriter(dir, out size);
                            if (writer is null) { lost++; nextOpenTicks = Environment.TickCount64 + ReopenBackoffMs; continue; }
                            // Still oversized: rotation is blocked (another program holds a file).
                            // Keep appending and retry rotation later rather than on every entry.
                            if (size >= Volatile.Read(ref _maxFileBytes)) nextRotateTicks = Environment.TickCount64 + RotateRetryMs;
                            if (lost > 0)
                            {
                                string note = new LogEntry(DateTime.Now, LogLevel.Warning, "app",
                                    $"{lost} log entries were not written to the file (file error)", null).Format();
                                writer.WriteLine(note);
                                size += Encoding.UTF8.GetByteCount(note) + 2;
                                lost = 0;
                            }
                        }

                        string line = entry.Format();
                        writer.WriteLine(line);
                        size += Encoding.UTF8.GetByteCount(line) + 2;
                        if (size >= Volatile.Read(ref _maxFileBytes) && Environment.TickCount64 >= nextRotateTicks)
                        {
                            writer.Dispose();
                            writer = null;
                            Rotate(dir);
                        }
                    }
                    catch
                    {
                        DisposeQuietly(ref writer);
                        lost++;
                        nextOpenTicks = Environment.TickCount64 + ReopenBackoffMs;
                    }
                }
                try { writer?.Flush(); }
                catch { DisposeQuietly(ref writer); nextOpenTicks = Environment.TickCount64 + ReopenBackoffMs; }
            }
        }
        catch { /* never let the writer fault; the finally below releases waiters */ }
        finally
        {
            DisposeQuietly(ref writer);
            // Release anyone still waiting on a flush marker.
            while (channel.Reader.TryRead(out var item))
                if (item is TaskCompletionSource tcs) tcs.TrySetResult();
        }
    }

    private static void DisposeQuietly(ref StreamWriter? writer)
    {
        try { writer?.Dispose(); } catch { }
        writer = null;
    }

    private static StreamWriter? OpenWriter(string? dir, out long size)
    {
        size = 0;
        if (dir is null) return null;
        try
        {
            System.IO.Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, BaseFileName + ".log");
            if (File.Exists(path) && new FileInfo(path).Length >= Volatile.Read(ref _maxFileBytes)) Rotate(dir);
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            size = stream.Length;
            return new StreamWriter(stream, new UTF8Encoding(false), 16 * 1024);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>airplay.log → airplay.1.log → … ; files beyond the limit are deleted.</summary>
    private static void Rotate(string? dir)
    {
        if (dir is null) return;
        string Name(int i) => Path.Combine(dir, i == 0 ? BaseFileName + ".log" : $"{BaseFileName}.{i}.log");
        int last = _maxFiles - 1;
        // Also drop leftovers from an earlier, larger limit.
        for (int i = Math.Max(last, 1); i < 50; i++)
        {
            try { if (File.Exists(Name(i))) File.Delete(Name(i)); } catch { }
        }
        try
        {
            if (last <= 0) { File.Delete(Name(0)); return; }
            for (int i = last - 1; i >= 0; i--)
                if (File.Exists(Name(i))) File.Move(Name(i), Name(i + 1), overwrite: true);
        }
        catch { /* a locked file just delays rotation */ }
    }
}
