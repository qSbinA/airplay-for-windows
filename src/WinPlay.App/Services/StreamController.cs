// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using WinPlay.App.Settings;
using WinPlay.Capture;
using WinPlay.Core.Audio;
using WinPlay.Core.Diagnostics;
using WinPlay.Core.Discovery;
using WinPlay.Core.Hap;
using WinPlay.Core.Mirror;
using WinPlay.Core.Raop;

namespace WinPlay.App.Services;

/// <summary>Which stream of a destination an event is about.</summary>
public enum StreamKind { Audio, Mirror }

/// <summary>
/// The destination is mirroring, and a TV takes one sender session at a time: a separate
/// audio-only session would end the mirror. Its sound goes with the mirror instead.
/// </summary>
public sealed class MirrorOwnsDeviceException(string deviceName)
    : InvalidOperationException($"{deviceName} is mirroring; its sound goes with the mirror");

/// <summary>Raw counters of one mirroring destination (see <see cref="StreamController.GetMirrorStats"/>).</summary>
/// <param name="Ultra">True while the adaptive bitrate runs in the Ultra range.</param>
public sealed record MirrorStatsSnapshot(string Key, string DeviceName, DateTime StartedUtc,
    MirrorSendStats Send, MirrorCaptureStats Capture, bool Ultra = false);

/// <summary>
/// Owns the active streaming sessions — one coordinated <see cref="GroupSession"/> per
/// audio destination and one <see cref="MirrorSession"/> per mirroring destination.
///
/// Each destination is a self-contained lifecycle guarded by its own cancellation token:
/// starting connects and streams; a dropped connection reconnects with backoff; and
/// <see cref="StopAudioAsync"/> cancels that token so a stop is <em>authoritative</em> —
/// no in-flight reconnect can bring a torn-down destination back to life.
/// </summary>
public sealed class StreamController : IAsyncDisposable
{
    private const string AudioCat = "audio";
    private const string MirrorCat = "mirror";
    private const string PairingCat = "pairing";
    private const string BitrateCat = "bitrate";
    private static readonly TimeSpan BitrateTick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan PinEntryTimeout = TimeSpan.FromSeconds(120);

    private readonly ConcurrentDictionary<string, AudioDestination> _audio = new();
    private readonly ConcurrentDictionary<string, MirrorDestination> _mirrors = new();
    // Mirror starts still pairing/connecting, so a stop can cancel them. Guarded by _mirrorLock,
    // which also makes "check for a stop, then publish to _mirrors" atomic against StopMirrorAsync.
    private readonly Dictionary<string, PendingMirror> _mirrorStarts = new();
    private readonly object _mirrorLock = new();
    // Keys with a start in flight: only then are protocol stages worth sending to the UI.
    private readonly Dictionary<string, int> _starting = new();
    private IReadOnlyList<string>? _pairedIds; // cache: reading the store decrypts it
    private readonly CredentialStore _credentials = new();
    private readonly SystemAudioMover _mover = new();
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>Connection progress for a destination: (key, raw stage message). Raised on worker threads.</summary>
    public event Action<string, string>? SessionStage;

    /// <summary>
    /// A running stream ended on its own and was torn down: (key, which stream, error).
    /// Start failures are not reported here (the start call throws). Raised on worker threads.
    /// </summary>
    public event Action<string, StreamKind, Exception>? SessionFailed;

    public StreamController()
    {
        _mover.MuteLocalOutput = SettingsStore.Current.MuteThisPcWhileCasting;
        _mover.SetLinkVolume(SettingsStore.Current.LaptopVolumeControlsAirPlay, 0); // not streaming yet
        _mover.VolumeLink.LevelChanged += OnLaptopVolumeChanged;
        _mover.VolumeLink.MuteKeyPressed += OnLaptopMuteKey;
    }

    // ------------------------------------------------------------ laptop volume → AirPlay

    // Mute key while linked: the receivers go silent (the laptop is muted anyway).
    private volatile bool _receiversMuted;

    /// <summary>
    /// The laptop volume (keys, Windows slider) or a panel slider changed the AirPlay volume
    /// while linked: the new level, 0–100 % (0 also while muted by the mute key). Raised on
    /// worker threads.
    /// </summary>
    public event Action<double>? LinkedVolumeChanged;

    /// <summary>True while the laptop volume is the AirPlay volume (casting sound with the setting on).</summary>
    public bool IsVolumeLinked => _mover.VolumeLink.IsLinked;

    /// <summary>The shared AirPlay volume while linked, 0–100 %.</summary>
    public double LinkedVolumePercent => _receiversMuted ? 0 : Math.Max(0, _mover.VolumeLink.LevelPercent);

    private double LinkedDb => _receiversMuted ? AirPlayVolume.MuteDb : AirPlayVolume.PercentToDb(_mover.VolumeLink.LevelPercent);

    /// <summary>A panel slider moved while linked: the laptop volume and every receiver follow.</summary>
    public void SetLinkedVolume(double percent)
    {
        if (!IsVolumeLinked) return;
        _receiversMuted = false;
        _mover.VolumeLink.SetLevel(percent);
        QueueVolumePush(AirPlayVolume.PercentToDb(percent));
        LinkedVolumeChanged?.Invoke(percent);
    }

    private void OnLaptopVolumeChanged(double percent)
    {
        _receiversMuted = false; // like Windows: changing the volume unmutes
        if (Log.IsEnabled(LogLevel.Trace)) Log.Trace(AudioCat, $"laptop volume {percent:F0}% → AirPlay {AirPlayVolume.PercentToDb(percent):F1} dB");
        QueueVolumePush(AirPlayVolume.PercentToDb(percent));
        LinkedVolumeChanged?.Invoke(percent);
    }

    private void OnLaptopMuteKey()
    {
        _receiversMuted = !_receiversMuted;
        Log.Info(AudioCat, $"mute key: AirPlay {(_receiversMuted ? "muted" : "unmuted")}");
        QueueVolumePush(LinkedDb);
        LinkedVolumeChanged?.Invoke(LinkedVolumePercent);
    }

    // Volume keys repeat ~30 times a second; each SET_PARAMETER is a round trip. Coalesce:
    // one push in flight, and it always ends on the latest level.
    private long _pushVersion;
    private double _pushDb;
    private int _pushRunning;

    private void QueueVolumePush(double db)
    {
        Volatile.Write(ref _pushDb, db);
        Interlocked.Increment(ref _pushVersion);
        if (Interlocked.Exchange(ref _pushRunning, 1) == 0) _ = Task.Run(VolumePushLoopAsync);
    }

    private async Task VolumePushLoopAsync()
    {
        while (true)
        {
            long version = Interlocked.Read(ref _pushVersion);
            double db = Volatile.Read(ref _pushDb);
            await PushVolumeToAllAsync(db).ConfigureAwait(false);
            if (Interlocked.Read(ref _pushVersion) != version) continue;
            Volatile.Write(ref _pushRunning, 0);
            // A level that arrived between the check and the release still needs a push.
            if (Interlocked.Read(ref _pushVersion) == version || Interlocked.Exchange(ref _pushRunning, 1) != 0) return;
        }
    }

    // A mirror whose volume was never sent plays at the TV's own volume, which is unknown here:
    // count it as muted, so turning the link on can only make it quieter (the keys bring it up).
    private double QuietestPlayingPercent()
    {
        var levels = _audio.Values.Select(a => a.VolumeDb)
            .Concat(_mirrors.Values.Where(m => m.UsesCapturedAudio).Select(m => m.VolumeSent ? m.VolumeDb : AirPlayVolume.MuteDb));
        return levels.Any() ? AirPlayVolume.DbToPercent(levels.Min()) : SettingsStore.Current.DefaultVolumePercent;
    }

    // Per-request bound for volume pushes: one receiver that stops answering must not hold up
    // the others (volume keys still have to work on them).
    private static readonly TimeSpan VolumeRequestTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Every destination that plays this PC's sound: audio-only and mirrors with sound.</summary>
    private async Task PushVolumeToAllAsync(double db)
    {
        var pushes = new List<Task>();
        foreach (var dest in _audio.Values)
        {
            dest.VolumeDb = db;
            if (dest.Session is { } s)
                pushes.Add(PushOneAsync(dest.Entry.DisplayName, AudioCat, t => s.SetVolumeAsync(db, t)));
        }
        foreach (var m in _mirrors.Values)
        {
            if (!m.UsesCapturedAudio) continue;
            m.VolumeDb = db;
            m.VolumeSent = true;
            pushes.Add(PushOneAsync(m.Entry.DisplayName, MirrorCat, t => m.Session.SetVolumeAsync(db, t)));
        }
        await Task.WhenAll(pushes).ConfigureAwait(false);
    }

    private static async Task PushOneAsync(string name, string category, Func<CancellationToken, Task> send)
    {
        using var timeout = new CancellationTokenSource(VolumeRequestTimeout);
        try { await send(timeout.Token).ConfigureAwait(false); }
        catch (Exception ex) { Log.Debug(category, $"volume to {name} failed: {ex.Message}"); }
    }

    /// <summary>
    /// Prompts the user for the PIN a receiver is displaying (argument: receiver name).
    /// Return null to cancel. The token is cancelled when the pairing is abandoned (stop,
    /// timeout), so the prompt can close. When unset, PIN-protected receivers simply fail.
    /// </summary>
    public Func<string, CancellationToken, Task<string?>>? PinPrompt { get; set; }

    public bool IsAudioActive(string key) => _audio.ContainsKey(key);

    /// <summary>
    /// True when <paramref name="key"/> streams captured sound (audio-only, or a mirror with
    /// sound) but Windows had no playback device at the last capture start: it sends silence.
    /// </summary>
    public bool IsSendingSilence(string key) =>
        _mover.LastCaptureHadNoDevice
        && (_audio.ContainsKey(key) || (_mirrors.TryGetValue(key, out var m) && m.UsesCapturedAudio));
    public bool IsMirroring(string key) => _mirrors.ContainsKey(key);

    /// <summary>True while a mirror start to <paramref name="key"/> is still pairing or connecting.</summary>
    public bool IsMirrorStarting(string key) { lock (_mirrorLock) return _mirrorStarts.ContainsKey(key); }

    /// <summary>Every destination with a stream running or starting.</summary>
    public IReadOnlyList<string> ActiveKeys
    {
        get
        {
            var keys = new HashSet<string>(_audio.Keys);
            keys.UnionWith(_mirrors.Keys);
            lock (_mirrorLock) keys.UnionWith(_mirrorStarts.Keys);
            return [.. keys];
        }
    }
    public int ActiveCount => _audio.Count + _mirrors.Count;
    public int AudioCount => _audio.Count;
    public int MirrorCount => _mirrors.Count;

    /// <summary>Applies the settings that matter while running (the rest are read at each start).</summary>
    public void ApplySettings(AppSettings settings)
    {
        // Quality and Ultra apply to running mirrors at once (frame rate still needs a new cast).
        var mode = AppSettings.ModeFor(settings.MirrorQuality);
        foreach (var mirror in _mirrors.Values)
        {
            try { mirror.Bitrate.Replan(mode, settings.UltraEnabled); }
            catch (Exception ex) { Log.Warn(BitrateCat, $"could not re-plan the bitrate for {mirror.Bitrate.ReceiverName}", ex); }
        }
        _mover.MuteLocalOutput = settings.MuteThisPcWhileCasting;
        bool wasLinked = IsVolumeLinked;
        // Turned on mid-cast: start at the quietest level a receiver plays at now, so turning
        // the link on can never make anything louder.
        _mover.SetLinkVolume(settings.LaptopVolumeControlsAirPlay, QuietestPlayingPercent());
        if (!wasLinked && IsVolumeLinked)
        {
            // Turned on mid-cast: every receiver takes the linked level at once.
            _receiversMuted = false;
            QueueVolumePush(LinkedDb);
            LinkedVolumeChanged?.Invoke(LinkedVolumePercent);
        }
    }

    // ------------------------------------------------------------ paired devices

    /// <summary>
    /// Device ids that have stored pairing credentials. Cached: reading the store decrypts
    /// all of it, so it is re-read only after this app changed it or when <paramref name="reload"/>.
    /// </summary>
    public IReadOnlyList<string> ListPairedDevices(bool reload = false)
    {
        var cached = Volatile.Read(ref _pairedIds);
        if (cached is not null && !reload) return cached;
        try
        {
            var ids = _credentials.ListDeviceIds();
            Volatile.Write(ref _pairedIds, ids);
            return ids;
        }
        catch (Exception ex)
        {
            Log.Warn(PairingCat, "could not read the paired-device list", ex);
            return [];
        }
    }

    private void InvalidatePairedDevices() => Volatile.Write(ref _pairedIds, null);

    /// <summary>Forgets one device's pairing; the next connection asks for a PIN again.</summary>
    public void Forget(string deviceId)
    {
        try { _credentials.Remove(deviceId); } // CredentialStore logs it
        catch (Exception ex) { Log.Warn(PairingCat, $"could not forget {deviceId}", ex); }
        InvalidatePairedDevices();
    }

    /// <summary>Forgets every paired device.</summary>
    public void ForgetAll()
    {
        try { _credentials.Clear(); } // CredentialStore logs it
        catch (Exception ex) { Log.Warn(PairingCat, "could not forget paired devices", ex); }
        InvalidatePairedDevices();
    }

    // ------------------------------------------------------------ audio

    private sealed class AudioDestination(PickerEntry entry, double volumeDb, CancellationTokenSource cts)
    {
        public PickerEntry Entry { get; } = entry;
        public double VolumeDb { get; set; } = volumeDb;
        public CancellationTokenSource Cts { get; } = cts;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public GroupSession? Session { get; set; }
        public volatile bool Stopped;
    }

    public async Task StartAudioAsync(PickerEntry entry, double volumeDb, CancellationToken ct)
    {
        // One sender session per receiver: opening audio-only to a TV that mirrors ends the mirror.
        if (IsMirroring(entry.Key) || IsMirrorStarting(entry.Key))
        {
            Log.Info(AudioCat, $"not starting audio-only to {entry.DisplayName}: it is mirroring (sound goes with the mirror)");
            throw new MirrorOwnsDeviceException(entry.DisplayName);
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ct);
        var dest = new AudioDestination(entry, volumeDb, cts);
        if (!_audio.TryAdd(entry.Key, dest))
        {
            cts.Dispose();
            return; // already active
        }

        Log.Info(AudioCat, $"starting audio to {entry.DisplayName} ({entry.Members.Count} member{(entry.Members.Count == 1 ? "" : "s")}, {volumeDb:F1} dB)");
        BeginStarting(entry.Key);
        // The start holds the gate until the session is published (or abandoned), so a stop
        // that lands mid-connect waits for it and then disposes whatever it produced.
        await dest.Gate.WaitAsync().ConfigureAwait(false);
        bool gateHeld = true;
        try
        {
            if (dest.Stopped) throw new OperationCanceledException("stopped before connecting");
            var token = dest.Cts.Token;
            var members = ResolveMembers(entry);
            var session = await ConnectAudioAsync(entry, members, token).ConfigureAwait(false);
            if (dest.Stopped || token.IsCancellationRequested)
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw new OperationCanceledException(token);
            }
            dest.Session = session;
            session.Faulted += ex => OnAudioFaulted(dest, session, ex);

            // "Move" the audio like AirPlay on a Mac: capture the system mix and (optionally)
            // mute the local speakers so only the receiver plays. Restored on stop.
            EnterStreaming(AirPlayVolume.DbToPercent(volumeDb));
            // Linked: join at the shared laptop-volume level (a second device must not start louder).
            if (IsVolumeLinked) dest.VolumeDb = volumeDb = LinkedDb;
            await session.StartStreamingAsync(_mover.CreateCaptureSource(), volumeDb).ConfigureAwait(false);
            // Keys pressed while connecting: end on the latest shared level.
            if (IsVolumeLinked && LinkedDb != volumeDb) QueueVolumePush(LinkedDb);
            Log.Info(AudioCat, $"audio streaming to {entry.DisplayName}");
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException) Log.Info(AudioCat, $"audio to {entry.DisplayName} cancelled");
            else Log.Error(AudioCat, $"audio to {entry.DisplayName} failed", ex);
            dest.Gate.Release();
            gateHeld = false;
            // Tear down only this destination: after an off/on a newer start may own the key.
            if (_audio.TryRemove(new KeyValuePair<string, AudioDestination>(entry.Key, dest)))
                await TearDownAudioAsync(dest).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (gateHeld) dest.Gate.Release();
            EndStarting(entry.Key);
        }
    }

    private async Task<GroupSession> ConnectAudioAsync(PickerEntry entry,
        IReadOnlyList<GroupSession.Member> members, CancellationToken ct)
    {
        try
        {
            return await ConnectAsync(entry, members, ct).ConfigureAwait(false);
        }
        catch (AggregateException ex) when (
            PinPrompt is not null && ex.InnerExceptions.OfType<PairingRequiredException>().Any())
        {
            Log.Info(PairingCat, $"{entry.DisplayName} needs pairing before audio");
            await PairLeaderAsync(entry, ct).ConfigureAwait(false);
            return await ConnectAsync(entry, ResolveMembers(entry), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Handles a dropped connection: reconnect with backoff unless the destination was stopped.
    /// Ignored when <paramref name="failed"/> is no longer the live session (a stale fault from
    /// a session that was already replaced must not kill the healthy one).
    /// </summary>
    private void OnAudioFaulted(AudioDestination dest, GroupSession failed, Exception? cause)
    {
        if (dest.Stopped || dest.Cts.IsCancellationRequested || !ReferenceEquals(dest.Session, failed)) return;
        Log.Warn(AudioCat, $"connection to {dest.Entry.DisplayName} lost", cause);
        if (MirrorOwns(dest)) return;
        _ = Task.Run(async () =>
        {
            await dest.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (dest.Stopped || dest.Cts.IsCancellationRequested || !ReferenceEquals(dest.Session, failed)) return;
                dest.Session = null;
                await failed.DisposeAsync().ConfigureAwait(false);

                TimeSpan delay = TimeSpan.FromSeconds(2);
                int attempt = 0;
                while (!dest.Stopped && !dest.Cts.IsCancellationRequested)
                {
                    attempt++;
                    Stage(dest.Entry.Key, AudioCat, $"connection lost — reconnecting in {delay.TotalSeconds:F0}s");
                    try { await Task.Delay(delay, dest.Cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    // A mirror that started meanwhile now owns the receiver: reconnecting would end it.
                    if (MirrorOwns(dest)) return;

                    GroupSession? session = null;
                    try
                    {
                        var members = ResolveMembers(dest.Entry);
                        session = await ConnectAudioAsync(dest.Entry, members, dest.Cts.Token).ConfigureAwait(false);
                        if (dest.Stopped || dest.Cts.IsCancellationRequested)
                        {
                            await session.DisposeAsync().ConfigureAwait(false);
                            return;
                        }
                        var live = session;
                        dest.Session = live;
                        live.Faulted += ex => OnAudioFaulted(dest, live, ex);
                        await live.StartStreamingAsync(_mover.CreateCaptureSource(), dest.VolumeDb).ConfigureAwait(false);
                        Log.Info(AudioCat, $"reconnected to {dest.Entry.DisplayName} (attempt {attempt})");
                        SessionStage?.Invoke(dest.Entry.Key, "reconnected");
                        return;
                    }
                    catch (OperationCanceledException) { return; } // StopAudioAsync disposes dest.Session
                    catch (Exception ex)
                    {
                        // A session that connected but failed to start would otherwise leak its sockets.
                        if (session is not null && ReferenceEquals(dest.Session, session))
                        {
                            dest.Session = null;
                            try { await session.DisposeAsync().ConfigureAwait(false); }
                            catch (Exception disposeEx) { Log.Debug(AudioCat, $"closing the failed session: {disposeEx.Message}"); }
                        }
                        Log.Warn(AudioCat, $"reconnect to {dest.Entry.DisplayName} failed (attempt {attempt}): {ex.Message}");
                        SessionStage?.Invoke(dest.Entry.Key, $"reconnect failed: {ex.Message}");
                        delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
                    }
                }
            }
            finally { dest.Gate.Release(); }
        });
    }

    /// <summary>
    /// True when a mirror to the same receiver runs or is starting. The receiver dropped this
    /// audio-only session for it (a TV takes one sender), so audio must not reconnect: that
    /// would end the mirror in turn. Tears the audio destination down and tells the UI.
    /// </summary>
    private bool MirrorOwns(AudioDestination dest)
    {
        string key = dest.Entry.Key;
        if (!IsMirroring(key) && !IsMirrorStarting(key)) return false;
        Log.Info(AudioCat, $"audio-only to {dest.Entry.DisplayName} ended: mirroring owns it now (no reconnect)");
        if (_audio.TryRemove(new KeyValuePair<string, AudioDestination>(key, dest)))
        {
            _ = Task.Run(async () =>
            {
                await TearDownAudioAsync(dest).ConfigureAwait(false);
                SessionFailed?.Invoke(key, StreamKind.Audio, new MirrorOwnsDeviceException(dest.Entry.DisplayName));
            });
        }
        return true;
    }

    public async Task StopAudioAsync(string key)
    {
        if (_audio.TryRemove(key, out var dest)) await TearDownAudioAsync(dest).ConfigureAwait(false);
    }

    /// <summary>Stops one destination that was already removed from <see cref="_audio"/>.</summary>
    private async Task TearDownAudioAsync(AudioDestination dest, bool restoreSpeakers = true)
    {
        dest.Stopped = true;
        dest.Cts.Cancel();                                  // kills any in-flight reconnect
        await dest.Gate.WaitAsync().ConfigureAwait(false);  // wait out a reconnect mid-flight
        try
        {
            if (dest.Session is { } s) { dest.Session = null; await s.DisposeAsync().ConfigureAwait(false); }
        }
        catch (Exception ex) { Log.Warn(AudioCat, $"closing audio to {dest.Entry.DisplayName} failed", ex); }
        finally
        {
            dest.Gate.Release();
            dest.Cts.Dispose();
        }
        Log.Info(AudioCat, $"audio to {dest.Entry.DisplayName} stopped");
        if (restoreSpeakers) RestoreSpeakersIfIdle();
    }

    public async Task SetVolumeAsync(string key, double volumeDb)
    {
        if (_mirrors.TryGetValue(key, out var mirror) && mirror.UsesCapturedAudio)
        {
            mirror.VolumeDb = volumeDb;
            mirror.VolumeSent = true;
            try { await mirror.Session.SetVolumeAsync(volumeDb).ConfigureAwait(false); }
            catch (Exception ex) { Log.Warn(MirrorCat, $"setting volume on {mirror.Entry.DisplayName} failed", ex); }
            return;
        }
        if (_audio.TryGetValue(key, out var dest))
        {
            dest.VolumeDb = volumeDb;
            if (dest.Session is { } s)
            {
                try
                {
                    await s.SetVolumeAsync(volumeDb).ConfigureAwait(false);
                    Log.Trace(AudioCat, $"{dest.Entry.DisplayName} volume {volumeDb:F1} dB");
                }
                catch (Exception ex)
                {
                    // The stream may still be fine; a dead connection is handled by Faulted/reconnect.
                    Log.Warn(AudioCat, $"setting volume on {dest.Entry.DisplayName} failed", ex);
                }
            }
        }
    }

    /// <summary>Pushes now-playing metadata + optional artwork to every active audio destination.</summary>
    public async Task PushNowPlayingAsync(string? title, string? artist, string? album, byte[]? artwork, string? artworkType = null)
    {
        foreach (var dest in _audio.Values)
        {
            if (dest.Session is not { } s) continue;
            try
            {
                await s.SendMetadataAsync(title, artist, album).ConfigureAwait(false);
                if (artwork is { Length: > 0 })
                    await s.SendArtworkAsync(artwork, string.IsNullOrEmpty(artworkType) ? "image/jpeg" : artworkType).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Debug("nowplaying", $"metadata to {dest.Entry.DisplayName} failed: {ex.Message}"); }
        }
    }

    // ------------------------------------------------------------ screen mirroring

    private sealed record MirrorDestination(PickerEntry Entry, MirrorSession Session, ScreenMirrorSource Source,
        DateTime StartedUtc, bool UsesCapturedAudio, AdaptiveBitrate Bitrate)
    {
        /// <summary>Volume of the mirror's sound (AirPlay dB), when it carries sound.</summary>
        public double VolumeDb { get; set; }

        /// <summary>
        /// True once a volume was sent to the TV (slider or volume link). Until then the TV plays
        /// at its own volume and <see cref="VolumeDb"/> is only the row value, not what it plays at.
        /// </summary>
        public volatile bool VolumeSent;
    }

    /// <summary>True when the mirror to <paramref name="key"/> carries this PC's sound (it has a volume).</summary>
    public bool IsMirrorWithSound(string key) => _mirrors.TryGetValue(key, out var m) && m.UsesCapturedAudio;

    /// <summary>
    /// Adaptive bitrate state of one mirror. The plan is computed on the capture thread once the
    /// encode size is known (<see cref="ChooseStart"/>); for adaptive plans a 1 s loop then feeds
    /// the send counters to a <see cref="BitrateController"/> and applies its decisions. A quality
    /// or Ultra change mid-cast re-plans at once (<see cref="Replan"/>). The loop runs only while
    /// this mirror runs and its plan is adaptive: <see cref="Stop"/> cancels it.
    /// </summary>
    private sealed class AdaptiveBitrate(string receiverId, string receiverName, BitratePlanInput template)
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly object _gate = new(); // the 1 s loop, ChooseStart and Replan share the controller
        private BitratePlanInput _template = template; // guarded by _gate
        private BitratePlan? _plan;
        private BitrateController? _controller;
        private MirrorSession? _session; // guarded by _gate
        private ScreenMirrorSource? _source; // guarded by _gate
        private bool _loopRunning; // guarded by _gate
        private bool _applyOnRun; // guarded by _gate: a re-plan's decision came before the source
        private int _stopped;

        public string ReceiverId { get; } = receiverId;
        public string ReceiverName { get; } = receiverName;

        /// <summary>Effective mode right now (null until the plan exists).</summary>
        public BitrateMode? Mode => Volatile.Read(ref _controller)?.Mode ?? Volatile.Read(ref _plan)?.Mode;

        /// <summary>
        /// True while the bitrate runs in the Ultra range: Ultra mode, or above the 25 Mbps that
        /// Auto without Ultra can reach (Auto climbing with Ultra on, or Ultra handed over to Auto
        /// and climbed back up).
        /// </summary>
        public bool InUltraRange
        {
            get
            {
                var controller = Volatile.Read(ref _controller);
                if (controller is null) return false;
                return controller.Mode == BitrateMode.Ultra || controller.TargetMbps > BitratePlan.AutoMaxWithoutUltraMbps;
            }
        }

        /// <summary>Called once on the capture thread with the negotiated encode size; returns the start Mbps.</summary>
        public int ChooseStart(int encodeWidth, int encodeHeight)
        {
            lock (_gate)
            {
                _template = _template with { EncodeWidth = encodeWidth, EncodeHeight = encodeHeight };
                var plan = BitratePlan.Compute(_template);
                Log.Info(BitrateCat, $"{ReceiverName}: {plan.Summary}");
                if (plan.Adaptive) Volatile.Write(ref _controller, new BitrateController(plan, _template.Fps, _clock.Elapsed));
                Volatile.Write(ref _plan, plan);
                return plan.StartMbps;
            }
        }

        /// <summary>
        /// The quality or the Ultra setting changed mid-cast: re-plans from the same receiver, link
        /// and encode size (the saved last good rate is not used again) and applies the result now.
        /// Before the plan exists it only updates the settings that <see cref="ChooseStart"/> will use.
        /// </summary>
        public void Replan(BitrateMode mode, bool ultraEnabled)
        {
            if (Volatile.Read(ref _stopped) != 0) return;
            lock (_gate)
            {
                if (_template.Mode == mode && _template.UltraEnabled == ultraEnabled) return;
                _template = _template with { Mode = mode, UltraEnabled = ultraEnabled };
                var old = Volatile.Read(ref _plan);
                if (old is null) return; // capture not started yet: ChooseStart reads the new settings
                var plan = BitratePlan.Compute(_template with { LastGoodMbps = null });
                Log.Info(BitrateCat, $"{ReceiverName}: {plan.Summary} (changed during the cast)");
                var now = _clock.Elapsed;
                var controller = Volatile.Read(ref _controller);
                if (controller is null)
                {
                    // The old plan was a fixed preset: no controller yet. Start one from it so the
                    // re-plan below reports the change against the rate the encoder runs at.
                    controller = new BitrateController(old, _template.Fps, now);
                    Volatile.Write(ref _controller, controller);
                }
                // While the plan was fixed the loop did not run, so the controller's counters are
                // stale: take the session's totals as the baseline, so congestion from before this
                // change is not taken as new trouble (it would end the new probe at once).
                if (!controller.Adaptive && _session is { } session)
                {
                    var stats = session.SendStats;
                    controller.SyncCounters(stats.CongestionEvents, stats.FramesDropped);
                }
                var decision = controller.Replan(plan, now);
                Volatile.Write(ref _plan, plan);
                if (decision is { } d)
                {
                    if (_source is { } source)
                    {
                        source.SetTargetBitrate(d.TargetMbps);
                        source.SetFrameRate(d.Fps);
                    }
                    else _applyOnRun = true; // between ChooseStart and Run: Run applies it
                }
                if (plan.Adaptive) StartLoopLocked();
            }
        }

        /// <summary>Starts the once-a-second loop. Exits by itself while the plan is fixed (non-adaptive).</summary>
        public void Run(MirrorSession session, ScreenMirrorSource source)
        {
            lock (_gate)
            {
                _session = session;
                _source = source;
                if (_applyOnRun && Volatile.Read(ref _controller) is { } controller)
                {
                    // A re-plan between ChooseStart and now could not reach the encoder: apply it once.
                    _applyOnRun = false;
                    source.SetTargetBitrate(controller.TargetMbps);
                    source.SetFrameRate(controller.Fps);
                }
                StartLoopLocked();
            }
        }

        private void StartLoopLocked()
        {
            if (_loopRunning || _session is not { } session || _source is not { } source || _cts.IsCancellationRequested) return;
            _loopRunning = true;
            var token = _cts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(BitrateTick);
                    while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                    {
                        lock (_gate)
                        {
                            var controller = Volatile.Read(ref _controller);
                            var plan = Volatile.Read(ref _plan);
                            if (controller is null || !controller.Adaptive)
                            {
                                // Fixed preset: nothing changes until a re-plan, which restarts the loop.
                                if (plan is { Adaptive: false }) { _loopRunning = false; return; }
                                continue; // the capture thread has not negotiated the size yet
                            }
                            var stats = session.SendStats;
                            double targetBps = Math.Max(1, controller.TargetMbps) * 1e6;
                            double backlogMs = stats.QueuedBytes * 8 / targetBps * 1000;
                            var decision = controller.Update(new BitrateSample(_clock.Elapsed, stats.CongestionEvents,
                                stats.FramesDropped, backlogMs));
                            if (decision is not { } d) continue; // the controller logs each change itself
                            source.SetTargetBitrate(d.TargetMbps);
                            source.SetFrameRate(d.Fps);
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { } // mirror torn down mid-tick
                catch (Exception ex) { Log.Warn(BitrateCat, $"adaptive bitrate for {ReceiverName} stopped", ex); }
                lock (_gate) _loopRunning = false;
            });
        }

        /// <summary>Cancels the loop (idempotent) and saves this session's last good bitrate for the receiver.</summary>
        public void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
            _cts.Cancel(); // not disposed: a Run that races this stop must still see a cancelled token
            var controller = Volatile.Read(ref _controller);
            if (controller is null || string.IsNullOrEmpty(ReceiverId)) return;
            int? saved = SettingsStore.Current.LastGoodMbps.TryGetValue(ReceiverId, out int stored) ? stored : null;
            // A session held at its own maximum (Auto with Ultra off) never lowers a higher value learned under Ultra.
            if (BitrateController.LastGoodToSave(saved, controller.LastGoodMbps, controller.MaxMbps) is not int good) return;
            try
            {
                // Silent: no Changed event, so saving this never re-applies settings to running streams.
                SettingsStore.UpdateSilently(s =>
                {
                    if (!s.LastGoodMbps.ContainsKey(ReceiverId) && s.LastGoodMbps.Count >= AppSettings.MaxLastGoodEntries)
                        s.LastGoodMbps.Remove(s.LastGoodMbps.Keys.First());
                    s.LastGoodMbps[ReceiverId] = good;
                });
                Log.Info(BitrateCat, $"{ReceiverName}: last good bitrate {good} Mbps saved");
            }
            catch (Exception ex) { Log.Warn(BitrateCat, "could not save the last good bitrate", ex); }
        }
    }

    private sealed class PendingMirror(CancellationTokenSource cts)
    {
        public CancellationTokenSource Cts { get; } = cts;
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool StopRequested; // guarded by _mirrorLock
    }

    /// <summary>Starts mirroring the desktop to an AirPlay screen receiver (pairs first if needed).</summary>
    /// <param name="volumeDb">Starting volume of the mirror's sound (the row slider); the shared level wins while linked.</param>
    public async Task StartMirrorAsync(PickerEntry entry, CancellationToken ct, double volumeDb = -22.5)
    {
        string key = entry.Key;
        PendingMirror pending;
        while (true)
        {
            Task previous;
            lock (_mirrorLock)
            {
                if (_mirrors.ContainsKey(key)) return;
                if (!_mirrorStarts.TryGetValue(key, out var other))
                {
                    pending = new PendingMirror(CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token));
                    _mirrorStarts[key] = pending;
                    break;
                }
                previous = other.Done.Task;
            }
            // An earlier start (usually one the user just cancelled) is still unwinding.
            await previous.ConfigureAwait(false);
        }

        var leader = entry.Leader;
        BeginStarting(key);
        try
        {
            // A TV takes one sender session: an audio-only session to it would be dropped the
            // moment the mirror connects (and used to reconnect and end the mirror). Close it
            // first, at the click (the panel clears the audio pill then), and keep the PC muted
            // through the connect; the mirror carries the sound instead.
            if (_audio.TryRemove(key, out var audioOnly))
            {
                Log.Info(MirrorCat, $"stopping audio-only to {leader.Name}: the mirror will carry its sound");
                await TearDownAudioAsync(audioOnly, restoreSpeakers: false).ConfigureAwait(false);
            }

            var token = pending.Cts.Token;
            // The AirPlay screen feature bit is the receiver's advertised capability.
            // Do not hard-code Apple TV models here: compatible Macs and third-party TVs
            // can advertise screen mirroring too. HomePods remain excluded by discovery.
            if (!leader.IsMirroringCandidate)
                throw new InvalidOperationException($"{leader.Name} does not advertise AirPlay screen mirroring support");
            var address = leader.Addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? throw new InvalidOperationException($"{leader.Name} has no IPv4 address yet");

            var settings = SettingsStore.Current;
            int bitrate = AppSettings.BitrateFor(settings.MirrorQuality);
            Log.Info(MirrorCat, $"starting mirroring to {leader.Name} ({address}) at {settings.MirrorFps} fps, quality {settings.MirrorQuality}"
                + $" ({(bitrate > 0 ? $"{bitrate} Mbps" : "adaptive bitrate")}), sound {(settings.MirrorIncludesAudio ? "on" : "off")}");
            // Read the link once, off the UI thread, while pairing and the handshake run.
            var linkProbe = Task.Run(() => NetworkProbe.Probe(address));

            var credentials = _credentials.Load(leader.DeviceId);
            if (credentials is null)
            {
                if (PinPrompt is null) throw new PairingRequiredException(leader.Name);
                Log.Info(PairingCat, $"{leader.Name} is not paired yet");
                await PairLeaderAsync(entry, token).ConfigureAwait(false);
                credentials = _credentials.Load(leader.DeviceId)
                    ?? throw new InvalidOperationException("pairing did not produce credentials");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(ConnectTimeout);
            var session = await MirrorSession.ConnectAsync(address, leader.AirPlayPort ?? 7000, credentials,
                stage => Stage(key, MirrorCat, stage), timeout.Token).ConfigureAwait(false);

            // Mirror carries audio in the same session (the receiver syncs A/V itself). Feed
            // system audio unless the user turned mirror sound off. (Audio-only to this
            // destination was stopped above, and StartAudioAsync refuses while mirroring.)
            bool withAudio = settings.MirrorIncludesAudio && session.HasAudio;
            LinkInfo link = await linkProbe.ConfigureAwait(false); // never throws
            var receiver = ReceiverProfile.Recognize(session.ReceiverModel, session.ReceiverDisplayWidth, session.ReceiverDisplayHeight);
            int? lastGood = settings.LastGoodMbps.TryGetValue(leader.DeviceId, out int g) ? g : null;
            var adaptive = new AdaptiveBitrate(leader.DeviceId, leader.Name, new BitratePlanInput(0, 0, settings.MirrorFps,
                AppSettings.ModeFor(settings.MirrorQuality), settings.UltraEnabled, receiver, link, lastGood));
            var source = new ScreenMirrorSource(settings.MirrorFps, bitrate, adaptive.ChooseStart,
                hdrMatch: settings.HdrMatch, displayId: settings.MirrorDisplayId); // logs its own diagnostics
            var dest = new MirrorDestination(entry, session, source, DateTime.UtcNow, withAudio, adaptive);

            bool published;
            lock (_mirrorLock)
                published = !pending.StopRequested && !token.IsCancellationRequested && _mirrors.TryAdd(key, dest);
            if (!published)
            {
                adaptive.Stop();
                await session.DisposeAsync().ConfigureAwait(false);
                await source.DisposeAsync().ConfigureAwait(false);
                throw new OperationCanceledException("mirroring was stopped while connecting", token);
            }
            // Published: from here ApplySettings reaches this mirror. Catch a quality or Ultra
            // change made while it connected (a no-op when nothing changed).
            var current = SettingsStore.Current;
            adaptive.Replan(AppSettings.ModeFor(current.MirrorQuality), current.UltraEnabled);

            IAudioSource? mirrorAudio = null;
            if (withAudio)
            {
                _mover.MuteLocalOutput = settings.MuteThisPcWhileCasting;
                EnterStreaming(AirPlayVolume.DbToPercent(volumeDb));
                if (IsVolumeLinked) volumeDb = LinkedDb; // join the shared laptop-volume level
                dest.VolumeDb = volumeDb;
                mirrorAudio = _mover.CreateCaptureSource();
            }
            session.Ended += ex => OnMirrorEnded(key, dest, ex);
            try
            {
                await session.StartStreamingAsync(source, mirrorAudio).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (RemoveMirror(key, dest)) await TearDownMirrorAsync(dest).ConfigureAwait(false);
                throw;
            }
            // Linked: the TV takes the shared laptop-volume level (the starting volume, or what the
            // keys set since). Not linked: the TV keeps its own volume until the slider moves, as
            // before; a mirror start never changes the TV volume on its own.
            if (mirrorAudio is not null && IsVolumeLinked) QueueVolumePush(LinkedDb);
            if (mirrorAudio is null) RestoreSpeakersIfIdle(); // muted for an audio-only stream closed above
            if (IsMirroring(key)) adaptive.Run(session, source); // not if it already ended meanwhile
            Log.Info(MirrorCat, $"mirroring to {leader.Name} (sound {(mirrorAudio is not null ? "on" : "off")})");
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException) Log.Info(MirrorCat, $"mirroring to {leader.Name} cancelled");
            else Log.Error(MirrorCat, $"mirroring to {leader.Name} failed", ex);
            RestoreSpeakersIfIdle(); // audio-only may have been closed for this start
            throw;
        }
        finally
        {
            lock (_mirrorLock)
            {
                if (_mirrorStarts.TryGetValue(key, out var p) && ReferenceEquals(p, pending)) _mirrorStarts.Remove(key);
                pending.Cts.Dispose();
            }
            pending.Done.TrySetResult();
            EndStarting(key);
        }
    }

    /// <summary>Stops mirroring to <paramref name="key"/>, or cancels a start that is still connecting.</summary>
    public async Task StopMirrorAsync(string key)
    {
        CancellationTokenSource? cancel = null;
        MirrorDestination? m;
        lock (_mirrorLock)
        {
            if (_mirrorStarts.TryGetValue(key, out var pending))
            {
                pending.StopRequested = true; // seen by the start before it publishes
                cancel = pending.Cts;
            }
            _mirrors.TryRemove(key, out m);
        }
        if (cancel is not null)
        {
            Log.Info(MirrorCat, "cancelling a mirroring start that is still connecting");
            try { cancel.Cancel(); } catch (ObjectDisposedException) { /* the start just finished */ }
        }
        if (m is not null) await TearDownMirrorAsync(m).ConfigureAwait(false);
        RestoreSpeakersIfIdle();
    }

    private bool RemoveMirror(string key, MirrorDestination dest)
    {
        lock (_mirrorLock) return _mirrors.TryRemove(new KeyValuePair<string, MirrorDestination>(key, dest));
    }

    private async Task TearDownMirrorAsync(MirrorDestination m)
    {
        m.Bitrate.Stop(); // first: the loop must not touch a closing session
        try
        {
            await m.Session.DisposeAsync().ConfigureAwait(false);
            await m.Source.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) { Log.Warn(MirrorCat, $"closing mirroring to {m.Entry.DisplayName} failed", ex); }
        var uptime = DateTime.UtcNow - m.StartedUtc;
        Log.Info(MirrorCat, $"mirroring to {m.Entry.DisplayName} stopped after {uptime:hh\\:mm\\:ss}");
        RestoreSpeakersIfIdle();
    }

    /// <summary>The receiver dropped the session (left mirroring, powered off, Wi-Fi loss): clean up and tell the UI.</summary>
    private void OnMirrorEnded(string key, MirrorDestination dest, Exception? cause)
    {
        _ = Task.Run(async () =>
        {
            if (!RemoveMirror(key, dest)) return; // already stopped by the user
            Log.Warn(MirrorCat, $"mirroring to {dest.Entry.DisplayName} ended by the receiver", cause);
            await TearDownMirrorAsync(dest).ConfigureAwait(false);
            SessionFailed?.Invoke(key, StreamKind.Mirror,
                cause ?? new IOException($"{dest.Entry.DisplayName} ended mirroring"));
        });
    }

    /// <summary>Live counters of every mirroring destination. Cheap (Interlocked reads); call from any thread.</summary>
    public IReadOnlyList<MirrorStatsSnapshot> GetMirrorStats()
    {
        if (_mirrors.IsEmpty) return [];
        var list = new List<MirrorStatsSnapshot>(_mirrors.Count);
        foreach (var (key, m) in _mirrors)
        {
            try
            {
                list.Add(new MirrorStatsSnapshot(key, m.Entry.DisplayName, m.StartedUtc, m.Session.SendStats, m.Source.CaptureStats,
                    m.Bitrate.InUltraRange));
            }
            catch (ObjectDisposedException) { /* stopping right now */ }
        }
        return list;
    }

    // ------------------------------------------------------------ shared helpers

    private void RestoreSpeakersIfIdle()
    {
        // Restore the local speakers once nothing plays the captured sound: audio streams,
        // plus mirrors that carry sound (a silent mirror must not keep the PC muted).
        if (_audio.IsEmpty && !_mirrors.Values.Any(m => m.UsesCapturedAudio))
        {
            _mover.ExitStreaming();
            _receiversMuted = false; // a mute-key mute ends with the cast
        }
    }

    /// <summary>Starts (or joins) streaming; a link that starts fresh begins unmuted.</summary>
    private void EnterStreaming(double startPercent)
    {
        bool wasLinked = IsVolumeLinked;
        _mover.EnterStreaming(startPercent);
        if (!wasLinked && IsVolumeLinked) _receiversMuted = false;
    }

    /// <summary>
    /// Unmutes this PC's speakers at once, without waiting for sessions to close (quit and
    /// sign-out, where teardown against an unreachable receiver may not finish in time).
    /// </summary>
    public void RestoreSpeakers()
    {
        try { _mover.ExitStreaming(); _receiversMuted = false; }
        catch (Exception ex) { Log.Warn(AudioCat, "could not restore the speakers", ex); }
    }

    private void BeginStarting(string key)
    {
        lock (_starting) _starting[key] = _starting.GetValueOrDefault(key) + 1;
    }

    private void EndStarting(string key)
    {
        lock (_starting)
        {
            int n = _starting.GetValueOrDefault(key) - 1;
            if (n > 0) _starting[key] = n;
            else _starting.Remove(key);
        }
    }

    /// <summary>
    /// Relays a protocol stage to the row while it is connecting (or reconnecting): once a
    /// stream runs, routine progress is log-only and must not wake the UI thread.
    /// Core logs the important stages itself; the rest go to Trace.
    /// </summary>
    private void Stage(string key, string category, string stage)
    {
        if (Log.IsEnabled(LogLevel.Trace)) Log.Trace(category, stage);
        bool starting;
        lock (_starting) starting = _starting.ContainsKey(key);
        if (starting || stage.Contains("reconnect", StringComparison.OrdinalIgnoreCase))
            SessionStage?.Invoke(key, stage);
    }

    private IReadOnlyList<GroupSession.Member> ResolveMembers(PickerEntry entry)
    {
        var members = GroupSession.MembersOf(entry, _credentials);
        if (members.Count == 0)
            throw new InvalidOperationException($"{entry.DisplayName} has no member with an IPv4 address yet");
        return members;
    }

    private async Task<GroupSession> ConnectAsync(PickerEntry entry,
        IReadOnlyList<GroupSession.Member> members, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        return await GroupSession.ConnectAsync(members,
            (memberName, stage) => Stage(entry.Key, AudioCat, members.Count > 1 ? $"{memberName}: {stage}" : stage),
            timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Runs the on-screen-PIN pairing flow against the entry's leader and stores the result.</summary>
    private async Task PairLeaderAsync(PickerEntry entry, CancellationToken ct)
    {
        var leader = entry.Leader;
        var address = leader.Addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? throw new InvalidOperationException($"{leader.Name} has no IPv4 address");

        Log.Info(PairingCat, $"pairing with {leader.Name} ({address}); waiting for the PIN");
        SessionStage?.Invoke(entry.Key, $"{leader.Name} is showing a PIN — waiting for input");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PinEntryTimeout);

        try
        {
            using var pairing = await ReceiverPairing.BeginAsync(address, leader.AirPlayPort ?? 7000, timeout.Token)
                .ConfigureAwait(false);
            string? pin = await PinPrompt!(leader.Name, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(pin))
                throw new OperationCanceledException("pairing cancelled — no PIN entered");

            var credentials = await pairing.FinishAsync(pin.Trim(), timeout.Token).ConfigureAwait(false);
            _credentials.Save(leader.DeviceId, credentials);
            InvalidatePairedDevices();
            Log.Info(PairingCat, $"paired with {leader.Name}; credentials stored");
            SessionStage?.Invoke(entry.Key, $"paired with {leader.Name} — credentials stored");
        }
        catch (OperationCanceledException)
        {
            Log.Info(PairingCat, $"pairing with {leader.Name} cancelled or timed out");
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(PairingCat, $"pairing with {leader.Name} failed", ex);
            throw;
        }
    }

    /// <summary>Stops every running or starting stream.</summary>
    public async Task StopAllAsync()
    {
        foreach (string key in ActiveKeys)
        {
            await StopAudioAsync(key).ConfigureAwait(false);
            await StopMirrorAsync(key).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        // Speakers first: the teardowns below can take seconds against an unreachable receiver.
        RestoreSpeakers();
        foreach (string key in _audio.Keys.ToArray())
            await StopAudioAsync(key).ConfigureAwait(false);
        foreach (string key in _mirrors.Keys.ToArray())
            await StopMirrorAsync(key).ConfigureAwait(false);
        _mover.Dispose();
        _lifetime.Dispose();
    }
}
