// SPDX-License-Identifier: GPL-3.0-or-later
using NAudio.CoreAudioApi;
using WinPlay.Core.Diagnostics;

namespace WinPlay.Core.Audio;

/// <summary>
/// Turns this PC's volume into the AirPlay volume knob, the way a Mac does while it plays to
/// AirPlay. While linked, the local speakers stay muted (no double sound) and the Windows
/// volume level (volume keys, the taskbar / Quick Settings slider, the Windows popup) is
/// reported as the AirPlay volume. The capture is not affected by either: process loopback
/// taps the mix before the endpoint volume and mute (measured 2026-12-20: the same peak at
/// 30 %, 6 % and muted).
///
/// Windows unmutes the endpoint on a volume key press (it raises the level first, still
/// muted, then unmutes, measured), so every unmute that is not ours is put back at once. A
/// lone unmute without a level change is the mute key: it is reported as
/// <see cref="MuteKeyPressed"/> so the receiver can be muted instead.
///
/// Subscribed only while linked (casting); nothing runs when idle. <see cref="Stop"/>
/// restores the exact volume level and mute state the PC had before.
/// </summary>
public sealed class SystemVolumeLink : IDisposable
{
    private const string Cat = "audio";
    // Context tag on our own changes, so their notifications are not taken for the user's.
    private static readonly Guid OwnContext = new("6F3C1E52-9A4B-4D8E-B7A1-2C5D0E9F4A31");
    // A volume key's unmute follows its level change within a few ms (measured); a mute key
    // press is a lone unmute. Anything this close after a level change is the volume key.
    private const long VolumeKeyUnmuteWindowMs = 400;

    private readonly object _lock = new();
    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _device;
    private AudioEndpointVolume? _volume;
    private float _originalLevel;
    private bool _originalMute;
    private float _lastLevel;
    private long _lastLevelChangeTicks;
    private long _lastMuteKeyTicks;
    private const long MuteKeyDebounceMs = 500;
    private string? _deviceName;

    /// <summary>The user changed the Windows volume: the new level, 0–100 %. Raised on a COM thread.</summary>
    public event Action<double>? LevelChanged;

    /// <summary>The user pressed the mute key (Windows tried to unmute). Raised on a COM thread.</summary>
    public event Action? MuteKeyPressed;

    public bool IsLinked { get { lock (_lock) return _volume is not null; } }

    /// <summary>The Windows volume level now, 0–100 % (-1 when not linked).</summary>
    public double LevelPercent { get { lock (_lock) return _volume is null ? -1 : _lastLevel * 100.0; } }

    /// <summary>
    /// Links the default playback device: remembers its level and mute, sets the level to
    /// <paramref name="startPercent"/> (the AirPlay starting volume, so the receiver never
    /// starts at whatever the PC happened to be at) and mutes it. False when there is no
    /// playback device. Idempotent.
    /// </summary>
    /// <param name="originalMuteOverride">
    /// The mute state to restore at <see cref="Stop"/> when the endpoint is already muted by
    /// someone acting for the user (the old "mute this PC" handing over); null = read it.
    /// </param>
    public bool Start(double startPercent, bool? originalMuteOverride = null)
    {
        lock (_lock)
        {
            if (_volume is not null) return true;
            try
            {
                _enumerator = new MMDeviceEnumerator();
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _volume = _device.AudioEndpointVolume;
                _volume.NotificationGuid = OwnContext;
                _deviceName = _device.FriendlyName;
                _originalLevel = _volume.MasterVolumeLevelScalar;
                _originalMute = originalMuteOverride ?? _volume.Mute;
                _volume.MasterVolumeLevelScalar = (float)Math.Clamp(startPercent / 100.0, 0, 1);
                _volume.Mute = true;
                _lastLevel = _volume.MasterVolumeLevelScalar; // what the endpoint applied (it may step)
                _volume.OnVolumeNotification += OnNotification;
                Log.Info(Cat, $"laptop volume controls AirPlay: \"{_deviceName}\" muted, level {startPercent:F0}% "
                    + $"(was {_originalLevel * 100:F0}%{(_originalMute ? ", muted" : "")})");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn(Cat, $"could not link the laptop volume: {ex.Message}");
                // Put back whatever was already changed before giving up.
                try { if (_volume is not null) { _volume.MasterVolumeLevelScalar = _originalLevel; _volume.Mute = _originalMute; } }
                catch { /* device gone */ }
                var (v, d, e) = DetachLocked();
                DisposeAll(v, d, e);
                return false;
            }
        }
    }

    /// <summary>Sets the Windows level from the app (panel slider), without a <see cref="LevelChanged"/> echo.</summary>
    public void SetLevel(double percent)
    {
        lock (_lock)
        {
            if (_volume is null) return;
            try
            {
                _volume.MasterVolumeLevelScalar = (float)Math.Clamp(percent / 100.0, 0, 1);
                _lastLevel = _volume.MasterVolumeLevelScalar; // what the endpoint applied
            }
            catch (Exception ex) { Log.Debug(Cat, $"setting the laptop volume failed: {ex.Message}"); }
        }
    }

    /// <summary>
    /// Unlinks and puts back the level and mute state the PC had before <see cref="Start"/>
    /// (on the device that was linked, even if the default output changed meanwhile).
    /// </summary>
    public void Stop() => StopCore(keepMuted: false);

    /// <summary>
    /// Like <see cref="Stop"/>, but puts back only the level and leaves the device muted, so the
    /// speakers never play between unlinking and the caller muting them the old way. Returns the
    /// device id when it was audible before <see cref="Start"/> (the caller now owns that mute and
    /// unmutes exactly that device later); null when it was muted already or nothing was linked.
    /// </summary>
    public string? StopKeepMuted() => StopCore(keepMuted: true);

    private string? StopCore(bool keepMuted)
    {
        AudioEndpointVolume? v; MMDevice? d; MMDeviceEnumerator? e;
        string? leftMuted = null;
        lock (_lock)
        {
            if (_volume is null) return null;
            try
            {
                _volume.OnVolumeNotification -= OnNotification;
                _volume.MasterVolumeLevelScalar = _originalLevel;
                if (keepMuted)
                {
                    if (!_volume.Mute) _volume.Mute = true;
                    if (!_originalMute) leftMuted = _device?.ID;
                }
                else _volume.Mute = _originalMute;
                Log.Info(Cat, $"laptop volume released: \"{_deviceName}\" back to {_originalLevel * 100:F0}%"
                    + (keepMuted ? ", still muted while casting" : _originalMute ? ", muted" : ""));
            }
            catch (Exception ex)
            {
                Log.Warn(Cat, $"could not restore the laptop volume of \"{_deviceName}\" (device gone?): {ex.Message}. "
                    + "If the speakers stay muted, unmute them in Quick Settings.");
            }
            (v, d, e) = DetachLocked();
        }
        // Outside the lock: disposing unregisters the callback, and Core Audio waits for a
        // callback in flight, which may itself be waiting for this lock (deadlock otherwise).
        DisposeAll(v, d, e);
        return leftMuted;
    }

    private (AudioEndpointVolume?, MMDevice?, MMDeviceEnumerator?) DetachLocked()
    {
        var detached = (_volume, _device, _enumerator);
        _volume = null;
        _device = null;
        _enumerator = null;
        return detached;
    }

    private static void DisposeAll(AudioEndpointVolume? v, MMDevice? d, MMDeviceEnumerator? e)
    {
        try { v?.Dispose(); } catch { /* best effort */ }
        try { d?.Dispose(); } catch { /* best effort */ }
        try { e?.Dispose(); } catch { /* best effort */ }
    }

    // COM notification thread: keep it short and never call back into the endpoint here.
    private void OnNotification(AudioVolumeNotificationData data)
    {
        if (data.Guid == OwnContext) return;
        bool levelChanged, unmuted, muteKey = false;
        lock (_lock)
        {
            if (_volume is null) return;
            levelChanged = Math.Abs(data.MasterVolume - _lastLevel) > 0.001f;
            unmuted = !data.Muted;
            long now = Environment.TickCount64;
            if (levelChanged)
            {
                _lastLevel = data.MasterVolume;
                _lastLevelChangeTicks = now;
            }
            else if (unmuted && now - _lastLevelChangeTicks > VolumeKeyUnmuteWindowMs
                     // At 0 % / 100 % a volume key only unmutes: that is not the mute key.
                     && _lastLevel > 0.001f && _lastLevel < 0.999f
                     // A held mute key repeats: one toggle per press, not per repeat.
                     && now - _lastMuteKeyTicks > MuteKeyDebounceMs)
            {
                muteKey = true;
                _lastMuteKeyTicks = now;
            }
        }
        // Put the mute back off this thread (Core Audio callbacks must not re-enter the endpoint).
        if (unmuted) ThreadPool.UnsafeQueueUserWorkItem(_ => Remute(), null);
        if (levelChanged) LevelChanged?.Invoke(data.MasterVolume * 100.0);
        else if (muteKey) MuteKeyPressed?.Invoke();
    }

    private void Remute()
    {
        lock (_lock)
        {
            if (_volume is null) return;
            try { if (!_volume.Mute) _volume.Mute = true; }
            catch (Exception ex) { Log.Debug(Cat, $"re-muting the laptop failed: {ex.Message}"); }
        }
    }

    public void Dispose() => Stop();
}
