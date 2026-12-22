using NAudio.Wave;

namespace LanSpeaker.App.Audio;

/// <summary>
/// Normalizes mono, stereo, or surround (5.1/7.1) ISampleProvider streams into
/// standard 2-channel interleaved stereo float32 without per-call heap allocations.
/// </summary>
internal sealed class StereoNormalizingSampleProvider : ISampleProvider
{
    private const float CenterMixGain = 0.70710678f;

    private readonly ISampleProvider _source;
    private readonly int _sourceChannels;
    private float[] _scratch = Array.Empty<float>();

    public WaveFormat WaveFormat { get; }

    public StereoNormalizingSampleProvider(ISampleProvider source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _sourceChannels = source.WaveFormat.Channels;

        if (_sourceChannels < 1)
        {
            throw new ArgumentException("Audio source must have at least 1 channel.", nameof(source));
        }

        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public int Read(float[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        if (_sourceChannels == 2)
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
            // Downmix Front-Left (0), Front-Right (1), and optional Center (2) into stereo.
            bool hasCenter = _sourceChannels >= 3;
            for (int f = 0; f < framesRead; f++)
            {
                int src = f * _sourceChannels;
                float left = _scratch[src];
                float right = _scratch[src + 1];

                if (hasCenter)
                {
                    float center = _scratch[src + 2] * CenterMixGain;
                    left = Math.Clamp(left + center, -1.0f, 1.0f);
                    right = Math.Clamp(right + center, -1.0f, 1.0f);
                }

                int dst = f * 2;
                buffer[dst] = left;
                buffer[dst + 1] = right;
            }
        }

        return framesRead * 2;
    }
}
