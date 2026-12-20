// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using WinPlay.Core.Diagnostics;

namespace WinPlay.Core.Audio;

/// <summary>
/// Moves the PC's audio to AirPlay the way a Mac does: while streaming, it mutes the local
/// output endpoint (so the speakers are silent and there is no ~2 s echo against the
/// receiver) and captures the system mix via <see cref="ProcessLoopbackCapture"/>, which
/// keeps working even though the endpoint is muted. On the last destination stopping, the
/// speakers are restored to their previous state.
///
/// If process-loopback capture is unavailable (older Windows), it falls back to ordinary
/// endpoint loopback and does <em>not</em> mute — audio still streams, just without the
/// local‑mute behaviour.
/// </summary>
public sealed class SystemAudioMover : IDisposable
{
    private const string Cat = "audio";

    private readonly object _lock = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private bool _processLoopbackSupported = true;
    private bool _streaming;
    private bool _muteLocalOutput = true;
    // Set only when WE muted an endpoint that was audible; ExitStreaming undoes exactly that.
    private string? _mutedDeviceId;
    private bool _linkVolume = true;

    /// <summary>
    /// While streaming with <see cref="LinkVolume"/> on: the PC's volume is the AirPlay volume
    /// knob and the speakers stay muted. Subscribe to its events for the level.
    /// </summary>
    public SystemVolumeLink VolumeLink { get; } = new();

    /// <summary>
    /// "Laptop volume controls AirPlay". When on, streaming always mutes this PC and links its
    /// volume (<see cref="VolumeLink"/>); <see cref="MuteLocalOutput"/> applies only when off.
    /// Can be changed while streaming with <see cref="SetLinkVolume"/>.
    /// </summary>
    public bool LinkVolume => _linkVolume;

    /// <summary>
    /// Turns the volume link on or off. Turned on while streaming, the link starts at
    /// <paramref name="startPercent"/>: the caller passes the quietest level a receiver plays at
    /// now, so turning it on never makes anything louder.
    /// </summary>
    public void SetLinkVolume(bool on, double startPercent)
    {
        lock (_lock)
        {
            if (_linkVolume == on) return;
            _linkVolume = on;
            Log.Info(Cat, $"laptop volume controls AirPlay: {(on ? "on" : "off")}");
            if (!_streaming) return;
            if (on)
            {
                // Link first (it mutes), then drop our own mute record; if the link cannot
                // start, the PC stays muted the old way.
                bool weMuted = _mutedDeviceId is not null;
                // If we muted it, the PC's own state before casting was "not muted".
                if (_processLoopbackSupported && VolumeLink.Start(startPercent, originalMuteOverride: weMuted ? false : null))
                    RestoreLockedRecordOnly();
                else
                    MuteLocked(); // the link means "PC muted"; keep that even without the link
            }
            else
            {
                if (_muteLocalOutput)
                {
                    // Stay muted through the hand-over (a plain Stop would unmute and play at the
                    // PC's own level until MuteLocked). The mute is then ours to undo at ExitStreaming.
                    string? leftMuted = VolumeLink.StopKeepMuted();
                    if (leftMuted is not null) _mutedDeviceId = leftMuted;
                    else MuteLocked(); // link was not running (or the PC was muted already: a no-op)
                }
                else VolumeLink.Stop(); // back to the PC's own level and mute
            }
        }
    }

    // The link now owns the endpoint's mute and restores it itself: forget that WE muted it,
    // without unmuting (unmuting here would let the laptop play for a moment).
    private void RestoreLockedRecordOnly() => _mutedDeviceId = null;

    /// <summary>
    /// When false, streaming leaves this PC's speakers audible (capture still runs). Can be
    /// changed while streaming: turning it off unmutes at once, turning it on mutes at once.
    /// Ignored while <see cref="LinkVolume"/> links the volume (the PC is always muted then).
    /// </summary>
    public bool MuteLocalOutput
    {
        get { lock (_lock) return _muteLocalOutput; }
        set
        {
            lock (_lock)
            {
                if (_muteLocalOutput == value) return;
                _muteLocalOutput = value;
                Log.Info(Cat, $"mute this PC while casting: {(value ? "on" : "off")}");
                if (!_streaming || VolumeLink.IsLinked) return;
                if (value) MuteLocked();
                else RestoreLocked();
            }
        }
    }

    /// <summary>
    /// Marks streaming as active. With <see cref="LinkVolume"/> on, links the PC volume (set to
    /// <paramref name="startPercent"/>, the AirPlay starting volume) and mutes; otherwise, when
    /// <see cref="MuteLocalOutput"/> is on, mutes the local output. Idempotent: a second stream
    /// joins the running link at its current level.
    /// </summary>
    public void EnterStreaming(double startPercent = 25)
    {
        lock (_lock)
        {
            _streaming = true;
            if (_linkVolume && _processLoopbackSupported)
            {
                if (VolumeLink.IsLinked || StartLinkLocked(startPercent)) return;
                MuteLocked(); // the link was wanted (PC muted) but could not start: still mute
                return;
            }
            if (_muteLocalOutput) MuteLocked();
        }
    }

    private bool StartLinkLocked(double startPercent) =>
        _processLoopbackSupported && VolumeLink.Start(startPercent);

    /// <summary>Ends streaming and restores the local endpoint (level and mute) if this class changed it.</summary>
    public void ExitStreaming()
    {
        lock (_lock)
        {
            _streaming = false;
            VolumeLink.Stop();
            RestoreLocked();
        }
    }

    private void MuteLocked()
    {
        if (_mutedDeviceId is not null || !_processLoopbackSupported) return;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (device.AudioEndpointVolume.Mute)
            {
                Log.Debug(Cat, $"local output \"{device.FriendlyName}\" already muted; leaving it as is");
                return;
            }
            device.AudioEndpointVolume.Mute = true;
            _mutedDeviceId = device.ID;
            Log.Info(Cat, $"muted local output \"{device.FriendlyName}\" while casting");
        }
        catch (COMException ex) when ((uint)ex.HResult == ElementNotFound)
        {
            // Nothing to mute: Windows has no playback device (CreateCaptureSource warns why that matters).
            Log.Debug(Cat, "nothing to mute: Windows has no default playback device");
        }
        catch (Exception ex)
        {
            // No permission or a driver error — carry on without muting.
            Log.Warn(Cat, $"could not mute the local output: {ex.Message}");
        }
    }

    // E_NOTFOUND (HRESULT_FROM_WIN32(ERROR_NOT_FOUND)): what GetDefaultAudioEndpoint returns when
    // Windows has no active playback device ("Element not found").
    private const uint ElementNotFound = 0x80070490;

    /// <summary>
    /// True when Windows has a default playback device. Without one no app can play anything,
    /// so the system mix is empty and every capture is pure silence: the receiver connects
    /// and plays nothing. Seen on a laptop after an audio-driver update left its
    /// speakers "unplugged".
    /// </summary>
    public static bool HasPlaybackDevice(out string? name)
    {
        name = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            name = device.FriendlyName;
            return true;
        }
        catch (COMException ex) when ((uint)ex.HResult == ElementNotFound)
        {
            return false;
        }
        catch (Exception ex)
        {
            // Unknown state (audio service restarting, ...): don't claim silence on a guess.
            Log.Debug(Cat, $"could not query the default playback device: {ex.Message}");
            return true;
        }
    }

    private void RestoreLocked()
    {
        string? id = _mutedDeviceId;
        if (id is null) return;
        _mutedDeviceId = null;
        try
        {
            // The device we muted, even if the default output changed meanwhile.
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(id);
            device.AudioEndpointVolume.Mute = false;
            Log.Info(Cat, $"unmuted local output \"{device.FriendlyName}\"");
        }
        catch (Exception ex)
        {
            Log.Debug(Cat, $"could not restore the local output (device gone?): {ex.Message}");
        }
    }

    /// <summary>
    /// Creates an audio source for a streaming session. Prefers process-loopback capture
    /// (excludes WinPlay itself, survives the endpoint mute); falls back to endpoint
    /// loopback if process loopback can't start, disabling the local mute for this run.
    /// </summary>
    private volatile bool _lastCaptureHadNoDevice;

    /// <summary>True when the latest <see cref="CreateCaptureSource"/> found no playback device (it captures silence).</summary>
    public bool LastCaptureHadNoDevice
    {
        get => _lastCaptureHadNoDevice;
        private set => _lastCaptureHadNoDevice = value;
    }

    public IAudioSource CreateCaptureSource()
    {
        bool hasDevice = HasPlaybackDevice(out string? deviceName);
        LastCaptureHadNoDevice = !hasDevice;
        if (hasDevice)
            Log.Info(Cat, $"capturing the sound of \"{deviceName}\"");
        else
            Log.Warn(Cat, "Windows has no playback device (Settings > System > Sound > Output is empty or unplugged): "
                + "there is no sound to capture, so the receiver will be silent");

        bool tryProcess;
        lock (_lock) tryProcess = _processLoopbackSupported;
        if (tryProcess)
        {
            try
            {
                var source = new ProcessLoopbackAudioSource(_ownPid);
                Log.Info(Cat, "loopback mode: process loopback (system mix without this app; works while muted)");
                return source;
            }
            catch (Exception ex)
            {
                // Older Windows or blocked: stop muting and use endpoint loopback instead,
                // otherwise the capture would record the muted (silent) endpoint.
                Log.Warn(Cat, $"process loopback unavailable ({ex.Message}); falling back to endpoint loopback without local mute");
                lock (_lock)
                {
                    _processLoopbackSupported = false;
                    VolumeLink.Stop(); // endpoint loopback records the muted endpoint: no link
                    RestoreLocked();
                }
            }
        }
        Log.Info(Cat, "loopback mode: endpoint loopback (local speakers stay audible)");
        return new LoopbackAudioSource();
    }

    public void Dispose() => ExitStreaming();
}
