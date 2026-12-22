using LanSpeaker.App.Audio;
using NAudio.Wave;

namespace LanSpeaker.App.Tests;

public class StereoNormalizingSampleProviderTests
{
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
    public void SurroundSource_DownmixesFrontAndCenterIntoClampedStereo()
    {
        // 6-channel frame: FL=0.5, FR=-0.2, C=0.4, LFE=0.9, RL=0.1, RR=0.1
        var source = new FakeSampleProvider(48_000, channels: 6, [0.5f, -0.2f, 0.4f, 0.9f, 0.1f, 0.1f]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[2];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(2, read);
        float center = 0.4f * 0.70710678f;
        Assert.Equal(0.5f + center, output[0], precision: 5);
        Assert.Equal(-0.2f + center, output[1], precision: 5);
    }

    private sealed class FakeSampleProvider : ISampleProvider
    {
        private readonly float[] _data;
        private int _position;

        public WaveFormat WaveFormat { get; }

        public FakeSampleProvider(int sampleRate, int channels, float[] data)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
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
