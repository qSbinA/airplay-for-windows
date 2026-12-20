// SPDX-License-Identifier: GPL-3.0-or-later
using Windows.Media.Control;
using WinPlay.Core.Diagnostics;

namespace WinPlay.App.Services;

/// <summary>
/// Reads the system's "now playing" media (whatever app is playing — Spotify, a browser, a
/// music player) through the Windows media transport controls and pushes title / artist /
/// album and cover art to the active AirPlay audio sessions. Event-driven (no polling) and
/// started only while something streams with "Show what's playing" on.
/// </summary>
public sealed class NowPlayingService : IAsyncDisposable
{
    private const string Cat = "nowplaying";

    private readonly StreamController _streams;
    private readonly SemaphoreSlim _pushGate = new(1, 1);
    private readonly object _lock = new();
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private string _lastSignature = "";
    private int _generation;
    private bool _running;

    public NowPlayingService(StreamController streams) => _streams = streams;

    public bool IsRunning { get { lock (_lock) return _running; } }

    public void Start()
    {
        int generation;
        lock (_lock)
        {
            if (_running) return;
            _running = true;
            generation = ++_generation;
        }
        _ = StartCoreAsync(generation);
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!_running) return;
            _running = false;
            _generation++;
            UnhookLocked();
            _lastSignature = "";
        }
        Log.Info(Cat, "stopped");
    }

    /// <summary>Sends the current track again (a new destination joined).</summary>
    public void Resend()
    {
        lock (_lock)
        {
            if (!_running) return;
            _lastSignature = "";
        }
        _ = PushAsync();
    }

    private async Task StartCoreAsync(int generation)
    {
        try
        {
            var manager = _manager ?? await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            lock (_lock)
            {
                _manager = manager;
                if (!_running || generation != _generation) return;
                manager.CurrentSessionChanged += OnCurrentSessionChanged;
                HookLocked(manager.GetCurrentSession());
            }
            Log.Info(Cat, "started");
            await PushAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warn(Cat, "media transport controls unavailable; now playing is off", ex);
            lock (_lock) _running = false;
        }
    }

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        lock (_lock)
        {
            if (!_running) return;
            HookLocked(sender.GetCurrentSession());
        }
        _ = PushAsync();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) =>
        _ = PushAsync();

    private void HookLocked(GlobalSystemMediaTransportControlsSession? session)
    {
        if (ReferenceEquals(session, _session)) return;
        if (_session is not null) _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        _session = session;
        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            Log.Debug(Cat, $"media session: {_session.SourceAppUserModelId}");
        }
    }

    private void UnhookLocked()
    {
        if (_manager is not null) _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        if (_session is not null) _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
        _session = null;
    }

    private async Task PushAsync()
    {
        await _pushGate.WaitAsync().ConfigureAwait(false);
        try
        {
            GlobalSystemMediaTransportControlsSession? session;
            lock (_lock)
            {
                if (!_running) return;
                session = _session;
            }
            if (session is null || _streams.AudioCount == 0) return;

            var props = await session.TryGetMediaPropertiesAsync();
            string title = props.Title ?? "";
            string artist = string.IsNullOrEmpty(props.Artist) ? props.AlbumArtist ?? "" : props.Artist;
            string album = props.AlbumTitle ?? "";
            string signature = $"{title}\u001F{artist}\u001F{album}";
            lock (_lock)
            {
                if (signature == _lastSignature || (title.Length == 0 && artist.Length == 0)) return;
                _lastSignature = signature;
            }

            var (art, type) = await TryReadThumbnailAsync(props).ConfigureAwait(false);
            await _streams.PushNowPlayingAsync(title, artist, album, art, type).ConfigureAwait(false);
            Log.Debug(Cat, $"\"{title}\" — {artist}{(art is { Length: > 0 } ? $" (+{art.Length / 1024} KB art)" : "")}");
        }
        catch (Exception ex) { Log.Debug(Cat, $"now-playing update failed: {ex.Message}"); }
        finally { _pushGate.Release(); }
    }

    private static async Task<(byte[]? Data, string? ContentType)> TryReadThumbnailAsync(
        GlobalSystemMediaTransportControlsSessionMediaProperties props)
    {
        if (props.Thumbnail is null) return (null, null);
        try
        {
            using var stream = await props.Thumbnail.OpenReadAsync();
            string type = stream.ContentType;
            using var net = stream.AsStreamForRead();
            using var ms = new MemoryStream();
            await net.CopyToAsync(ms).ConfigureAwait(false);
            return (ms.ToArray(), type);
        }
        catch (Exception) { return (null, null); }
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }
}
