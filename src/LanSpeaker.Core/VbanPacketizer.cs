using System.Buffers.Binary;
using System.Text;

namespace LanSpeaker.Core;

/// <summary>
/// Packs 256 interleaved stereo float32 samples (44.1 kHz) into a 1,052-byte VBAN UDP packet
/// compatible with free VBAN Receptor Lite (Stream1, 44.1 kHz, 16-bit signed stereo PCM).
/// </summary>
public sealed class VbanPacketizer
{
    public const int HeaderSize = 28;
    public const int SamplesPerPacket = 256;
    public const int Channels = 2;
    public const int SampleRate = 44_100;
    public const int InterleavedFloatCount = SamplesPerPacket * Channels; // 512 floats
    public const int PayloadSize = SamplesPerPacket * Channels * sizeof(short); // 1,024 bytes
    public const int PacketSize = HeaderSize + PayloadSize; // 1,052 bytes
    public const int DefaultPort = 6980;
    public const string DefaultStreamName = "Stream1";

    // Official VBAN vban.h constants:
    // VBAN_SRList[16] == 44100 Hz; upper 3 bits 0x00 == VBAN_PROTOCOL_AUDIO.
    public const byte FormatSampleRate44100 = 0x10;
    public const byte FormatSamples256 = 0xFF; // 256 - 1
    public const byte FormatChannelsStereo = 0x01; // 2 - 1
    public const byte FormatDataTypeInt16Pcm = 0x01; // VBAN_DATATYPE_INT16 | VBAN_CODEC_PCM

    // Single-threaded ownership: WritePacket and ResetFrameCounter are called from the capture/controller path.
    private readonly byte[] _staticHeaderPrefix = new byte[24];
    private uint _frameCounter;

    public string StreamName { get; }
    public uint CurrentFrameCounter => _frameCounter;

    public VbanPacketizer(string streamName = DefaultStreamName)
    {
        if (string.IsNullOrWhiteSpace(streamName))
        {
            throw new ArgumentException("VBAN stream name must not be empty.", nameof(streamName));
        }

        if (streamName.Length > 16)
        {
            throw new ArgumentException("VBAN stream name must be at most 16 ASCII characters.", nameof(streamName));
        }

        foreach (char c in streamName)
        {
            if (c > 0x7F || char.IsControl(c))
            {
                throw new ArgumentException("VBAN stream name must contain printable ASCII characters only.", nameof(streamName));
            }
        }

        StreamName = streamName;

        // Bytes 0..3: "VBAN" magic
        _staticHeaderPrefix[0] = (byte)'V';
        _staticHeaderPrefix[1] = (byte)'B';
        _staticHeaderPrefix[2] = (byte)'A';
        _staticHeaderPrefix[3] = (byte)'N';

        // Bytes 4..7: audio format metadata
        _staticHeaderPrefix[4] = FormatSampleRate44100;
        _staticHeaderPrefix[5] = FormatSamples256;
        _staticHeaderPrefix[6] = FormatChannelsStereo;
        _staticHeaderPrefix[7] = FormatDataTypeInt16Pcm;

        // Bytes 8..23: null-padded 16-byte ASCII stream name
        Encoding.ASCII.GetBytes(streamName, _staticHeaderPrefix.AsSpan(8, 16));
    }

    public void ResetFrameCounter() => _frameCounter = 0;

    /// <summary>
    /// Writes a complete 1,052-byte VBAN packet into <paramref name="destination"/> with zero heap allocations.
    /// </summary>
    public int WritePacket(ReadOnlySpan<float> interleavedStereoSamples, Span<byte> destination)
    {
        if (interleavedStereoSamples.Length != InterleavedFloatCount)
        {
            throw new ArgumentException(
                $"Expected exactly {InterleavedFloatCount} interleaved stereo float samples, got {interleavedStereoSamples.Length}.",
                nameof(interleavedStereoSamples));
        }

        if (destination.Length < PacketSize)
        {
            throw new ArgumentException(
                $"Destination buffer must be at least {PacketSize} bytes, got {destination.Length}.",
                nameof(destination));
        }

        _staticHeaderPrefix.CopyTo(destination);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(24, 4), _frameCounter);
        _frameCounter = unchecked(_frameCounter + 1);

        var payload = destination.Slice(HeaderSize, PayloadSize);
        for (int i = 0; i < InterleavedFloatCount; i++)
        {
            short pcm = FloatToInt16(interleavedStereoSamples[i]);
            BinaryPrimitives.WriteInt16LittleEndian(payload.Slice(i * 2, 2), pcm);
        }

        return PacketSize;
    }

    public static short FloatToInt16(float sample)
    {
        if (float.IsNaN(sample))
        {
            return 0;
        }

        float clamped = Math.Clamp(sample, -1.0f, 1.0f);
        return (short)MathF.Round(clamped * 32767f);
    }
}
