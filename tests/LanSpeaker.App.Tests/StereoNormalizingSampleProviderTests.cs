using LanSpeaker.App.Audio;
using NAudio.Wave;

namespace LanSpeaker.App.Tests;

public class StereoNormalizingSampleProviderTests
{
    private const float InvSqrt2 = 0.70710678f;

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
    public void TwoPointOneWithChannelMask_DoesNotMixLfeAsCenter()
    {
        // 2.1 layout: FL=0.4, FR=-0.3, LFE=0.9 (channel 2 is LFE, NOT Center).
        var format21 = new WaveFormatExtensible(
            48_000,
            32,
            3,
            useIeeeFloat: true,
            validBitsPerSample: 32,
            Speakers.FrontLeft | Speakers.FrontRight | Speakers.LowFrequency);

        var source = new FakeSampleProvider(format21, [0.4f, -0.3f, 0.9f]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[2];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(2, read);
        Assert.Equal(0.4f, output[0], precision: 5);
        Assert.Equal(-0.3f, output[1], precision: 5);
    }

    [Fact]
    public void QuadSource_DownmixesBackLeftAndBackRightSeparately()
    {
        // Quad layout: FL=0.3, FR=-0.2, BL=0.4, BR=-0.6.
        var quadFormat = new WaveFormatExtensible(
            48_000,
            32,
            4,
            useIeeeFloat: true,
            validBitsPerSample: 32,
            Speakers.Quad);

        var source = new FakeSampleProvider(quadFormat, [0.3f, -0.2f, 0.4f, -0.6f]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[2];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(2, read);
        Assert.Equal(0.3f + 0.4f * InvSqrt2, output[0], precision: 5);
        Assert.Equal(-0.2f - 0.6f * InvSqrt2, output[1], precision: 5);
    }

    [Fact]
    public void Surround51Source_DownmixesFrontCenterAndSurroundsIntoClampedStereo()
    {
        // 5.1 frame: FL=0.5, FR=-0.2, C=0.4, LFE=0.9, SL=0.1, SR=-0.15
        var source = new FakeSampleProvider(48_000, channels: 6, [0.5f, -0.2f, 0.4f, 0.9f, 0.1f, -0.15f]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[2];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(2, read);
        float expectedLeft = 0.5f + (0.4f * InvSqrt2) + (0.1f * InvSqrt2);
        float expectedRight = -0.2f + (0.4f * InvSqrt2) + (-0.15f * InvSqrt2);
        Assert.Equal(expectedLeft, output[0], precision: 5);
        Assert.Equal(expectedRight, output[1], precision: 5);
    }

    [Fact]
    public void Surround71WithExplicitLayoutFormat_RespectsChannelMaskWhenSourceStripsExtensible()
    {
        // Simulate BufferedWaveProvider.ToSampleProvider(), which exposes plain WaveFormat
        // while the original capture format carries WaveFormatExtensible.ChannelMask.
        var layout71 = new WaveFormatExtensible(
            48_000,
            32,
            8,
            useIeeeFloat: true,
            validBitsPerSample: 32,
            Speakers.Surround71);

        // 7.1 ascending SPEAKER_* bit order: FL, FR, FC, LFE, BL, BR, SL, SR
        var plainSource = new FakeSampleProvider(
            WaveFormat.CreateIeeeFloatWaveFormat(48_000, 8),
            [0.2f, -0.1f, 0.2f, 1.0f, 0.1f, -0.2f, 0.15f, -0.05f]);

        var normalizer = new StereoNormalizingSampleProvider(plainSource, channelLayoutFormat: layout71);

        float[] output = new float[2];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(2, read);
        float expectedLeft = 0.2f + (0.2f + 0.1f + 0.15f) * InvSqrt2;
        float expectedRight = -0.1f + (0.2f - 0.2f - 0.05f) * InvSqrt2;
        Assert.Equal(expectedLeft, output[0], precision: 5);
        Assert.Equal(expectedRight, output[1], precision: 5);
    }

    [Fact]
    public void SurroundDownmix_ClampsOutOfRangeSumsToUnitInterval()
    {
        // FL + SL*0.7071 = +1.2536 -> +1.0; FR + SR*0.7071 = -1.2536 -> -1.0.
        var source = new FakeSampleProvider(48_000, channels: 6, [0.9f, -0.9f, 0.0f, 0.0f, 0.5f, -0.5f]);
        var normalizer = new StereoNormalizingSampleProvider(source);

        float[] output = new float[2];
        int read = normalizer.Read(output.AsSpan());

        Assert.Equal(2, read);
        Assert.Equal(1.0f, output[0]);
        Assert.Equal(-1.0f, output[1]);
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
