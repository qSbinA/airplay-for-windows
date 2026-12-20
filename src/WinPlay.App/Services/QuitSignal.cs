// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using System.Text;

namespace WinPlay.App.Services;

/// <summary>
/// <c>WinPlay.App.exe --quit</c>: asks the running copy of <em>this same exe</em> to quit the way
/// the tray's Quit does (speakers restored, streams stopped), so Setup can upgrade or uninstall
/// without leaving a dead tray icon or the PC muted.
/// <para>
/// The running app listens on a named event whose name is derived from its own exe path, in
/// the session's <c>Local\</c> namespace. A copy installed somewhere else (or another Windows
/// user) has a different event, so <c>--quit</c> from one install never closes another one.
/// The event disappears when the listening process exits; that is how the sender knows the
/// app is gone.
/// </para>
/// No WPF here, so the unit tests compile this file directly.
/// </summary>
public static class QuitSignal
{
    /// <summary>Command-line flag handled before the single-instance check.</summary>
    public const string QuitArg = "--quit";

    public enum Result
    {
        /// <summary>No copy of this exe is running (nothing to do).</summary>
        NotRunning,
        /// <summary>The running copy got the signal and has exited.</summary>
        Exited,
        /// <summary>The running copy got the signal but was still running at the timeout.</summary>
        TimedOut,
    }

    /// <summary>True when <paramref name="args"/> contains <see cref="QuitArg"/> (any case).</summary>
    public static bool IsRequested(IEnumerable<string> args) =>
        args.Any(a => string.Equals(a, QuitArg, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Event name for the copy at <paramref name="exePath"/>. Named objects cannot contain a
    /// path, so the full path (case-insensitive, as Windows paths are) is hashed.
    /// </summary>
    public static string EventName(string exePath)
    {
        string normal = Path.GetFullPath(exePath).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normal));
        return @"Local\AirPlayWindows.Quit." + Convert.ToHexString(hash, 0, 8);
    }

    /// <summary>
    /// Creates the event the running app waits on. Keep it open for the life of the process:
    /// its disappearance tells <see cref="Send"/> that the app has exited.
    /// </summary>
    public static EventWaitHandle Listen(string exePath) =>
        new(false, EventResetMode.AutoReset, EventName(exePath));

    /// <summary>
    /// Signals the copy of <paramref name="exePath"/> that is running (if any) and waits up to
    /// <paramref name="timeout"/> for it to exit.
    /// </summary>
    public static Result Send(string exePath, TimeSpan timeout)
    {
        string name = EventName(exePath);
        if (!EventWaitHandle.TryOpenExisting(name, out var ev)) return Result.NotRunning;
        using (ev) ev.Set();

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var probe)) return Result.Exited;
            probe.Dispose();
            if (DateTime.UtcNow >= deadline) return Result.TimedOut;
            Thread.Sleep(100);
        }
    }
}
