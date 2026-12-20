// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;
using WinPlay.Core.Diagnostics;
using Xunit;

namespace WinPlay.Core.Tests;

/// <summary><see cref="Log"/> is process-wide static state: these tests run alone, never in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LogCollection
{
    public const string Name = "Log (static state)";
}

[Collection(LogCollection.Name)]
public sealed class LogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winplay-logtests-" + Guid.NewGuid().ToString("N"));

    // Unique per test, so stray entries from other code (background loops of other tests) never interfere.
    private readonly string _cat = "t" + Guid.NewGuid().ToString("N")[..8];

    public LogTests()
    {
        Log.Shutdown();
        Log.ClearBuffer();
        Log.MinimumLevel = LogLevel.Info;
    }

    public void Dispose()
    {
        Log.Shutdown();
        Log.ClearBuffer();
        Log.MinimumLevel = LogLevel.Info;
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private List<LogEntry> Mine() => Log.Snapshot().Where(e => e.Category == _cat).ToList();

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    private string AllFileText() => string.Concat(Log.LogFiles().Select(ReadShared));

    // ------------------------------------------------------------ levels

    [Fact]
    public void MinimumLevel_FiltersLowerLevels()
    {
        Log.MinimumLevel = LogLevel.Warning;
        Log.Trace(_cat, "t");
        Log.Debug(_cat, "d");
        Log.Info(_cat, "i");
        Log.Warn(_cat, "w");
        Log.Error(_cat, "e");

        Assert.Equal(new[] { "w", "e" }, Mine().Select(e => e.Message));
        Assert.Equal(new[] { LogLevel.Warning, LogLevel.Error }, Mine().Select(e => e.Level));
        Assert.False(Log.IsEnabled(LogLevel.Info));
        Assert.True(Log.IsEnabled(LogLevel.Error));
    }

    [Fact]
    public void MinimumLevel_TraceLetsEverythingThrough_NoneLetsNothingThrough()
    {
        Log.MinimumLevel = LogLevel.Trace;
        Log.Trace(_cat, "t");
        Log.Debug(_cat, "d");
        Assert.Equal(2, Mine().Count);

        Log.MinimumLevel = LogLevel.None;
        Log.Error(_cat, "e");
        Log.Write(LogLevel.None, _cat, "n");
        Assert.Equal(2, Mine().Count);
        Assert.False(Log.IsEnabled(LogLevel.Error));
        Assert.False(Log.IsEnabled(LogLevel.None));
    }

    [Fact]
    public void Write_KeepsExceptionText()
    {
        Log.Error(_cat, "boom", new InvalidOperationException("inner detail"));
        var entry = Assert.Single(Mine());
        Assert.Contains("InvalidOperationException", entry.Exception);
        Assert.Contains("inner detail", entry.Exception);
    }

    // ------------------------------------------------------------ ring buffer

    [Fact]
    public void RingBuffer_IsBounded_KeepsNewest_InOrder()
    {
        int total = Log.RingCapacity + 500;
        for (int i = 0; i < total; i++) Log.Info(_cat, i.ToString(CultureInfo.InvariantCulture));

        var all = Log.Snapshot();
        Assert.Equal(Log.RingCapacity, all.Count);

        var mine = Mine().Select(e => int.Parse(e.Message, CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(total - 1, mine[^1]);                   // newest kept
        Assert.True(mine[0] >= 500);                          // oldest evicted
        Assert.Equal(mine.OrderBy(x => x), mine);             // oldest first
        Assert.Equal(mine.Count, mine.Distinct().Count());
    }

    [Fact]
    public void ClearBuffer_EmptiesSnapshot_AndLoggingContinues()
    {
        for (int i = 0; i < 10; i++) Log.Info(_cat, "x");
        Log.ClearBuffer();
        Assert.Empty(Mine());

        Log.Info(_cat, "after");
        Assert.Equal("after", Assert.Single(Mine()).Message);
    }

    [Fact]
    public void Snapshot_IsACopy()
    {
        Log.Info(_cat, "a");
        var snap = Log.Snapshot();
        Log.Info(_cat, "b");
        Assert.Single(snap, e => e.Category == _cat);
    }

    // ------------------------------------------------------------ EntryWritten

    [Fact]
    public void EntryWritten_RaisedForPassingEntriesOnly_OnCallingThread()
    {
        var got = new List<(LogEntry Entry, int Thread)>();
        void Handler(LogEntry e) { if (e.Category == _cat) got.Add((e, Environment.CurrentManagedThreadId)); }
        Log.EntryWritten += Handler;
        try
        {
            Log.Debug(_cat, "filtered");
            Log.Info(_cat, "kept");
        }
        finally { Log.EntryWritten -= Handler; }

        var (entry, thread) = Assert.Single(got);
        Assert.Equal("kept", entry.Message);
        Assert.Equal(LogLevel.Info, entry.Level);
        Assert.Equal(Environment.CurrentManagedThreadId, thread);
    }

    [Fact]
    public void EntryWritten_ThrowingSubscriber_DoesNotBreakLogging()
    {
        static void Bad(LogEntry _) => throw new InvalidOperationException("subscriber bug");
        Log.EntryWritten += Bad;
        try
        {
            Log.Info(_cat, "still logged");
        }
        finally { Log.EntryWritten -= Bad; }
        Assert.Equal("still logged", Assert.Single(Mine()).Message);
    }

    // ------------------------------------------------------------ Format

    [Fact]
    public void Format_ProducesTimestampLevelCategoryMessage()
    {
        var e = new LogEntry(new DateTime(2026, 12, 19, 22, 41, 3, 123), LogLevel.Info, "mirror", "hello", null);
        Assert.Equal("2026-12-19 22:41:03.123 INF [mirror] hello", e.Format());
    }

    [Fact]
    public void Format_AppendsExceptionOnFollowingLine()
    {
        var e = new LogEntry(new DateTime(2026, 1, 2, 3, 4, 5, 6), LogLevel.Error, "rtsp", "failed", "System.IO.IOException: gone");
        Assert.Equal("2026-01-02 03:04:05.006 ERR [rtsp] failed" + Environment.NewLine + "System.IO.IOException: gone", e.Format());
    }

    [Fact]
    public void Format_IsCultureInvariant()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            var odd = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            odd.DateTimeFormat.TimeSeparator = ".";
            CultureInfo.CurrentCulture = odd;
            var e = new LogEntry(new DateTime(2026, 12, 19, 22, 41, 3, 123), LogLevel.Warning, "app", "m", null);
            Assert.StartsWith("2026-12-19 22:41:03.123 WRN", e.Format());
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Theory]
    [InlineData(LogLevel.Trace, "TRC")]
    [InlineData(LogLevel.Debug, "DBG")]
    [InlineData(LogLevel.Info, "INF")]
    [InlineData(LogLevel.Warning, "WRN")]
    [InlineData(LogLevel.Error, "ERR")]
    [InlineData(LogLevel.None, "---")]
    public void LevelTag_IsThreeLetters(LogLevel level, string tag) => Assert.Equal(tag, LogEntry.LevelTag(level));

    // ------------------------------------------------------------ file sink

    [Fact]
    public void FileSink_WritesEntries_AfterFlush()
    {
        Log.ConfigureFile(_dir);
        Assert.True(Log.FileEnabled);
        Assert.Equal(_dir, Log.Directory);
        Assert.Equal(Path.Combine(_dir, "airplay.log"), Log.CurrentFilePath);

        Log.Info(_cat, "first line");
        Log.Warn(_cat, "second line", new IOException("disk says no"));
        Log.Debug(_cat, "filtered line");
        Log.Flush();

        string text = ReadShared(Log.CurrentFilePath!);
        Assert.Contains($"INF [{_cat}] first line", text);
        Assert.Contains($"WRN [{_cat}] second line", text);
        Assert.Contains("disk says no", text);
        Assert.DoesNotContain("filtered line", text);
        Assert.Equal(new[] { Log.CurrentFilePath! }, Log.LogFiles());
    }

    [Fact]
    public void FileSink_AppendsToExistingFile()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "airplay.log"), "older run" + Environment.NewLine);
        Log.ConfigureFile(_dir);
        Log.Info(_cat, "new run");
        Log.Flush();

        string text = ReadShared(Log.CurrentFilePath!);
        Assert.StartsWith("older run", text);
        Assert.Contains("new run", text);
    }

    [Fact]
    public void Rotation_KeepsAtMostMaxFiles_AndNewestEntryIsInCurrentFile()
    {
        const int maxFiles = 3;
        Log.ConfigureFile(_dir, enabled: true, maxFileBytes: 16 * 1024, maxFiles: maxFiles);
        string pad = new('x', 200);
        // ~ 220 B per line × 600 ≈ 130 KB ≈ 8 rotations of 16 KB.
        for (int i = 0; i < 600; i++) Log.Info(_cat, $"{i:D4} {pad}");
        Log.Info(_cat, "LAST");
        Log.Flush();

        var files = Log.LogFiles();
        Assert.Equal(maxFiles, files.Count);
        Assert.Equal(Path.Combine(_dir, "airplay.log"), files[0]);
        Assert.True(File.Exists(Path.Combine(_dir, "airplay.1.log")));
        Assert.True(File.Exists(Path.Combine(_dir, "airplay.2.log")));
        Assert.False(File.Exists(Path.Combine(_dir, "airplay.3.log")));
        Assert.Contains("LAST", ReadShared(files[0]));
        foreach (string f in files.Skip(1))
            Assert.InRange(new FileInfo(f).Length, 16 * 1024, 16 * 1024 + 1024); // rotated near the limit

        // Older files hold older entries.
        int FirstIndex(string path) => int.Parse(ReadShared(path).Split($"[{_cat}] ")[1][..4], CultureInfo.InvariantCulture);
        Assert.True(FirstIndex(files[2]) < FirstIndex(files[1]));
    }

    [Fact]
    public void Rotation_RemovesLeftoversWhenTheLimitShrinks()
    {
        Directory.CreateDirectory(_dir);
        for (int i = 1; i <= 6; i++) File.WriteAllText(Path.Combine(_dir, $"airplay.{i}.log"), "old");
        Log.ConfigureFile(_dir, enabled: true, maxFileBytes: 16 * 1024, maxFiles: 2);
        string pad = new('y', 200);
        for (int i = 0; i < 120; i++) Log.Info(_cat, pad); // > 16 KB: at least one rotation
        Log.Flush();

        Assert.Equal(2, Log.LogFiles().Count);
        Assert.False(File.Exists(Path.Combine(_dir, "airplay.2.log")));
        Assert.False(File.Exists(Path.Combine(_dir, "airplay.6.log")));
    }

    [Fact]
    public void ConfigureFile_Disabled_StopsWriting()
    {
        Log.ConfigureFile(_dir);
        Log.Info(_cat, "before disable");
        Log.Flush();

        Log.ConfigureFile(_dir, enabled: false);
        Assert.False(Log.FileEnabled);
        Log.Info(_cat, "after disable");
        Log.Flush(); // no sink: returns at once

        string text = ReadShared(Path.Combine(_dir, "airplay.log"));
        Assert.Contains("before disable", text);
        Assert.DoesNotContain("after disable", text);
        Assert.Contains(Mine(), e => e.Message == "after disable"); // the ring still has it
    }

    [Fact]
    public void ConfigureFile_ReEnable_ResumesWriting()
    {
        Log.ConfigureFile(_dir);
        Log.ConfigureFile(_dir, enabled: false);
        Log.ConfigureFile(_dir);
        Log.Info(_cat, "resumed");
        Log.Flush();
        Assert.Contains("resumed", ReadShared(Log.CurrentFilePath!));
    }

    [Fact]
    public void ConfigureFile_NewDirectory_MovesTheFile()
    {
        string other = _dir + "-b";
        try
        {
            Log.ConfigureFile(_dir);
            Log.Info(_cat, "in first");
            Log.ConfigureFile(other);
            Log.Info(_cat, "in second");
            Log.Flush();

            Assert.Contains("in first", ReadShared(Path.Combine(_dir, "airplay.log")));
            Assert.DoesNotContain("in second", ReadShared(Path.Combine(_dir, "airplay.log")));
            Assert.Contains("in second", ReadShared(Path.Combine(other, "airplay.log")));
        }
        finally
        {
            Log.Shutdown();
            try { Directory.Delete(other, true); } catch { }
        }
    }

    [Fact]
    public void Shutdown_FlushesPendingEntries()
    {
        Log.ConfigureFile(_dir);
        for (int i = 0; i < 200; i++) Log.Info(_cat, $"pending {i}");
        Log.Shutdown();

        Assert.False(Log.FileEnabled);
        string text = ReadShared(Path.Combine(_dir, "airplay.log"));
        Assert.Contains("pending 199", text);
        Log.Shutdown(); // idempotent
    }

    [Fact]
    public void Flush_WithoutSink_ReturnsImmediately()
    {
        Assert.False(Log.FileEnabled);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Log.Flush(5000);
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public void LogFiles_EmptyWhenFolderMissing()
    {
        Log.ConfigureFile(_dir, enabled: false);
        Assert.Empty(Log.LogFiles());
    }

    [Fact]
    public void FileSink_RecoversAfterAnIoError_AndNotesTheGap()
    {
        // A FILE where the log folder should be: the writer cannot create the folder.
        File.WriteAllText(_dir, "in the way");
        try
        {
            Log.ConfigureFile(_dir);
            Log.Info(_cat, "lost while broken");
            Log.Flush();
            Assert.True(Log.FileEnabled); // the sink survives the error
        }
        finally { File.Delete(_dir); }

        Thread.Sleep(700); // past the reopen back-off
        Log.Info(_cat, "written after recovery");
        Log.Flush();

        string text = ReadShared(Path.Combine(_dir, "airplay.log"));
        Assert.Contains("written after recovery", text);
        Assert.Contains("log entries were not written to the file", text);
        Assert.DoesNotContain("lost while broken", text);
        Assert.Contains(Mine(), e => e.Message == "lost while broken"); // still in the ring
    }

    // ------------------------------------------------------------ concurrency

    [Fact]
    public void ConcurrentWriters_LoseNothing_AndKeepPerThreadOrder()
    {
        const int threads = 8, perThread = 200; // 1600 < RingCapacity
        Log.ConfigureFile(_dir, enabled: true, maxFileBytes: 10_000_000, maxFiles: 5);
        int events = 0;
        void Count(LogEntry e) { if (e.Category == _cat) Interlocked.Increment(ref events); }
        Log.EntryWritten += Count;
        try
        {
            using var start = new ManualResetEventSlim();
            var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
            {
                start.Wait();
                for (int i = 0; i < perThread; i++) Log.Info(_cat, $"{t}:{i}");
            })).ToList();
            workers.ForEach(w => w.Start());
            start.Set();
            workers.ForEach(w => w.Join());
        }
        finally { Log.EntryWritten -= Count; }
        Log.Flush(5000);

        Assert.Equal(threads * perThread, events);
        var mine = Mine();
        Assert.Equal(threads * perThread, mine.Count);
        for (int t = 0; t < threads; t++)
        {
            var seq = mine.Select(e => e.Message.Split(':')).Where(p => p[0] == t.ToString(CultureInfo.InvariantCulture))
                          .Select(p => int.Parse(p[1], CultureInfo.InvariantCulture)).ToList();
            Assert.Equal(Enumerable.Range(0, perThread), seq);
        }

        string text = AllFileText();
        int lines = text.Split('\n').Count(l => l.Contains($"[{_cat}]"));
        Assert.Equal(threads * perThread, lines);
    }

    [Fact]
    public async Task ConcurrentFlushAndConfigure_DoNotDeadlockOrThrow()
    {
        Log.ConfigureFile(_dir);
        var stop = DateTime.UtcNow.AddMilliseconds(500);
        var writers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (DateTime.UtcNow < stop) Log.Info(_cat, "spam");
        })).ToArray();
        var flusher = Task.Run(() => { while (DateTime.UtcNow < stop) Log.Flush(1000); });
        var toggler = Task.Run(() =>
        {
            while (DateTime.UtcNow < stop)
            {
                Log.ConfigureFile(_dir, enabled: false);
                Log.ConfigureFile(_dir, enabled: true);
            }
        });
        await Task.WhenAll([.. writers, flusher, toggler]).WaitAsync(TimeSpan.FromSeconds(20));
    }
}
