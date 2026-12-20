// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Shell;

/// <summary>
/// Gives memory back after the panel hides: a few seconds later (only if it is still hidden)
/// it runs a compacting full GC and empties the working set, so an idle tray app stays small.
/// </summary>
internal static class MemoryTrimmer
{
    private static readonly TimeSpan DefaultDelay = TimeSpan.FromSeconds(3);
    private static DispatcherTimer? _timer;
    private static Func<bool>? _stillHidden;

    /// <summary>Trims after <paramref name="delay"/> if <paramref name="stillHidden"/> still says so. Restarts a pending trim.</summary>
    public static void Schedule(Func<bool> stillHidden, TimeSpan? delay = null)
    {
        _stillHidden = stillHidden;
        _timer ??= CreateTimer();
        _timer.Stop();
        _timer.Interval = delay ?? DefaultDelay;
        _timer.Start();
    }

    /// <summary>Drops a pending trim (the panel was shown again).</summary>
    public static void Cancel() => _timer?.Stop();

    public static void TrimNow()
    {
        long before = WorkingSet();
        // Forced and compacting: an Optimized GC usually declines to run, which would leave the
        // dropped pages (and the mirroring frame buffer on the LOH) committed, and EmptyWorkingSet
        // would only page them out for the next allocation to fault straight back in. Runs at
        // most once per hide, never while casting, so the pause does not matter.
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect();
        try
        {
            IntPtr process = GetCurrentProcess();
            if (!EmptyWorkingSet(process)) SetProcessWorkingSetSize(process, -1, -1);
        }
        catch (Exception ex) { Log.Debug("ui", $"working-set trim failed: {ex.Message}"); }
        long after = WorkingSet();
        Log.Debug("ui", $"memory trimmed: working set {before / 1_048_576} MB -> {after / 1_048_576} MB, managed heap {GC.GetTotalMemory(false) / 1_048_576} MB");
    }

    private static DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_stillHidden?.Invoke() != false) TrimNow();
        };
        return timer;
    }

    private static long WorkingSet()
    {
        try { using var p = Process.GetCurrentProcess(); return p.WorkingSet64; }
        catch (Exception) { return 0; }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);
}
