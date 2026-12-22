using System.Numerics;
using NAudio.Wave;

namespace LanSpeaker.App.Audio;

/// <summary>
/// Normalizes mono, stereo, or surround (2.1/quad/5.1/7.1) ISampleProvider streams into
/// standard 2-channel interleaved stereo float32 without per-call heap allocations.
/// </summary>
internal sealed class StereoNormalizingSampleProvider : ISampleProvider
{
    private const float CenterMixGain = 0.70710678f;   // -3 dB
    private const float SurroundMixGain = 0.70710678f; // -3 dB
    private const float BackCenterMixGain = 0.5f;      // -6 dB per channel

    private readonly ISampleProvider _source;
    private readonly int _sourceChannels;
    private readonly bool _isStereoPassthrough;
    private readonly float[] _leftWeights;
    private readonly float[] _rightWeights;
    private float[] _scratch = Array.Empty<float>();

    public WaveFormat WaveFormat { get; }

    public StereoNormalizingSampleProvider(ISampleProvider source, WaveFormat? channelLayoutFormat = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _sourceChannels = source.WaveFormat.Channels;

        if (_sourceChannels < 1)
        {
            throw new ArgumentException("Audio source must have at least 1 channel.", nameof(source));
        }

        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        Speakers channelMask = ResolveChannelMask(channelLayoutFormat, source.WaveFormat);
        _isStereoPassthrough = _sourceChannels == 2 &&
            (channelMask == Speakers.None || channelMask == Speakers.Stereo);

        if (_isStereoPassthrough || _sourceChannels == 1)
        {
            _leftWeights = Array.Empty<float>();
            _rightWeights = Array.Empty<float>();
        }
        else
        {
            (_leftWeights, _rightWeights) = BuildDownmixWeights(_sourceChannels, channelMask);
        }
    }

    public int Read(float[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        if (_isStereoPassthrough)
        {
            return _source.Read(buffer);
        }

        int stereoFramesRequested = buffer.Length / 2;
        if (stereoFramesRequested <= 0)
        {
            return 0;
        }

        int sourceSamplesNeeded = stereoFramesRequested * _sourceChannels;
        if (_scratch.Length < sourceSamplesNeeded)
        {
            _scratch = new float[sourceSamplesNeeded];
        }

        int sourceSamplesRead = _source.Read(_scratch.AsSpan(0, sourceSamplesNeeded));
        int framesRead = sourceSamplesRead / _sourceChannels;

        if (_sourceChannels == 1)
        {
            for (int f = 0; f < framesRead; f++)
            {
                float sample = _scratch[f];
                int dst = f * 2;
                buffer[dst] = sample;
                buffer[dst + 1] = sample;
            }
        }
        else
        {
            for (int f = 0; f < framesRead; f++)
            {
                int src = f * _sourceChannels;
                float left = 0f;
                float right = 0f;

                for (int ch = 0; ch < _sourceChannels; ch++)
                {
                    float sample = _scratch[src + ch];
                    left += sample * _leftWeights[ch];
                    right += sample * _rightWeights[ch];
                }

                int dst = f * 2;
                buffer[dst] = Math.Clamp(left, -1.0f, 1.0f);
                buffer[dst + 1] = Math.Clamp(right, -1.0f, 1.0f);
            }
        }

        return framesRead * 2;
    }

    private static Speakers ResolveChannelMask(WaveFormat? channelLayoutFormat, WaveFormat sourceFormat)
    {
        if (channelLayoutFormat is WaveFormatExtensible extLayout && (int)extLayout.ChannelMask != 0)
        {
            return (Speakers)extLayout.ChannelMask;
        }

        if (sourceFormat is WaveFormatExtensible extSource && (int)extSource.ChannelMask != 0)
        {
            return (Speakers)extSource.ChannelMask;
        }

        return Speakers.None;
    }

    private static (float[] Left, float[] Right) BuildDownmixWeights(int channels, Speakers channelMask)
    {
        float[] left = new float[channels];
        float[] right = new float[channels];

        uint maskBits = (uint)channelMask;
        if (maskBits == 0 || BitOperations.PopCount(maskBits) != channels)
        {
            maskBits = (uint)GetDefaultLayoutForChannelCount(channels);
        }

        if (maskBits != 0 && BitOperations.PopCount(maskBits) == channels)
        {
            int index = 0;
            uint remaining = maskBits;
            while (remaining != 0)
            {
                int bit = BitOperations.TrailingZeroCount(remaining);
                Speakers speaker = (Speakers)(1u << bit);
                (left[index], right[index]) = GetSpeakerWeights(speaker);
                index++;
                remaining &= remaining - 1;
            }

            return (left, right);
        }

        // Generic fallback for exotic channel counts without a matching speaker mask.
        left[0] = 1.0f;
        right[1] = 1.0f;
        return (left, right);
    }

    private static Speakers GetDefaultLayoutForChannelCount(int channels) => channels switch
    {
        2 => Speakers.Stereo,
        3 => Speakers.FrontLeft | Speakers.FrontRight | Speakers.FrontCenter,
        4 => Speakers.Quad,
        5 => Speakers.FrontLeft | Speakers.FrontRight | Speakers.FrontCenter | Speakers.BackLeft | Speakers.BackRight,
        6 => Speakers.Surround51,
        7 => Speakers.FrontLeft | Speakers.FrontRight | Speakers.FrontCenter | Speakers.LowFrequency |
             Speakers.BackCenter | Speakers.SideLeft | Speakers.SideRight,
        8 => Speakers.Surround71,
        _ => Speakers.None
    };

    private static (float Left, float Right) GetSpeakerWeights(Speakers speaker) => speaker switch
    {
        Speakers.FrontLeft => (1.0f, 0.0f),
        Speakers.FrontRight => (0.0f, 1.0f),
        Speakers.FrontCenter => (CenterMixGain, CenterMixGain),
        Speakers.LowFrequency => (0.0f, 0.0f),
        Speakers.BackLeft => (SurroundMixGain, 0.0f),
        Speakers.BackRight => (0.0f, SurroundMixGain),
        Speakers.FrontLeftOfCenter => (SurroundMixGain, 0.0f),
        Speakers.FrontRightOfCenter => (0.0f, SurroundMixGain),
        Speakers.BackCenter => (BackCenterMixGain, BackCenterMixGain),
        Speakers.SideLeft => (SurroundMixGain, 0.0f),
        Speakers.SideRight => (0.0f, SurroundMixGain),
        Speakers.TopCenter => (BackCenterMixGain, BackCenterMixGain),
        Speakers.TopFrontLeft => (0.5f, 0.0f),
        Speakers.TopFrontCenter => (BackCenterMixGain, BackCenterMixGain),
        Speakers.TopFrontRight => (0.0f, 0.5f),
        Speakers.TopBackLeft => (0.5f, 0.0f),
        Speakers.TopBackCenter => (BackCenterMixGain, BackCenterMixGain),
        Speakers.TopBackRight => (0.0f, 0.5f),
        _ => (0.0f, 0.0f)
    };
}
