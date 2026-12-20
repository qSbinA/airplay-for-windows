// SPDX-License-Identifier: GPL-3.0-or-later
using System.Collections.Concurrent;

namespace WinPlay.Core.Mirror;

/// <summary>
/// Bounded queue between the encoder thread and the TCP data-channel writer for screen
/// mirroring, with two rules that keep the receiver's picture recoverable:
/// <list type="number">
/// <item>Packets are queued UNENCRYPTED and video is sealed only when it is taken for writing.
/// The ChaCha20 nonce is a frame counter the receiver keeps on its own side (it is not on the
/// wire), so sealing a frame and then dropping it would desync every later frame: the TV can
/// never decrypt again and the picture freezes for good.</item>
/// <item>On overflow (link congestion) every queued video frame is dropped (control packets
/// are kept) and further video is skipped until a keyframe, because P-frames that reference
/// a dropped picture would decode as garbage or not at all.</item>
/// </list>
/// </summary>
internal sealed class MirrorSendQueue : IDisposable
{
    private readonly record struct OutPacket(byte[] Header, byte[] Payload, bool Encrypt, bool Video)
    {
        public long Size => Header.Length + Payload.Length;
    }

    private readonly BlockingCollection<OutPacket> _queue;
    private readonly object _lock = new();
    private volatile bool _awaitKeyframe;
    private long _framesDropped;
    private int _congestionEvents;
    private long _queuedBytes;

    /// <summary>Raised once per congestion episode with the number of video frames dropped.</summary>
    public event Action<int>? Congested;

    /// <summary>Raised when video resumes on a keyframe, with the total frames dropped so far.</summary>
    public event Action<long>? Resumed;

    public MirrorSendQueue(int capacity) =>
        _queue = new BlockingCollection<OutPacket>(new ConcurrentQueue<OutPacket>(), capacity);

    public bool AwaitingKeyframe => _awaitKeyframe;
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>Congestion episodes so far (each drops the queued video and waits for a keyframe).</summary>
    public int CongestionEvents => Volatile.Read(ref _congestionEvents);
    public int Count => _queue.Count;

    /// <summary>
    /// Bytes (header + plaintext payload) of packets queued but not yet taken for writing:
    /// the backlog the link has not drained. Thread-safe snapshot.
    /// </summary>
    public long QueuedBytes => Interlocked.Read(ref _queuedBytes);

    /// <summary>Queues an unencrypted control packet (codec, heartbeat). Never dropped for video.</summary>
    public void EnqueueControl(byte[] header, byte[] payload) =>
        Enqueue(new OutPacket(header, payload, Encrypt: false, Video: false));

    /// <summary>
    /// Queues a video frame (plaintext AVCC payload; sealed at write time). Returns false if
    /// the frame was skipped because the queue is waiting for a keyframe after congestion.
    /// </summary>
    public bool EnqueueVideo(byte[] header, byte[] payload, bool isKeyframe)
    {
        lock (_lock)
        {
            // Writer gone (channel closed or session stopping): nothing to queue or recover.
            if (_queue.IsAddingCompleted) return false;
            if (_awaitKeyframe)
            {
                if (!isKeyframe)
                {
                    Interlocked.Increment(ref _framesDropped);
                    return false;
                }
                _awaitKeyframe = false;
                Resumed?.Invoke(FramesDropped);
            }
            Enqueue(new OutPacket(header, payload, Encrypt: true, Video: true));
            return true;
        }
    }

    private void Enqueue(OutPacket packet)
    {
        lock (_lock)
        {
            if (_queue.IsAddingCompleted) return;
            if (TryAddCounted(packet)) return;

            // Full: the link can't keep up. Drop all queued video, keep control packets.
            var keep = new List<OutPacket>();
            int dropped = 0;
            while (_queue.TryTake(out OutPacket queued))
            {
                Interlocked.Add(ref _queuedBytes, -queued.Size);
                if (queued.Video) dropped++;
                else keep.Add(queued);
            }
            foreach (var k in keep) TryAddCounted(k);

            if (packet.Video) dropped++;
            else TryAddCounted(packet);

            if (dropped > 0)
            {
                Interlocked.Add(ref _framesDropped, dropped);
                bool firstInEpisode = !_awaitKeyframe;
                _awaitKeyframe = true;
                if (firstInEpisode) Interlocked.Increment(ref _congestionEvents);
                if (firstInEpisode) Congested?.Invoke(dropped);
            }
        }
    }

    // Counted before the add so the writer, which subtracts on take, never sees it go negative.
    private bool TryAddCounted(OutPacket packet)
    {
        Interlocked.Add(ref _queuedBytes, packet.Size);
        if (_queue.TryAdd(packet)) return true;
        Interlocked.Add(ref _queuedBytes, -packet.Size);
        return false;
    }

    /// <summary>
    /// Blocking consumer for the writer thread: yields complete wire packets (header +
    /// payload), sealing video with <paramref name="cipher"/> at this point so only frames
    /// that are actually written consume a nonce.
    /// </summary>
    public IEnumerable<byte[]> TakeWirePackets(MirrorVideoCipher? cipher, CancellationToken ct)
    {
        foreach (OutPacket p in _queue.GetConsumingEnumerable(ct))
        {
            Interlocked.Add(ref _queuedBytes, -p.Size);
            byte[] body = p.Encrypt
                ? (cipher ?? throw new InvalidOperationException("video cipher not set")).Seal(p.Header, p.Payload)
                : p.Payload;
            byte[] packet = new byte[p.Header.Length + body.Length];
            p.Header.CopyTo(packet, 0);
            body.CopyTo(packet, p.Header.Length);
            yield return packet;
        }
    }

    public void CompleteAdding()
    {
        lock (_lock) { if (!_queue.IsAddingCompleted) _queue.CompleteAdding(); }
    }

    public void Dispose() => _queue.Dispose();
}
