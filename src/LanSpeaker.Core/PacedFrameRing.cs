namespace LanSpeaker.Core;

/// <summary>
/// Fixed-capacity, zero-allocation ring buffer of 256-sample stereo float frames.
/// Decouples bursty Windows WASAPI polling callbacks from smoothly paced 5.8 ms VBAN UDP sends
/// while bounding worst-case latency by dropping the oldest frame on overflow.
/// </summary>
public sealed class PacedFrameRing
{
    public const int DefaultCapacity = 10; // ~58.0 ms hard cap at 5.805 ms/frame

    private readonly object _sync = new();
    private readonly float[][] _slots;
    private readonly int _frameFloatCount;
    private int _readIndex;
    private int _writeIndex;
    private int _count;
    private long _droppedFrames;

    public int Capacity => _slots.Length;
    public int FrameFloatCount => _frameFloatCount;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _count;
            }
        }
    }

    public long DroppedFrames
    {
        get
        {
            lock (_sync)
            {
                return _droppedFrames;
            }
        }
    }

    public PacedFrameRing(
        int capacity = DefaultCapacity,
        int frameFloatCount = VbanPacketizer.InterleavedFloatCount)
    {
        if (capacity < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Ring capacity must be at least 2 frames.");
        }

        if (frameFloatCount <= 0 || frameFloatCount % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameFloatCount), "Frame float count must be a positive even number.");
        }

        _frameFloatCount = frameFloatCount;
        _slots = new float[capacity][];
        for (int i = 0; i < capacity; i++)
        {
            _slots[i] = new float[frameFloatCount];
        }
    }

    public void Enqueue(ReadOnlySpan<float> interleavedStereoFrame)
    {
        if (interleavedStereoFrame.Length != _frameFloatCount)
        {
            throw new ArgumentException(
                $"Expected {_frameFloatCount} floats, got {interleavedStereoFrame.Length}.",
                nameof(interleavedStereoFrame));
        }

        lock (_sync)
        {
            if (_count == _slots.Length)
            {
                // Drop oldest frame so latency stays strictly bounded.
                _readIndex = (_readIndex + 1) % _slots.Length;
                _count--;
                _droppedFrames++;
            }

            interleavedStereoFrame.CopyTo(_slots[_writeIndex]);
            _writeIndex = (_writeIndex + 1) % _slots.Length;
            _count++;
        }
    }

    public bool TryDequeue(Span<float> destination, out int remainingCount)
    {
        if (destination.Length < _frameFloatCount)
        {
            throw new ArgumentException(
                $"Destination must hold at least {_frameFloatCount} floats, got {destination.Length}.",
                nameof(destination));
        }

        lock (_sync)
        {
            if (_count == 0)
            {
                remainingCount = 0;
                return false;
            }

            _slots[_readIndex].AsSpan().CopyTo(destination);
            _readIndex = (_readIndex + 1) % _slots.Length;
            _count--;
            remainingCount = _count;
            return true;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _readIndex = 0;
            _writeIndex = 0;
            _count = 0;
        }
    }
}
