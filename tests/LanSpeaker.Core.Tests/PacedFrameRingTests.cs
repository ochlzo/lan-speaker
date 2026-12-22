using LanSpeaker.Core;

namespace LanSpeaker.Core.Tests;

public class PacedFrameRingTests
{
    [Fact]
    public void EnqueueAndTryDequeue_PreservesFifoOrderAndWrapAround()
    {
        var ring = new PacedFrameRing(capacity: 3, frameFloatCount: 4);
        float[] dst = new float[4];

        ring.Enqueue([1f, 2f, 3f, 4f]);
        ring.Enqueue([5f, 6f, 7f, 8f]);
        Assert.Equal(2, ring.Count);

        Assert.True(ring.TryDequeue(dst, out int rem1));
        Assert.Equal(1, rem1);
        Assert.Equal([1f, 2f, 3f, 4f], dst);

        ring.Enqueue([9f, 10f, 11f, 12f]);
        ring.Enqueue([13f, 14f, 15f, 16f]);
        Assert.Equal(3, ring.Count);
        Assert.Equal(0, ring.DroppedFrames);

        Assert.True(ring.TryDequeue(dst, out _));
        Assert.Equal([5f, 6f, 7f, 8f], dst);

        Assert.True(ring.TryDequeue(dst, out _));
        Assert.Equal([9f, 10f, 11f, 12f], dst);

        Assert.True(ring.TryDequeue(dst, out int remFinal));
        Assert.Equal(0, remFinal);
        Assert.Equal([13f, 14f, 15f, 16f], dst);

        Assert.False(ring.TryDequeue(dst, out _));
    }

    [Fact]
    public void Enqueue_DropsOldestFrameOnOverflowToBoundLatency()
    {
        var ring = new PacedFrameRing(capacity: 2, frameFloatCount: 2);
        float[] dst = new float[2];

        ring.Enqueue([1f, 1f]);
        ring.Enqueue([2f, 2f]);
        ring.Enqueue([3f, 3f]); // Drops [1, 1]

        Assert.Equal(2, ring.Count);
        Assert.Equal(1, ring.DroppedFrames);

        Assert.True(ring.TryDequeue(dst, out _));
        Assert.Equal([2f, 2f], dst);

        Assert.True(ring.TryDequeue(dst, out _));
        Assert.Equal([3f, 3f], dst);
    }

    [Fact]
    public void Reset_ClearsBufferedFrames()
    {
        var ring = new PacedFrameRing(capacity: 3, frameFloatCount: 2);
        ring.Enqueue([1f, 2f]);
        ring.Reset();

        Assert.Equal(0, ring.Count);
        Assert.False(ring.TryDequeue(new float[2], out _));
    }
}
