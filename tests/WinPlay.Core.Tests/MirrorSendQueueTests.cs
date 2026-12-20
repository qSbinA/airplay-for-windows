// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using WinPlay.Core.Mirror;
using Xunit;

namespace WinPlay.Core.Tests;

public class MirrorSendQueueTests
{
    private static byte[] Frame(byte id) => Enumerable.Repeat(id, 50).ToArray();
    private static byte[] VideoHeader(bool key) => MirrorVideoStream.BuildVideoHeader(50 + 16, key, 0);

    /// <summary>Receiver model: decrypts each video packet with its OWN running nonce counter.</summary>
    private static List<byte> ReceiveFrameIds(IEnumerable<byte[]> wire, byte[] key, List<int> controlCount)
    {
        using var opener = new ChaCha20Poly1305(key);
        ulong counter = 0;
        var ids = new List<byte>();
        Span<byte> nonce = stackalloc byte[12];
        foreach (byte[] packet in wire)
        {
            byte[] header = packet[..MirrorVideoStream.HeaderLength];
            byte[] body = packet[MirrorVideoStream.HeaderLength..];
            if (header[4] != 0x00) { controlCount.Add(1); continue; } // not encrypted video
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], counter++);
            byte[] plain = new byte[body.Length - 16];
            // Throws AuthenticationTagMismatchException if sender and receiver counters disagree.
            opener.Decrypt(nonce, body.AsSpan(0, plain.Length), body.AsSpan(plain.Length), plain, header);
            ids.Add(plain[0]);
        }
        return ids;
    }

    [Fact]
    public void Congestion_DropsVideoUntilKeyframe_AndEveryWrittenFrameStillDecrypts()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        using var cipher = new MirrorVideoCipher(key);
        using var queue = new MirrorSendQueue(capacity: 4);
        int congested = 0, resumed = 0;
        queue.Congested += _ => congested++;
        queue.Resumed += _ => resumed++;

        Assert.True(queue.EnqueueVideo(VideoHeader(true), Frame(0), isKeyframe: true));
        Assert.True(queue.EnqueueVideo(VideoHeader(false), Frame(1), false));
        Assert.True(queue.EnqueueVideo(VideoHeader(false), Frame(2), false));
        Assert.True(queue.EnqueueVideo(VideoHeader(false), Frame(3), false)); // queue now full

        // Link stalls: the next packet overflows → all queued video dropped, control kept.
        byte[] heartbeat = new byte[MirrorVideoStream.HeaderLength];
        heartbeat[4] = 0x02;
        queue.EnqueueControl(heartbeat, []);
        Assert.True(queue.AwaitingKeyframe);
        Assert.Equal(1, congested);

        Assert.False(queue.EnqueueVideo(VideoHeader(false), Frame(4), false)); // P-frame skipped
        Assert.True(queue.EnqueueVideo(VideoHeader(true), Frame(5), true));    // resumes on IDR
        Assert.True(queue.EnqueueVideo(VideoHeader(false), Frame(6), false));
        Assert.False(queue.AwaitingKeyframe);
        Assert.Equal(1, resumed);
        Assert.Equal(5, queue.FramesDropped); // frames 0-3 dropped from the queue + frame 4 skipped
        Assert.Equal(1, queue.CongestionEvents);

        queue.CompleteAdding();
        var controls = new List<int>();
        var ids = ReceiveFrameIds(queue.TakeWirePackets(cipher, CancellationToken.None), key, controls);

        Assert.Equal(new byte[] { 5, 6 }, ids); // decodable run starting at a keyframe, all decrypted
        Assert.Single(controls);                // heartbeat survived the overflow
    }

    [Fact]
    public void Root_cause_sealing_then_dropping_a_frame_breaks_every_later_frame()
    {
        // What the old sender did: seal on the encoder thread, then drop-oldest when full.
        byte[] key = RandomNumberGenerator.GetBytes(32);
        using var cipher = new MirrorVideoCipher(key);
        byte[] h = VideoHeader(false);
        byte[] dropped = cipher.Seal(h, Frame(1));   // consumed nonce 0, never reaches the TV
        byte[] next = cipher.Seal(h, Frame(2));      // sealed with nonce 1

        using var opener = new ChaCha20Poly1305(key);
        byte[] plain = new byte[50];
        byte[] nonce0 = new byte[12];                 // receiver expects nonce 0 for the next frame it gets
        Assert.ThrowsAny<CryptographicException>(() =>
            opener.Decrypt(nonce0, next.AsSpan(0, 50), next.AsSpan(50), plain, h));
        GC.KeepAlive(dropped);
    }

    [Fact]
    public void NoCongestion_PassesEverythingThroughInOrder()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        using var cipher = new MirrorVideoCipher(key);
        using var queue = new MirrorSendQueue(capacity: 30);
        queue.EnqueueVideo(VideoHeader(true), Frame(10), true);
        for (byte i = 11; i < 20; i++) queue.EnqueueVideo(VideoHeader(false), Frame(i), false);
        queue.CompleteAdding();

        var ids = ReceiveFrameIds(queue.TakeWirePackets(cipher, CancellationToken.None), key, new List<int>());
        Assert.Equal(Enumerable.Range(10, 10).Select(i => (byte)i), ids);
        Assert.Equal(0, queue.FramesDropped);
        Assert.Equal(0, queue.CongestionEvents);
    }

    [Fact]
    public void CongestionEvents_CountsEpisodes_NotOverflows()
    {
        using var queue = new MirrorSendQueue(capacity: 2);
        queue.EnqueueVideo(VideoHeader(true), Frame(0), true);
        queue.EnqueueVideo(VideoHeader(false), Frame(1), false);
        queue.EnqueueVideo(VideoHeader(false), Frame(2), false); // overflow → episode 1

        Assert.Equal(1, queue.CongestionEvents);
        Assert.Equal(3, queue.FramesDropped);

        // Control packets overflowing while no video is queued are not a congestion episode.
        byte[] heartbeat = new byte[MirrorVideoStream.HeaderLength];
        heartbeat[4] = 0x02;
        queue.EnqueueControl(heartbeat, []);
        queue.EnqueueControl(heartbeat, []);
        queue.EnqueueControl(heartbeat, []);
        Assert.Equal(1, queue.CongestionEvents);

        // Drain the control packets, resume on a keyframe, then overflow again → episode 2.
        Assert.Equal(2, queue.TakeWirePackets(null, CancellationToken.None).Take(2).Count());
        Assert.True(queue.EnqueueVideo(VideoHeader(true), Frame(3), true));
        Assert.False(queue.AwaitingKeyframe);
        queue.EnqueueVideo(VideoHeader(false), Frame(4), false);
        queue.EnqueueVideo(VideoHeader(false), Frame(5), false);
        Assert.Equal(2, queue.CongestionEvents);
        Assert.Equal(6, queue.FramesDropped);
    }

    [Fact]
    public void QueuedBytes_GrowsOnEnqueue_ShrinksOnTake()
    {
        long frame = MirrorVideoStream.HeaderLength + 50;
        using var queue = new MirrorSendQueue(capacity: 10);
        Assert.Equal(0, queue.QueuedBytes);

        queue.EnqueueVideo(VideoHeader(true), Frame(0), true);
        queue.EnqueueVideo(VideoHeader(false), Frame(1), false);
        queue.EnqueueVideo(VideoHeader(false), Frame(2), false);
        byte[] heartbeat = new byte[MirrorVideoStream.HeaderLength];
        heartbeat[4] = 0x02;
        queue.EnqueueControl(heartbeat, [1, 2, 3]);
        Assert.Equal(3 * frame + MirrorVideoStream.HeaderLength + 3, queue.QueuedBytes);

        byte[] key = RandomNumberGenerator.GetBytes(32);
        using var cipher = new MirrorVideoCipher(key);
        using (var e = queue.TakeWirePackets(cipher, CancellationToken.None).GetEnumerator())
        {
            Assert.True(e.MoveNext());
            Assert.Equal(2 * frame + MirrorVideoStream.HeaderLength + 3, queue.QueuedBytes);
            Assert.True(e.MoveNext());
            Assert.True(e.MoveNext());
            Assert.True(e.MoveNext());
        }
        Assert.Equal(0, queue.QueuedBytes);
    }

    [Fact]
    public void QueuedBytes_DropsVideoBytesOnOverflow_KeepsControlBytes()
    {
        long frame = MirrorVideoStream.HeaderLength + 50;
        using var queue = new MirrorSendQueue(capacity: 3);
        byte[] heartbeat = new byte[MirrorVideoStream.HeaderLength];
        heartbeat[4] = 0x02;

        queue.EnqueueVideo(VideoHeader(true), Frame(0), true);
        queue.EnqueueControl(heartbeat, []);
        queue.EnqueueVideo(VideoHeader(false), Frame(1), false);
        Assert.Equal(2 * frame + MirrorVideoStream.HeaderLength, queue.QueuedBytes);

        // Overflow: both queued video frames and the new one are dropped; the heartbeat stays.
        Assert.True(queue.EnqueueVideo(VideoHeader(false), Frame(2), false));
        Assert.True(queue.AwaitingKeyframe);
        Assert.Equal(MirrorVideoStream.HeaderLength, queue.QueuedBytes);

        // Skipped P-frames while waiting for a keyframe add nothing.
        Assert.False(queue.EnqueueVideo(VideoHeader(false), Frame(3), false));
        Assert.Equal(MirrorVideoStream.HeaderLength, queue.QueuedBytes);

        Assert.True(queue.EnqueueVideo(VideoHeader(true), Frame(4), true));
        Assert.Equal(MirrorVideoStream.HeaderLength + frame, queue.QueuedBytes);

        queue.CompleteAdding();
        using var cipher = new MirrorVideoCipher(RandomNumberGenerator.GetBytes(32));
        Assert.Equal(2, queue.TakeWirePackets(cipher, CancellationToken.None).Count());
        Assert.Equal(0, queue.QueuedBytes);
    }
}
