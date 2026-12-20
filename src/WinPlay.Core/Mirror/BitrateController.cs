// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.Core.Diagnostics;

namespace WinPlay.Core.Mirror;

/// <summary>One once-a-second reading of the send side, fed to <see cref="BitrateController.Update"/>.</summary>
/// <param name="Now">Time since an arbitrary fixed origin (the same clock as the controller's start).</param>
/// <param name="CongestionEvents">Cumulative send-queue overflow episodes.</param>
/// <param name="FramesDropped">Cumulative video frames dropped by congestion handling.</param>
/// <param name="BacklogMs">Queued bytes expressed as milliseconds at the current target bitrate.</param>
public readonly record struct BitrateSample(TimeSpan Now, int CongestionEvents, long FramesDropped, double BacklogMs);

/// <summary>A change the controller wants applied to the encoder.</summary>
public readonly record struct BitrateDecision(int TargetMbps, int Fps, BitrateMode Mode, string Reason);

/// <summary>
/// The live adaptive-bitrate loop for one mirror session. Pure state machine (no timers):
/// the caller calls <see cref="Update"/> once per second while mirroring and applies the
/// returned decision.
/// <list type="bullet">
/// <item>Trouble = new congestion events, new dropped frames, or a backlog over 150 ms.</item>
/// <item>On trouble outside a 5 s cooldown: cut the target to 70 % (not below the minimum).
/// Already at the minimum: Ultra hands over to the Auto range (minimum 6); Auto at 6 Mbps
/// drops to 30 fps; at 6 Mbps and 30 fps it holds.</item>
/// <item>Probe phase (from the start, and again after <see cref="Replan"/>), until the first
/// trouble: every 5 s of clean link (no trouble and a backlog under 50 ms) raise by 25 %
/// (at least 2 Mbps), not above the maximum. Reaching the maximum also ends the probe phase.</item>
/// <item>After the probe phase, 20 s clean: restore the configured frame rate first, else raise
/// by 10 % (at least 1 Mbps), not above the maximum.</item>
/// </list>
/// A rate counts as good (<see cref="LastGoodMbps"/>) only after it was held clean 20 s, so a
/// rate passed through while probing (held 5 s) never does. A non-adaptive plan never changes.
/// </summary>
public sealed class BitrateController
{
    public const double BacklogTroubleMs = 150;
    public const int ReducedFps = 30;
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan CleanToRaise = TimeSpan.FromSeconds(20);
    /// <summary>Probe phase: clean time between raises.</summary>
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(5);
    /// <summary>Probe phase: raise factor (at least <see cref="ProbeMinStepMbps"/>).</summary>
    public const double ProbeStep = 1.25;
    public const int ProbeMinStepMbps = 2;
    /// <summary>Probe phase: a backlog at or above this blocks the next raise (not trouble).</summary>
    public const double ProbeBacklogMs = 50;

    private const string Cat = "bitrate";

    private BitratePlan _plan;
    private readonly int _configuredFps;
    private int _lastCongestion;
    private long _lastDropped;
    private TimeSpan _cleanSince;
    private TimeSpan _probeCleanSince;
    private TimeSpan _cooldownUntil;
    private bool _holdWarned;

    public BitrateController(BitratePlan plan, int fps, TimeSpan start)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _configuredFps = Math.Max(1, fps);
        Fps = _configuredFps;
        Mode = plan.Mode;
        MinMbps = plan.MinMbps;
        MaxMbps = plan.MaxMbps;
        TargetMbps = Math.Clamp(plan.StartMbps, MinMbps, MaxMbps);
        Probing = plan.Adaptive && TargetMbps < MaxMbps;
        _cleanSince = start;
        _probeCleanSince = start;
        _cooldownUntil = start;
    }

    public int TargetMbps { get; private set; }
    public int Fps { get; private set; }
    public BitrateMode Mode { get; private set; }
    public int MinMbps { get; private set; }
    public int MaxMbps { get; private set; }

    /// <summary>True while the current plan may move the bitrate (false for a fixed preset).</summary>
    public bool Adaptive => _plan.Adaptive;

    /// <summary>True in the probe phase: fast climb until the first trouble or the maximum.</summary>
    public bool Probing { get; private set; }

    /// <summary>
    /// Highest target that stayed clean for 20 s this session (null until one has). Trouble at or
    /// below it later lowers it to the cut rate, so a rate that stopped holding is not saved.
    /// </summary>
    public int? LastGoodMbps { get; private set; }

    /// <summary>Feeds one sample; returns the change to apply, or null for none.</summary>
    public BitrateDecision? Update(BitrateSample sample)
    {
        bool newCongestion = sample.CongestionEvents > _lastCongestion;
        bool newDrops = sample.FramesDropped > _lastDropped;
        bool backlog = sample.BacklogMs > BacklogTroubleMs;
        _lastCongestion = Math.Max(_lastCongestion, sample.CongestionEvents);
        _lastDropped = Math.Max(_lastDropped, sample.FramesDropped);
        // A fixed plan still tracks the cumulative counters, so trouble from before a re-plan to
        // an adaptive plan is not counted as new.
        if (!_plan.Adaptive) return null;

        if (Log.IsEnabled(LogLevel.Trace))
            Log.Trace(Cat, $"sample t={sample.Now.TotalSeconds:F0}s target {TargetMbps} fps {Fps} congestion {sample.CongestionEvents} "
                + $"dropped {sample.FramesDropped} backlog {sample.BacklogMs:F0} ms");

        if (newCongestion || newDrops || backlog)
        {
            _cleanSince = sample.Now;
            _probeCleanSince = sample.Now;
            string cause = newCongestion ? "congestion" : newDrops ? "frames dropped" : $"backlog {sample.BacklogMs:F0} ms";
            // Trouble at or below last good: that rate no longer holds, so the next cast must not
            // start there. Last good drops to what this rate is cut to (at most).
            if (LastGoodMbps is int held && TargetMbps <= held)
                LastGoodMbps = Math.Min(held, Cut(TargetMbps, MinMbps));
            if (Probing)
            {
                Probing = false;
                Log.Info(Cat, $"{cause} at {TargetMbps} Mbps: probing ends");
            }
            if (sample.Now < _cooldownUntil) return null;
            return OnTrouble(sample.Now, cause);
        }

        if (Probing)
        {
            if (sample.BacklogMs >= ProbeBacklogMs) _probeCleanSince = sample.Now; // near capacity: hold this raise
            else if (sample.Now - _probeCleanSince >= ProbeInterval)
            {
                _probeCleanSince = sample.Now;
                _cleanSince = sample.Now; // the new rate starts its own 20 s toward last good
                int probedFrom = TargetMbps;
                TargetMbps = Math.Min(MaxMbps, Math.Max(TargetMbps + ProbeMinStepMbps, BitratePlan.RoundMbps(ProbeStep * TargetMbps)));
                if (TargetMbps >= MaxMbps) Probing = false;
                return Decide($"clean {ProbeInterval.TotalSeconds:F0} s (probing), raise {probedFrom} -> {TargetMbps} Mbps"
                    + (Probing ? "" : ", at the maximum: probing ends"));
            }
        }

        // Also reached while probing when backlog kept blocking the fast raises for 20 s.
        if (sample.Now - _cleanSince < CleanToRaise) return null;
        _cleanSince = sample.Now;
        if (LastGoodMbps is not int good || TargetMbps > good) LastGoodMbps = TargetMbps;

        if (Fps < _configuredFps)
        {
            Fps = _configuredFps;
            return Decide($"clean {CleanToRaise.TotalSeconds:F0} s, frame rate back to {Fps} fps");
        }
        if (TargetMbps >= MaxMbps) return null;
        int raised = Math.Min(MaxMbps, Math.Max(TargetMbps + 1, BitratePlan.RoundMbps(1.1 * TargetMbps)));
        int from = TargetMbps;
        TargetMbps = raised;
        bool probeEnds = Probing && TargetMbps >= MaxMbps;
        if (probeEnds) Probing = false; // a later probe step would only repeat the maximum
        return Decide($"clean {CleanToRaise.TotalSeconds:F0} s, raise {from} -> {raised} Mbps"
            + (probeEnds ? ", at the maximum: probing ends" : ""));
    }

    /// <summary>
    /// Takes the session's cumulative counters as the new baseline without judging them, so
    /// trouble counted while nothing called <see cref="Update"/> (a fixed preset) is not new
    /// trouble after a re-plan. Counters never go back.
    /// </summary>
    public void SyncCounters(int congestionEvents, long framesDropped)
    {
        _lastCongestion = Math.Max(_lastCongestion, congestionEvents);
        _lastDropped = Math.Max(_lastDropped, framesDropped);
    }

    private BitrateDecision? OnTrouble(TimeSpan now, string cause)
    {
        if (TargetMbps > MinMbps)
        {
            _cooldownUntil = now + Cooldown;
            int from = TargetMbps;
            TargetMbps = Cut(TargetMbps, MinMbps);
            return Decide($"{cause}, cut {from} -> {TargetMbps} Mbps");
        }

        if (Mode == BitrateMode.Ultra)
        {
            _cooldownUntil = now + Cooldown;
            Mode = BitrateMode.Auto;
            MinMbps = BitratePlan.AutoFloorMbps;
            int from = TargetMbps;
            TargetMbps = Cut(TargetMbps, MinMbps);
            return Decide($"{cause} at the Ultra floor, switching to the Auto range, cut {from} -> {TargetMbps} Mbps");
        }

        if (Fps > ReducedFps)
        {
            _cooldownUntil = now + Cooldown;
            int from = Fps;
            Fps = ReducedFps;
            return Decide($"{cause} at {TargetMbps} Mbps, frame rate {from} -> {Fps} fps");
        }

        if (!_holdWarned)
        {
            _holdWarned = true;
            Log.Warn(Cat, $"{cause} at {TargetMbps} Mbps and {Fps} fps: nothing left to cut, holding");
        }
        return null;
    }

    /// <summary>
    /// Adopts a new plan mid-cast (the quality or the Ultra setting changed). Takes the plan's
    /// mode and range; an adaptive plan keeps the current target clamped into the new range, or
    /// jumps to the plan's start when that is higher (switching to Ultra), and probes again. A
    /// fixed plan sets its rate and stops adapting (<see cref="Update"/> returns null until an
    /// adaptive plan comes). The configured frame rate comes back. Cooldown and clean timers restart.
    /// </summary>
    /// <returns>The change to apply, or null when target, frame rate and mode are unchanged.</returns>
    public BitrateDecision? Replan(BitratePlan plan, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(plan);
        int oldTarget = TargetMbps, oldFps = Fps;
        BitrateMode oldMode = Mode;

        _plan = plan;
        Mode = plan.Mode;
        MinMbps = plan.MinMbps;
        MaxMbps = plan.MaxMbps;
        TargetMbps = plan.Adaptive
            ? Math.Clamp(Math.Max(TargetMbps, plan.StartMbps), MinMbps, MaxMbps)
            : plan.StartMbps;
        Fps = _configuredFps;
        Probing = plan.Adaptive && TargetMbps < MaxMbps;
        _cleanSince = now;
        _probeCleanSince = now;
        _cooldownUntil = now;
        _holdWarned = false;

        string what = plan.Adaptive
            ? $"{BitratePlan.Name(Mode)} adaptive {MinMbps}-{MaxMbps} Mbps, target {oldTarget} -> {TargetMbps} Mbps"
                + (Probing ? ", probing" : "")
            : $"{BitratePlan.Name(Mode)} fixed {TargetMbps} Mbps (was {oldTarget}), adapting stops";
        string reason = $"re-plan: {what}" + (Fps != oldFps ? $", frame rate {oldFps} -> {Fps} fps" : "");
        Log.Info(Cat, reason);
        if (TargetMbps == oldTarget && Fps == oldFps && Mode == oldMode) return null;
        return new BitrateDecision(TargetMbps, Fps, Mode, reason);
    }

    /// <summary>
    /// The value to save as the receiver's last good bitrate when a session ends, or null to keep
    /// what is saved. A session that was held at its own maximum (for example Auto with Ultra off,
    /// capped at 25 Mbps) says nothing about the network above that, so it never lowers a higher
    /// saved value (learned under Ultra). Anything else saves the session's value.
    /// </summary>
    /// <param name="savedMbps">The value saved now (null if none).</param>
    /// <param name="sessionGoodMbps">This session's <see cref="LastGoodMbps"/> (null if none).</param>
    /// <param name="sessionMaxMbps">This session's <see cref="MaxMbps"/> when it ended.</param>
    public static int? LastGoodToSave(int? savedMbps, int? sessionGoodMbps, int sessionMaxMbps)
    {
        if (sessionGoodMbps is not int good) return null;
        if (savedMbps is int saved && (saved == good || (saved > good && good >= sessionMaxMbps))) return null;
        return good;
    }

    private static int Cut(int target, int min) => Math.Max(min, BitratePlan.RoundMbps(0.7 * target));

    private BitrateDecision Decide(string reason)
    {
        Log.Info(Cat, $"{reason} ({BitratePlan.Name(Mode)} {MinMbps}-{MaxMbps} Mbps)");
        return new BitrateDecision(TargetMbps, Fps, Mode, reason);
    }
}
