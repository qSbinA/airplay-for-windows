// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.Core.Mirror;
using Xunit;

namespace WinPlay.Core.Tests;

public class BitrateControllerTests
{
    private static readonly ReceiverProfile Tv = ReceiverProfile.Recognize("SmartTV-55X", 1920, 1080);
    private static readonly ReceiverProfile AppleTv4K = ReceiverProfile.Recognize("AppleTV14,1", 3840, 2160);
    private static readonly LinkInfo FastWifi = new(LinkKind.WiFi, 1200, 90);

    private static BitratePlan Plan(BitrateMode mode, bool ultra = false, int? lastGood = null, ReceiverProfile? rx = null) =>
        BitratePlan.Compute(new BitratePlanInput(1728, 1080, 60, mode, ultra, rx ?? Tv, FastWifi, lastGood));

    /// <summary>A typical start: a TV with AirPlay, 1728x1080@60 estimate 11 Mbps.</summary>
    private static BitratePlan Estimate(BitrateMode mode, bool ultra = false) => Plan(mode, ultra);

    /// <summary>Drives a controller with a clock and cumulative counters, like the once-a-second sampler.</summary>
    private sealed class Rig(BitratePlan plan, int fps = 60)
    {
        public BitrateController C { get; } = new(plan, fps, TimeSpan.Zero);
        private int _seconds, _congestion;
        private long _dropped;

        public int Seconds => _seconds;

        public BitrateDecision? Clean() => Tick(0);
        public BitrateDecision? Congest() => Tick(1);
        public BitrateDecision? Drop() { _dropped += 3; return Tick(0); }
        public BitrateDecision? Backlog(double ms) => Tick(0, ms);

        public BitrateDecision? Tick(int congestion, double backlogMs = 0)
        {
            _seconds++;
            _congestion += congestion;
            return C.Update(new BitrateSample(TimeSpan.FromSeconds(_seconds), _congestion, _dropped, backlogMs));
        }

        public BitrateDecision? Replan(BitratePlan plan) => C.Replan(plan, TimeSpan.FromSeconds(_seconds));

        /// <summary>Runs clean seconds until a decision comes back (or the limit passes); returns it.</summary>
        public BitrateDecision? CleanUntilDecision(int limit = 60)
        {
            for (int i = 0; i < limit; i++)
                if (Clean() is { } d) return d;
            return null;
        }
    }

    [Fact]
    public void StartsAtThePlan()
    {
        var c = new BitrateController(Plan(BitrateMode.Auto, lastGood: 20), 60, TimeSpan.Zero);
        Assert.Equal(20, c.TargetMbps);
        Assert.Equal(60, c.Fps);
        Assert.Equal(BitrateMode.Auto, c.Mode);
        Assert.Equal((6, 25), (c.MinMbps, c.MaxMbps));
        Assert.Null(c.LastGoodMbps);
    }

    [Fact]
    public void Congestion_CutsBy30Percent()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 20));
        var d = r.Congest();
        Assert.NotNull(d);
        Assert.Equal(14, d.Value.TargetMbps);
        Assert.Equal(60, d.Value.Fps);
        Assert.Equal(BitrateMode.Auto, d.Value.Mode);
        Assert.Equal(14, r.C.TargetMbps);
    }

    [Fact]
    public void Cooldown_NoSecondCutWithin5Seconds()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 20));
        Assert.Equal(14, r.Congest()!.Value.TargetMbps);   // t=1, cooldown until t=6
        Assert.Null(r.Congest());                          // t=2
        Assert.Null(r.Congest());                          // t=3
        Assert.Null(r.Congest());                          // t=4
        Assert.Null(r.Congest());                          // t=5
        Assert.Equal(10, r.Congest()!.Value.TargetMbps);   // t=6: 0.7 x 14 = 9.8 -> 10
        Assert.Equal(10, r.C.TargetMbps);
    }

    [Fact]
    public void FramesDropped_AloneIsTrouble()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 20));
        Assert.Equal(14, r.Drop()!.Value.TargetMbps);
    }

    [Fact]
    public void Backlog_Over150ms_IsTrouble_ExactlyAt150IsNot()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 20));
        Assert.Null(r.Backlog(150));
        var d = r.Backlog(151);
        Assert.NotNull(d);
        Assert.Equal(14, d.Value.TargetMbps);
        Assert.Contains("backlog", d.Value.Reason);
    }

    [Fact]
    public void UnchangedCumulativeCountersAreNotTrouble()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 20));
        r.Congest();
        for (int i = 0; i < 10; i++) Assert.Null(r.Clean()); // counter stays at 1: no new trouble
        Assert.Equal(14, r.C.TargetMbps);
    }

    [Fact]
    public void Raise_After20CleanSeconds_By10PercentAtLeast1()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 14));
        Assert.Equal(10, r.Congest()!.Value.TargetMbps);      // t=1: trouble ends probing, cut 14 -> 10
        Assert.False(r.C.Probing);
        for (int i = 0; i < 19; i++) Assert.Null(r.Clean());
        var d = r.Clean();                                    // t=21 = 20 s after the trouble
        Assert.Equal(21, r.Seconds);
        Assert.Equal(11, d!.Value.TargetMbps);                // max(10+1, 11)
        for (int i = 0; i < 19; i++) Assert.Null(r.Clean());
        Assert.Equal(12, r.Clean()!.Value.TargetMbps);        // max(12, round(12.1)=12)
        r = new Rig(Plan(BitrateMode.Auto, true, lastGood: 43));
        Assert.Equal(30, r.Congest()!.Value.TargetMbps);      // 0.7 x 43 = 30.1 -> 30
        Assert.Equal(33, r.CleanUntilDecision()!.Value.TargetMbps); // 10 % beats +1 when larger
    }

    [Fact]
    public void Trouble_ResetsTheCleanTimer_EvenInsideTheCooldown()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 20));
        r.Congest();                                  // t=1 cut to 14
        for (int i = 0; i < 2; i++) r.Clean();        // t=2..3
        Assert.Null(r.Congest());                     // t=4, inside cooldown: no cut, but not clean
        for (int i = 0; i < 19; i++) Assert.Null(r.Clean()); // t=5..23
        Assert.Equal(15, r.Clean()!.Value.TargetMbps);       // t=24 = 20 s after t=4
    }

    [Fact]
    public void NeverAboveMax()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 24));
        Assert.Equal(25, r.CleanUntilDecision()!.Value.TargetMbps);
        for (int i = 0; i < 200; i++) Assert.Null(r.Clean());
        Assert.Equal(25, r.C.TargetMbps);
        Assert.Equal(25, r.C.LastGoodMbps);
    }

    [Fact]
    public void NeverBelowMin()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 7));
        Assert.Equal(6, r.Congest()!.Value.TargetMbps);  // 0.7 x 7 = 4.9 -> floor 6
        Assert.Equal(6, r.C.TargetMbps);
        for (int i = 0; i < 100; i++)
        {
            r.Congest();
            Assert.True(r.C.TargetMbps >= 6);
        }
    }

    [Fact]
    public void Ultra_AtItsFloor_HandsOverToTheAutoRange_AndCuts()
    {
        var plan = Plan(BitrateMode.Ultra, true, lastGood: 25, rx: AppleTv4K); // Ultra [25, 100], start 25
        Assert.Equal((BitrateMode.Ultra, 25, 100, 25), (plan.Mode, plan.MinMbps, plan.MaxMbps, plan.StartMbps));
        var r = new Rig(plan);
        var d = r.Congest();
        Assert.NotNull(d);
        Assert.Equal(BitrateMode.Auto, d.Value.Mode);
        Assert.Equal(18, d.Value.TargetMbps);           // 0.7 x 25 = 17.5 -> 18
        Assert.Equal(BitrateMode.Auto, r.C.Mode);
        Assert.Equal((6, 100), (r.C.MinMbps, r.C.MaxMbps));
    }

    [Fact]
    public void Ultra_AboveItsFloor_CutsWithinTheUltraRange()
    {
        var r = new Rig(Plan(BitrateMode.Ultra, true, rx: AppleTv4K)); // start 80
        Assert.Equal(56, r.Congest()!.Value.TargetMbps);
        Assert.Equal(BitrateMode.Ultra, r.C.Mode);
        for (int i = 0; i < 5; i++) r.Clean();
        Assert.Equal(39, r.Congest()!.Value.TargetMbps);
        for (int i = 0; i < 5; i++) r.Clean();
        Assert.Equal(27, r.Congest()!.Value.TargetMbps);
        for (int i = 0; i < 5; i++) r.Clean();
        Assert.Equal(25, r.Congest()!.Value.TargetMbps); // 18.9 clamped to the Ultra floor
        Assert.Equal(BitrateMode.Ultra, r.C.Mode);
        for (int i = 0; i < 5; i++) r.Clean();
        var d = r.Congest()!.Value;                       // now at the floor: hand over
        Assert.Equal(BitrateMode.Auto, d.Mode);
        Assert.Equal(18, d.TargetMbps);
    }

    [Fact]
    public void Auto_At6_DropsTo30Fps_ThenHolds_ThenRestores60First()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 6));
        var d = r.Congest();                     // t=1
        Assert.Equal((6, 30), (d!.Value.TargetMbps, d.Value.Fps));
        Assert.Equal(30, r.C.Fps);

        for (int i = 0; i < 4; i++) r.Clean();   // t=2..5
        Assert.Null(r.Congest());                // t=6: at 6 Mbps and 30 fps, nothing left: hold
        Assert.Null(r.Congest());
        Assert.Equal((6, 30), (r.C.TargetMbps, r.C.Fps));

        // 20 s clean: the frame rate comes back before any bitrate raise.
        d = r.CleanUntilDecision();
        Assert.Equal((6, 60), (d!.Value.TargetMbps, d.Value.Fps));
        Assert.Equal(60, r.C.Fps);
        d = r.CleanUntilDecision();
        Assert.Equal((7, 60), (d!.Value.TargetMbps, d.Value.Fps));
    }

    [Fact]
    public void ConfiguredFps30_NeverDropsFurther()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 6), fps: 30);
        Assert.Null(r.Congest());
        Assert.Equal(30, r.C.Fps);
        Assert.Equal(7, r.CleanUntilDecision()!.Value.TargetMbps);
    }

    [Fact]
    public void LastGood_IsTheHighestTargetThatStayedClean20Seconds()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 14));
        r.Congest();                                      // ends probing: cut 14 -> 10
        Assert.Null(r.C.LastGoodMbps);
        for (int i = 0; i < 10; i++) r.Clean();
        Assert.Null(r.C.LastGoodMbps);                    // 10 s is not enough
        r.CleanUntilDecision();                           // 10 clean 20 s -> raise to 11
        Assert.Equal(10, r.C.LastGoodMbps);
        r.CleanUntilDecision();                           // 11 clean -> raise to 12
        Assert.Equal(11, r.C.LastGoodMbps);
        r.Congest();                                      // 12 failed before 20 s: cut to 8
        Assert.Equal(8, r.C.TargetMbps);
        Assert.Equal(11, r.C.LastGoodMbps);
        r.CleanUntilDecision();                           // 8 clean, lower than 11: kept at 11
        Assert.Equal(11, r.C.LastGoodMbps);
    }

    [Fact]
    public void LastGood_DropsWhenThatRateLaterFails()
    {
        var r = new Rig(Plan(BitrateMode.Auto, ultra: true, lastGood: 40));
        r.Congest();                                      // ends probing: cut 40 -> 28
        r.CleanUntilDecision();                           // 28 clean 20 s -> raise to 31
        Assert.Equal(28, r.C.LastGoodMbps);
        r.Congest();                                      // 31 failed, above last good: kept
        Assert.Equal(22, r.C.TargetMbps);
        Assert.Equal(28, r.C.LastGoodMbps);
        CleanFor(r, 5);
        r.Congest();                                      // 22 fails too (at or below 28): cut 22 -> 15
        Assert.Equal(15, r.C.TargetMbps);
        Assert.True(r.C.LastGoodMbps <= 15);               // the next cast must not start at 28
        Assert.Equal(15, BitrateController.LastGoodToSave(40, r.C.LastGoodMbps, r.C.MaxMbps));
    }

    [Theory]
    [InlineData(BitrateMode.High)]
    [InlineData(BitrateMode.Balanced)]
    [InlineData(BitrateMode.DataSaver)]
    public void NonAdaptivePlan_NeverChanges(BitrateMode mode)
    {
        var plan = Plan(mode);
        Assert.False(plan.Adaptive);
        var r = new Rig(plan);
        int start = r.C.TargetMbps;
        for (int i = 0; i < 100; i++)
        {
            Assert.Null(i % 3 == 0 ? r.Congest() : i % 3 == 1 ? r.Backlog(1000) : r.Clean());
        }
        Assert.Equal(start, r.C.TargetMbps);
        Assert.Equal(60, r.C.Fps);
        Assert.Equal(mode, r.C.Mode);
        Assert.Null(r.C.LastGoodMbps);
    }

    [Theory]
    [InlineData(70, 25, 25, null)]   // Auto (Ultra off) held at its 25 cap: keep the 70 learned under Ultra
    [InlineData(70, 40, 100, 40)]    // Ultra session that really backed off: save the lower value
    [InlineData(20, 25, 25, 25)]     // capped session above the saved value: save it
    [InlineData(25, 25, 25, null)]   // unchanged: nothing to write
    [InlineData(null, 18, 25, 18)]   // first session for this receiver
    [InlineData(70, null, 100, null)] // nothing stayed clean 20 s: keep the saved value
    [InlineData(70, 20, 25, 20)]     // Auto below its cap: the network held it, save it
    public void LastGoodToSave_never_lets_a_range_capped_session_lower_the_saved_value(int? saved, int? good, int max, int? expected)
    {
        Assert.Equal(expected, BitrateController.LastGoodToSave(saved, good, max));
    }

    [Fact]
    public void Auto_session_without_Ultra_keeps_a_higher_Ultra_last_good()
    {
        var r = new Rig(Plan(BitrateMode.Auto, ultra: false, lastGood: 70));
        Assert.Equal(25, r.C.MaxMbps);
        r.CleanUntilDecision();
        for (int i = 0; i < 21; i++) r.Clean();
        Assert.Equal(25, r.C.LastGoodMbps);
        Assert.Null(BitrateController.LastGoodToSave(70, r.C.LastGoodMbps, r.C.MaxMbps));
    }

    // ------------------------------------------------------------ probe phase (fast climb)

    /// <summary>Runs clean seconds, collecting every decision, until the limit.</summary>
    private static List<(int Second, BitrateDecision D)> CleanFor(Rig r, int seconds)
    {
        var list = new List<(int, BitrateDecision)>();
        for (int i = 0; i < seconds; i++)
            if (r.Clean() is { } d) list.Add((r.Seconds, d));
        return list;
    }

    [Fact]
    public void Probe_Auto_UltraOff_Climbs11To25_In4StepsOf5Seconds()
    {
        var plan = Estimate(BitrateMode.Auto);
        Assert.Equal((11, 25), (plan.StartMbps, plan.MaxMbps));
        var r = new Rig(plan);
        Assert.True(r.C.Probing);
        var steps = CleanFor(r, 60);
        Assert.Equal(new[] { 14, 18, 23, 25 }, steps.Select(s => s.D.TargetMbps));
        Assert.Equal(new[] { 5, 10, 15, 20 }, steps.Select(s => s.Second));
        Assert.Contains("(probing)", steps[0].D.Reason);
        Assert.False(r.C.Probing);                       // at the maximum: probing ends
        Assert.Equal(25, r.C.TargetMbps);
    }

    [Fact]
    public void Probe_Auto_UltraOn_ClimbsToTvCap50_In7Steps_About35Seconds()
    {
        var plan = Estimate(BitrateMode.Auto, ultra: true);
        Assert.Equal((11, 50), (plan.StartMbps, plan.MaxMbps));
        var r = new Rig(plan);
        var steps = CleanFor(r, 120);
        Assert.Equal(new[] { 14, 18, 23, 29, 36, 45, 50 }, steps.Select(s => s.D.TargetMbps));
        Assert.Equal(35, steps[^1].Second);
        Assert.Equal(50, r.C.TargetMbps);
        Assert.False(r.C.Probing);
    }

    [Fact]
    public void Probe_StepIsAtLeast2Mbps()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 6));   // 1.25 x 6 = 7.5 -> 8 = +2
        Assert.Equal(8, r.CleanUntilDecision()!.Value.TargetMbps);
        r = new Rig(Plan(BitrateMode.Auto, lastGood: 7));       // 1.25 x 7 = 8.75 -> 9 = +2
        Assert.Equal(9, r.CleanUntilDecision()!.Value.TargetMbps);
    }

    [Fact]
    public void Probe_EndsOnFirstTrouble_ThenNormal10PercentPer20Seconds()
    {
        var r = new Rig(Estimate(BitrateMode.Auto, ultra: true));
        CleanFor(r, 10);                                 // 11 -> 14 -> 18 at t=10
        Assert.Equal(18, r.C.TargetMbps);
        var d = r.Congest();                             // t=11
        Assert.Equal(13, d!.Value.TargetMbps);           // 0.7 x 18 = 12.6 -> 13
        Assert.False(r.C.Probing);
        for (int i = 0; i < 19; i++) Assert.Null(r.Clean()); // no 5 s raises any more
        d = r.Clean();                                   // t=31
        Assert.Equal(31, r.Seconds);
        Assert.Equal(14, d!.Value.TargetMbps);           // +10 %, at least 1
        Assert.DoesNotContain("probing", d.Value.Reason);
    }

    [Fact]
    public void Probe_BacklogAtOrAbove50ms_BlocksTheRaise_ButIsNotTrouble()
    {
        var r = new Rig(Estimate(BitrateMode.Auto));
        for (int i = 0; i < 4; i++) Assert.Null(r.Clean());   // t=1..4
        Assert.Null(r.Backlog(50));                           // t=5: would have raised
        Assert.True(r.C.Probing);                             // not trouble: still probing
        Assert.Equal(11, r.C.TargetMbps);
        for (int i = 0; i < 4; i++) Assert.Null(r.Clean());   // t=6..9
        Assert.Equal(14, r.Clean()!.Value.TargetMbps);        // t=10: 5 s clean after the backlog
        for (int i = 0; i < 4; i++) Assert.Null(r.Clean());
        Assert.Equal(18, r.Backlog(49)!.Value.TargetMbps);    // 49 ms counts as clean
    }

    [Fact]
    public void Probe_PersistentBacklog_FallsBackToThe20SecondRule()
    {
        var r = new Rig(Estimate(BitrateMode.Auto));
        BitrateDecision? d = null;
        for (int i = 0; i < 20 && d is null; i++) d = r.Backlog(80);
        Assert.Equal(20, r.Seconds);
        Assert.Equal(12, d!.Value.TargetMbps);                // the normal +10 % (at least 1)
        Assert.Equal(11, r.C.LastGoodMbps);                   // 11 held clean 20 s
    }

    [Fact]
    public void LastGood_UnderProbing_IsNotSetByFastRaises_OnlyAfter20sHeld()
    {
        var r = new Rig(Estimate(BitrateMode.Auto));
        CleanFor(r, 20);                                      // 11 -> 25 at t=20, probing ends
        Assert.Null(r.C.LastGoodMbps);                        // 14, 18, 23 were held 5 s only
        CleanFor(r, 19);
        Assert.Null(r.C.LastGoodMbps);                        // t=39: 25 held 19 s
        r.Clean();                                            // t=40: 20 s at the max
        Assert.Equal(25, r.C.LastGoodMbps);

        r = new Rig(Estimate(BitrateMode.Auto, ultra: true));
        CleanFor(r, 15);                                      // 11 -> 14 -> 18 -> 23
        r.Congest();                                          // 23 failed: cut to 16, probing ends
        Assert.Null(r.C.LastGoodMbps);
        r.CleanUntilDecision();                               // 16 held 20 s -> raise
        Assert.Equal(16, r.C.LastGoodMbps);
    }

    // ------------------------------------------------------------ live re-plan

    [Fact]
    public void Replan_AutoToUltra_JumpsToTheUltraStart_AndProbesAgain()
    {
        var r = new Rig(Estimate(BitrateMode.Auto));          // a typical log: Auto 6-25, start 11
        CleanFor(r, 5);                                       // probing raised 11 -> 14
        Assert.Equal(14, r.C.TargetMbps);
        var ultra = Estimate(BitrateMode.Ultra, ultra: true); // TV C 50: Ultra 25-50, start 40
        Assert.Equal((BitrateMode.Ultra, 25, 50, 40), (ultra.Mode, ultra.MinMbps, ultra.MaxMbps, ultra.StartMbps));
        var d = r.Replan(ultra);
        Assert.Equal((40, 60, BitrateMode.Ultra), (d!.Value.TargetMbps, d.Value.Fps, d.Value.Mode));
        Assert.Equal((25, 50), (r.C.MinMbps, r.C.MaxMbps));
        Assert.True(r.C.Probing);
        var steps = CleanFor(r, 10);
        Assert.Equal(new[] { 50 }, steps.Select(s => s.D.TargetMbps)); // 40 -> 50 (cap) after 5 s
        Assert.Equal(10, steps[0].Second);
    }

    [Fact]
    public void Replan_AutoUltraOff_ToAutoUltraOn_RaisesTheCeiling_KeepsTheTarget()
    {
        var r = new Rig(Estimate(BitrateMode.Auto));
        CleanFor(r, 20);                                      // at 25, probing ended
        var d = r.Replan(Estimate(BitrateMode.Auto, ultra: true)); // Auto 6-50, start 11 < 25
        Assert.Null(d);                                       // target, fps and mode unchanged
        Assert.Equal((25, 50), (r.C.TargetMbps, r.C.MaxMbps));
        Assert.True(r.C.Probing);
        Assert.Equal(31, r.CleanUntilDecision()!.Value.TargetMbps); // 1.25 x 25 = 31.25 -> 31
    }

    [Fact]
    public void Replan_UltraToAuto_UltraOff_ClampsTo25()
    {
        var r = new Rig(Estimate(BitrateMode.Ultra, ultra: true)); // start 40
        Assert.Equal(40, r.C.TargetMbps);
        var d = r.Replan(Estimate(BitrateMode.Auto));          // Auto 6-25
        Assert.Equal((25, BitrateMode.Auto), (d!.Value.TargetMbps, d.Value.Mode));
        Assert.Equal((6, 25), (r.C.MinMbps, r.C.MaxMbps));
        Assert.False(r.C.Probing);                             // already at the maximum
        for (int i = 0; i < 60; i++) Assert.Null(r.Clean());
        Assert.Equal(25, r.C.TargetMbps);
    }

    [Fact]
    public void Replan_ToFixedHigh_StopsAdapting()
    {
        var r = new Rig(Estimate(BitrateMode.Auto, ultra: true));
        CleanFor(r, 20);                                       // 11 -> 29
        Assert.Equal(29, r.C.TargetMbps);
        var high = Plan(BitrateMode.High);
        Assert.False(high.Adaptive);
        var d = r.Replan(high);
        Assert.Equal((25, BitrateMode.High), (d!.Value.TargetMbps, d.Value.Mode));
        Assert.False(r.C.Adaptive);
        for (int i = 0; i < 60; i++) Assert.Null(i % 2 == 0 ? r.Congest() : r.Clean());
        Assert.Equal(25, r.C.TargetMbps);
    }

    [Fact]
    public void Replan_FixedToAdaptive_ResumesAdapting()
    {
        var r = new Rig(Plan(BitrateMode.Balanced));           // fixed 12
        for (int i = 0; i < 10; i++) Assert.Null(r.Congest()); // counters still tracked while fixed
        var d = r.Replan(Estimate(BitrateMode.Auto));          // Auto 6-25, start 11 < 12: keep 12
        Assert.Equal((12, BitrateMode.Auto), (d!.Value.TargetMbps, d.Value.Mode)); // mode changed
        Assert.True(r.C.Adaptive);
        Assert.True(r.C.Probing);
        Assert.Equal(15, r.CleanUntilDecision()!.Value.TargetMbps); // 1.25 x 12 = 15 after 5 s
        Assert.Equal(11, r.Congest()!.Value.TargetMbps);       // trouble cuts again: 0.7 x 15 = 10.5 -> 11
    }

    [Fact]
    public void Replan_AdaptiveToFixedAndBack_StaleCountersSynced_NoCut()
    {
        var c = new BitrateController(Estimate(BitrateMode.Auto), 60, TimeSpan.Zero);
        c.Update(new BitrateSample(TimeSpan.FromSeconds(1), 3, 0, 0));   // congestion 3 before the switch
        c.Replan(Plan(BitrateMode.High), TimeSpan.FromSeconds(2));       // fixed 25: the app's loop stops calling Update
        // While High runs, the session's congestion goes 3 -> 7 and nothing feeds the controller.
        c.SyncCounters(7, 4);                                            // the app syncs before the re-plan
        c.Replan(Estimate(BitrateMode.Auto, ultra: true), TimeSpan.FromSeconds(60)); // Auto 6-50: probes from 25
        Assert.True(c.Adaptive);
        Assert.True(c.Probing);
        Assert.Equal(25, c.TargetMbps);
        Assert.Null(c.Update(new BitrateSample(TimeSpan.FromSeconds(61), 7, 4, 0))); // old trouble is not new
        Assert.Equal(25, c.TargetMbps);
        Assert.Equal(18, c.Update(new BitrateSample(TimeSpan.FromSeconds(62), 8, 4, 0))!.Value.TargetMbps); // new trouble still cuts
    }

    [Fact]
    public void SyncCounters_NeverGoesBack()
    {
        var c = new BitrateController(Estimate(BitrateMode.Auto), 60, TimeSpan.Zero);
        c.SyncCounters(5, 5);
        c.SyncCounters(2, 1);
        Assert.Null(c.Update(new BitrateSample(TimeSpan.FromSeconds(1), 5, 5, 0)));
    }

    [Fact]
    public void Probing_20sRaiseReachingTheMaximum_EndsProbing_NoNoOpDecision()
    {
        var r = new Rig(Estimate(BitrateMode.Auto, ultra: true)); // Auto 6-50, start 11
        while (r.C.TargetMbps < 45 && r.Seconds < 120) r.Clean();
        Assert.Equal(45, r.C.TargetMbps);                          // 11,14,18,23,29,36,45
        Assert.True(r.C.Probing);
        BitrateDecision? raise = null;
        for (int i = 0; i < 20; i++) raise ??= r.Backlog(80);      // backlog blocks probe raises; 20 s rule raises
        Assert.Equal(50, raise!.Value.TargetMbps);
        Assert.False(r.C.Probing);
        for (int i = 0; i < 30; i++) Assert.Null(r.Clean());       // no "raise 50 -> 50"
    }

    [Fact]
    public void Replan_RestoresTheConfiguredFrameRate()
    {
        var r = new Rig(Plan(BitrateMode.Auto, lastGood: 6));
        Assert.Equal(30, r.Congest()!.Value.Fps);              // at 6 Mbps: 60 -> 30 fps
        var d = r.Replan(Estimate(BitrateMode.Auto, ultra: true));
        Assert.Equal((11, 60), (d!.Value.TargetMbps, d.Value.Fps)); // jumps to start 11, fps back
    }
}
