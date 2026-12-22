using LanSpeaker.Core;

namespace LanSpeaker.Core.Tests;

public class StereoFrameChunkerTests
{
    [Fact]
    public void Push_RechunksArbitraryStereoSlicesIntoExactFrames()
    {
        var chunker = new StereoFrameChunker(frameFloatCount: 8);
        var emitted = new List<float[]>();

        chunker.Push([1f, 2f, 3f, 4f], f => emitted.Add(f.ToArray()));
        Assert.Empty(emitted);
        Assert.Equal(4, chunker.BufferedCount);

        chunker.Push([5f, 6f, 7f, 8f, 9f, 10f, 11f, 12f, 13f, 14f], f => emitted.Add(f.ToArray()));
        Assert.Single(emitted);
        Assert.Equal([1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f], emitted[0]);
        Assert.Equal(6, chunker.BufferedCount);

        chunker.Push([15f, 16f], f => emitted.Add(f.ToArray()));
        Assert.Equal(2, emitted.Count);
        Assert.Equal([9f, 10f, 11f, 12f, 13f, 14f, 15f, 16f], emitted[1]);
        Assert.Equal(0, chunker.BufferedCount);
    }

    [Fact]
    public void Reset_DropsPartialSamples()
    {
        var chunker = new StereoFrameChunker(frameFloatCount: 8);
        chunker.Push([1f, 2f, 3f, 4f], _ => { });
        Assert.Equal(4, chunker.BufferedCount);

        chunker.Reset();
        Assert.Equal(0, chunker.BufferedCount);
    }

    [Fact]
    public void Push_RejectsOddFloatCount()
    {
        var chunker = new StereoFrameChunker(frameFloatCount: 8);
        Assert.Throws<ArgumentException>(() => chunker.Push([1f, 2f, 3f], _ => { }));
    }
}
