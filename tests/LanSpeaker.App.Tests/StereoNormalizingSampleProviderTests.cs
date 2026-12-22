using LanSpeaker.App.Audio;
using NAudio.Wave;

namespace LanSpeaker.App.Tests;

public class StereoNormalizingSampleProviderTests
{
    [Fact]
    public void InvalidChannelCount_ThrowsArgumentException()
    {
        var badSource = new FakeSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(48_000, 0), []);
        Assert.Throws<ArgumentException>(() => new StereoNormalizingSampleProvider(badSource));
    }

    [Fact]
    public void MonoSource_DuplicatesSamplesToLeftAndRight()
    {
        var source = new FakeSampleProvider(48_000, channels: 1, [0.25f, -0.5f, 0.75f]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[6];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(6, read);
        Assert.Equal(2, normalizer.WaveFormat.Channels);
        Assert.Equal([0.25f, 0.25f, -0.5f, -0.5f, 0.75f, 0.75f], output);
    }

    [Fact]
    public void StereoSource_PassesThroughUnchanged()
    {
        float[] input = [0.2f, -0.4f, 0.8f, -0.9f];
        var source = new FakeSampleProvider(48_000, channels: 2, input);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[4];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(4, read);
        Assert.Equal(input, output);
    }

    [Fact]
    public void SixChannelSource_ExtractsFrontLeftAndFrontRight()
    {
        // Two 6-channel frames: [FL, FR, C, LFE, SL, SR]
        var source = new FakeSampleProvider(
            48_000,
            channels: 6,
            [
                0.5f, -0.2f, 0.4f, 0.9f, 0.1f, -0.15f,
                -0.3f, 0.7f, 0.2f, -0.8f, 0.6f, 0.25f
            ]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[4];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(4, read);
        Assert.Equal(2, normalizer.WaveFormat.Channels);
        Assert.Equal([0.5f, -0.2f, -0.3f, 0.7f], output);
    }

    private sealed class FakeSampleProvider : ISampleProvider
    {
        private readonly float[] _data;
        private int _position;

        public WaveFormat WaveFormat { get; }

        public FakeSampleProvider(int sampleRate, int channels, float[] data)
            : this(WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels), data)
        {
        }

        public FakeSampleProvider(WaveFormat waveFormat, float[] data)
        {
            WaveFormat = waveFormat;
            _data = data;
        }

        public int Read(float[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            int remaining = _data.Length - _position;
            int toCopy = Math.Min(remaining, buffer.Length);
            _data.AsSpan(_position, toCopy).CopyTo(buffer);
            _position += toCopy;
            return toCopy;
        }
    }
}
