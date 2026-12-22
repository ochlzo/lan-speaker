namespace LanSpeaker.Core;

public delegate void StereoFrameHandler(ReadOnlySpan<float> interleavedStereoFrame);

/// <summary>
/// Accumulates arbitrary stereo float chunks and emits fixed 256-frame (512-float) slices
/// with zero per-call heap allocations.
/// Not re-entrant: callbacks must not invoke <see cref="Push"/> or <see cref="Reset"/> on the same instance.
/// </summary>
public sealed class StereoFrameChunker
{
    private readonly float[] _accumulator;
    private int _bufferedCount;

    public int FrameFloatCount => _accumulator.Length;
    public int BufferedCount => _bufferedCount;

    public StereoFrameChunker(int frameFloatCount = VbanPacketizer.InterleavedFloatCount)
    {
        if (frameFloatCount <= 0 || frameFloatCount % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameFloatCount), "Frame float count must be a positive even number.");
        }

        _accumulator = new float[frameFloatCount];
    }

    public void Push(ReadOnlySpan<float> interleavedStereoSamples, StereoFrameHandler onFrameReady)
    {
        ArgumentNullException.ThrowIfNull(onFrameReady);

        if (interleavedStereoSamples.Length % 2 != 0)
        {
            throw new ArgumentException("Interleaved stereo samples must contain an even number of floats.", nameof(interleavedStereoSamples));
        }

        int offset = 0;
        while (offset < interleavedStereoSamples.Length)
        {
            int remainingInAccumulator = _accumulator.Length - _bufferedCount;
            int toCopy = Math.Min(remainingInAccumulator, interleavedStereoSamples.Length - offset);

            interleavedStereoSamples.Slice(offset, toCopy).CopyTo(_accumulator.AsSpan(_bufferedCount, toCopy));
            _bufferedCount += toCopy;
            offset += toCopy;

            if (_bufferedCount == _accumulator.Length)
            {
                _bufferedCount = 0;
                onFrameReady(_accumulator);
            }
        }
    }

    public void Reset() => _bufferedCount = 0;
}
