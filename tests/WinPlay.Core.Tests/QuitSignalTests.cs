// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.App.Services;
using Xunit;

namespace WinPlay.Core.Tests;

/// <summary>
/// <c>WinPlay.App.exe --quit</c> (used by Setup): the signal reaches only the copy of the same
/// exe, and the sender knows when that copy has gone. Uses made-up exe paths, so it never
/// touches a real running app.
/// </summary>
public class QuitSignalTests
{
    private static string FakeExe() =>
        Path.Combine(Path.GetTempPath(), "quit-test-" + Guid.NewGuid().ToString("N"), "WinPlay.App.exe");

    [Theory]
    [InlineData("--quit")]
    [InlineData("--QUIT")]
    public void Recognises_the_flag(string arg) =>
        Assert.True(QuitSignal.IsRequested(new[] { "--background", arg }));

    [Fact]
    public void Ignores_other_arguments()
    {
        Assert.False(QuitSignal.IsRequested(Array.Empty<string>()));
        Assert.False(QuitSignal.IsRequested(new[] { "--background", "quit", "--quit-now" }));
    }

    [Fact]
    public void Event_name_is_per_install_and_ignores_case()
    {
        string a = QuitSignal.EventName(@"C:\Users\x\AppData\Local\Programs\AirPlay for Windows\WinPlay.App.exe");
        string sameUpper = QuitSignal.EventName(@"C:\USERS\X\APPDATA\LOCAL\PROGRAMS\AIRPLAY FOR WINDOWS\WINPLAY.APP.EXE");
        string other = QuitSignal.EventName(@"C:\Users\x\Downloads\AirPlay-Windows-x64-fixed\WinPlay.App.exe");

        Assert.Equal(a, sameUpper);
        Assert.NotEqual(a, other);
        Assert.StartsWith(@"Local\AirPlayWindows.Quit.", a);
        Assert.DoesNotContain('\\', a.Substring(@"Local\".Length)); // a path inside the name is invalid
    }

    [Fact]
    public void Nothing_running_returns_NotRunning_at_once()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(QuitSignal.Result.NotRunning, QuitSignal.Send(FakeExe(), TimeSpan.FromSeconds(5)));
        Assert.True(clock.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public void Running_copy_gets_the_signal_and_its_exit_is_seen()
    {
        string exe = FakeExe();
        var listener = QuitSignal.Listen(exe);
        // Stand-in for the app: on the signal, "exit" by closing the event (process exit does this).
        var gotIt = new ManualResetEventSlim();
        ThreadPool.RegisterWaitForSingleObject(listener, (_, _) => { gotIt.Set(); listener.Dispose(); },
            null, Timeout.Infinite, executeOnlyOnce: true);

        Assert.Equal(QuitSignal.Result.Exited, QuitSignal.Send(exe, TimeSpan.FromSeconds(5)));
        Assert.True(gotIt.IsSet);
    }

    [Fact]
    public void Copy_that_does_not_exit_times_out()
    {
        string exe = FakeExe();
        using var listener = QuitSignal.Listen(exe); // never reacts
        Assert.Equal(QuitSignal.Result.TimedOut, QuitSignal.Send(exe, TimeSpan.FromMilliseconds(300)));
        Assert.True(listener.WaitOne(0)); // the signal was delivered
    }

    [Fact]
    public void Signal_for_another_install_is_not_delivered()
    {
        using var listener = QuitSignal.Listen(FakeExe());
        Assert.Equal(QuitSignal.Result.NotRunning, QuitSignal.Send(FakeExe(), TimeSpan.FromSeconds(1)));
        Assert.False(listener.WaitOne(0));
    }
}
