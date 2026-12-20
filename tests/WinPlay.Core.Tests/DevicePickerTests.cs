// SPDX-License-Identifier: GPL-3.0-or-later
using WinPlay.Core.Discovery;
using Xunit;

namespace WinPlay.Core.Tests;

/// <summary>
/// Collapse tests over a made-up home network with the shapes AirPlay receivers advertise:
/// a standalone HomePod mini, a HomePod stereo pair ("Study"), an Apple TV–led group
/// containing a nested stereo pair ("Living Room TV", 3 devices), and a Shairport
/// third-party speaker.
/// </summary>
public class DevicePickerTests
{
    private const string StudyGid = "11111111-1111-1111-1111-111111111111+1+22222222-2222-2222-2222-222222222222";
    private const string StudyTsid = "11111111-1111-1111-1111-111111111111";
    private const string LrGid = "33333333-3333-3333-3333-333333333333";
    private const string LrTsid = "44444444-4444-4444-4444-444444444444";

    private static AirPlayDevice HomePod(string id, string name, string? gid = null, string? gpn = null,
        bool igl = false, string? tsid = null, string? pgid = null) => new()
    {
        DeviceId = id, Name = name, Model = "AudioAccessory5,1",
        RawFeatures = (ulong)(AirPlayFeatures.SupportsAirPlayAudio | AirPlayFeatures.SupportsPtp),
        GroupId = gid, GroupPublicName = gpn, IsGroupLeader = igl,
        GroupContainsLeader = gid is not null, TightSyncId = tsid, ParentGroupId = pgid,
        ParentGroupContainsLeader = pgid is not null,
    };

    private static List<AirPlayDevice> SampleLanFixture() =>
    [
        HomePod("AABBCC000001", "Guest Bedroom", gid: "55555555-5555-5555-5555-555555555555+00000001", igl: true),
        HomePod("AABBCC000002", "Study HomePod R", gid: StudyGid, gpn: "Study", igl: true, tsid: StudyTsid),
        HomePod("AABBCC000003", "Study HomePod L", gid: StudyGid, gpn: "Study", igl: false, tsid: StudyTsid, pgid: StudyGid),
        new AirPlayDevice
        {
            DeviceId = "AABBCC000004", Name = "Living Room TV", Model = "AppleTV11,1",
            RawFeatures = (ulong)(AirPlayFeatures.SupportsAirPlayAudio | AirPlayFeatures.SupportsAirPlayScreen | AirPlayFeatures.SupportsPtp),
            GroupId = LrGid, GroupPublicName = "Living Room TV", IsGroupLeader = true, GroupContainsLeader = true,
        },
        HomePod("AABBCC000005", "Living Room", gid: LrGid, gpn: "Living Room TV", tsid: LrTsid, pgid: LrGid),
        HomePod("AABBCC000006", "Living Room (3)", gid: LrGid, gpn: "Living Room TV", tsid: LrTsid, pgid: LrGid),
        new AirPlayDevice
        {
            DeviceId = "AABBCC000007", Name = "Den Speaker", Model = "Shairport Sync",
            RawFeatures = (ulong)(AirPlayFeatures.SupportsAirPlayAudio | AirPlayFeatures.HasUnifiedAdvertiserInfo),
            GroupId = "66666666-6666-6666-6666-666666666666",
        },
    ];

    [Fact]
    public void Seven_Devices_Collapse_To_Four_Rows()
    {
        var entries = DevicePicker.Collapse(SampleLanFixture());
        Assert.Equal(4, entries.Count);
        Assert.Equal(["Den Speaker", "Guest Bedroom", "Living Room TV", "Study"],
            entries.Select(e => e.DisplayName).ToArray());
    }

    [Fact]
    public void Stereo_Pair_Is_One_Row_With_Leader_First()
    {
        var study = DevicePicker.Collapse(SampleLanFixture()).Single(e => e.DisplayName == "Study");

        Assert.Equal(PickerEntryKind.StereoPair, study.Kind);
        Assert.Equal("Stereo Pair", study.Subtitle);
        Assert.Equal(2, study.Members.Count);
        Assert.Equal("AABBCC000002", study.Leader.DeviceId);       // igl=1 → R is leader
        Assert.Same(study.Leader, study.Members[0]);
        Assert.True(study.IsAudioCapable);
        Assert.False(study.IsMirroringCapable);
    }

    [Fact]
    public void AppleTv_Led_Group_Collapses_Nested_Pair_And_Is_Mirroring_Eligible()
    {
        var lr = DevicePicker.Collapse(SampleLanFixture()).Single(e => e.DisplayName == "Living Room TV");

        Assert.Equal(PickerEntryKind.Group, lr.Kind);
        Assert.Equal(3, lr.Members.Count);
        Assert.Equal("3 devices", lr.Subtitle);
        Assert.Equal("AABBCC000004", lr.Leader.DeviceId);          // the Apple TV leads
        Assert.Equal(AirPlayDeviceSubtype.AppleTv, lr.Leader.Subtype);
        Assert.True(lr.IsMirroringCapable);
    }

    [Fact]
    public void Standalone_HomePod_With_Own_Gid_Is_Single()
    {
        var guest = DevicePicker.Collapse(SampleLanFixture()).Single(e => e.DisplayName == "Guest Bedroom");

        Assert.Equal(PickerEntryKind.Single, guest.Kind);
        Assert.Equal("HomePod mini", guest.Subtitle);
        Assert.False(guest.IsMirroringCapable);
    }

    [Fact]
    public void Leaderless_Third_Party_Speaker_Still_Gets_A_Row()
    {
        var den = DevicePicker.Collapse(SampleLanFixture()).Single(e => e.DisplayName == "Den Speaker");

        Assert.Equal(PickerEntryKind.Single, den.Kind);
        Assert.Same(den.Leader, den.Members[0]);
        Assert.True(den.IsAudioCapable);
        Assert.False(den.IsMirroringCapable);
    }

    [Fact]
    public void Two_Homepods_Sharing_Gid_Without_Tsid_Are_A_Group_Not_A_Pair()
    {
        List<AirPlayDevice> devices =
        [
            HomePod("A", "Kitchen", gid: "G1", gpn: "Everywhere", igl: true),
            HomePod("B", "Bedroom", gid: "G1", gpn: "Everywhere"),
        ];
        var entry = Assert.Single(DevicePicker.Collapse(devices));
        Assert.Equal(PickerEntryKind.Group, entry.Kind);
        Assert.Equal("Everywhere", entry.DisplayName);
        Assert.Equal("2 devices", entry.Subtitle);
    }

    [Fact]
    public void Devices_Without_Any_Group_Info_Each_Get_A_Row()
    {
        List<AirPlayDevice> devices =
        [
            new() { DeviceId = "A", Name = "Speaker A" },
            new() { DeviceId = "B", Name = "Speaker B" },
        ];
        Assert.Equal(2, DevicePicker.Collapse(devices).Count);
    }

    [Fact]
    public void Pair_Members_With_Divergent_Gids_Still_Collapse_To_One_Row()
    {
        // Reproduces the streaming bug: while a pair is receiving audio its members can
        // advertise different group ids. They share a tsid, so must remain a single row
        // (not split into two) — and keep the same stable Key so the UI updates in place.
        List<AirPlayDevice> idle =
        [
            HomePod("AABBCC000002", "Study HomePod R", gid: StudyGid, gpn: "Study", igl: true, tsid: StudyTsid),
            HomePod("AABBCC000003", "Study HomePod L", gid: StudyGid, gpn: "Study", tsid: StudyTsid, pgid: StudyGid),
        ];
        List<AirPlayDevice> streaming =
        [
            HomePod("AABBCC000002", "Study HomePod R", gid: "NOW-PLAYING-R", igl: true, tsid: StudyTsid),
            HomePod("AABBCC000003", "Study HomePod L", gid: "NOW-PLAYING-L", tsid: StudyTsid),
        ];

        var idleEntry = Assert.Single(DevicePicker.Collapse(idle));
        var streamingEntry = Assert.Single(DevicePicker.Collapse(streaming));

        Assert.Equal(PickerEntryKind.StereoPair, streamingEntry.Kind);
        Assert.Equal(2, streamingEntry.Members.Count);
        Assert.Equal(idleEntry.Key, streamingEntry.Key); // same row identity → no duplicate
    }
}
