using System.Buffers.Binary;
using System.Text;
using LanSpeaker.Core;

namespace LanSpeaker.Core.Tests;

public class VbanPacketizerTests
{
    [Fact]
    public void WritePacket_ProducesExactVbanReceptorLiteWireFormat()
    {
        var packetizer = new VbanPacketizer();
        float[] samples = new float[VbanPacketizer.InterleavedFloatCount];
        samples[0] = 0.0f;       // L0 -> 0
        samples[1] = 1.0f;       // R0 -> 32767
        samples[2] = -1.0f;      // L1 -> -32767
        samples[3] = 0.5f;       // R1 -> 16384
        samples[4] = 2.5f;       // clamped -> 32767
        samples[5] = -3.0f;      // clamped -> -32767
        samples[6] = float.NaN;  // NaN -> 0

        byte[] packet = new byte[VbanPacketizer.PacketSize];
        int written = packetizer.WritePacket(samples, packet);

        Assert.Equal(1052, written);

        // Bytes 0..3: "VBAN"
        Assert.Equal("VBAN", Encoding.ASCII.GetString(packet, 0, 4));
        // Bytes 4..7: 44.1 kHz (0x10), 256 samples (0xFF), stereo (0x01), int16 PCM (0x01)
        Assert.Equal(0x10, packet[4]);
        Assert.Equal(0xFF, packet[5]);
        Assert.Equal(0x01, packet[6]);
        Assert.Equal(0x01, packet[7]);

        // Bytes 8..23: "Stream1" null-padded to 16 bytes
        Assert.Equal("Stream1", Encoding.ASCII.GetString(packet, 8, 7));
        for (int i = 15; i < 24; i++)
        {
            Assert.Equal(0, packet[i]);
        }

        // Bytes 24..27: frame counter = 0 on first packet
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(24, 4)));

        // Payload PCM samples (little-endian int16)
        Assert.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(28, 2)));
        Assert.Equal((short)32767, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(30, 2)));
        Assert.Equal((short)-32767, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(32, 2)));
        Assert.Equal((short)16384, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(34, 2)));
        Assert.Equal((short)32767, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(36, 2)));
        Assert.Equal((short)-32767, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(38, 2)));
        Assert.Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(packet.AsSpan(40, 2)));

        // Second packet increments nuFrame to 1
        packetizer.WritePacket(samples, packet);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(24, 4)));
    }

    [Fact]
    public void ResetFrameCounter_ResetsNuFrameToZero()
    {
        var packetizer = new VbanPacketizer();
        float[] silence = new float[VbanPacketizer.InterleavedFloatCount];
        byte[] packet = new byte[VbanPacketizer.PacketSize];

        packetizer.WritePacket(silence, packet);
        packetizer.WritePacket(silence, packet);
        Assert.Equal(2u, packetizer.CurrentFrameCounter);

        packetizer.ResetFrameCounter();
        packetizer.WritePacket(silence, packet);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(24, 4)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("StreamNameLongerThan16Chars")]
    [InlineData("Stream\n1")]
    public void Constructor_RejectsInvalidStreamNames(string invalidName)
    {
        Assert.Throws<ArgumentException>(() => new VbanPacketizer(invalidName));
    }
}
