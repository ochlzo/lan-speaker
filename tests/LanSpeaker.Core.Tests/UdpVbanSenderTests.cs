using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LanSpeaker.Core;

namespace LanSpeaker.Core.Tests;

public class UdpVbanSenderTests
{
    [Fact]
    public async Task ConnectAndSend_DeliversCompleteVbanPacketsOverLoopbackUdp()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

        using var sender = new UdpVbanSender();
        IPEndPoint connected = await sender.ConnectAsync(new TargetEndpoint("127.0.0.1", port));
        Assert.Equal(IPAddress.Loopback, connected.Address);
        Assert.Equal(port, connected.Port);

        var packetizer = new VbanPacketizer();
        float[] frame = new float[VbanPacketizer.InterleavedFloatCount];
        frame[0] = 0.25f;
        frame[1] = -0.25f;

        byte[] packetBuffer = new byte[VbanPacketizer.PacketSize];

        for (uint expectedFrame = 0; expectedFrame < 3; expectedFrame++)
        {
            int length = packetizer.WritePacket(frame, packetBuffer);
            int sent = sender.Send(packetBuffer.AsSpan(0, length));
            Assert.Equal(VbanPacketizer.PacketSize, sent);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            UdpReceiveResult received = await receiver.ReceiveAsync(cts.Token);

            Assert.Equal(VbanPacketizer.PacketSize, received.Buffer.Length);
            Assert.Equal("VBAN", Encoding.ASCII.GetString(received.Buffer, 0, 4));
            Assert.Equal(VbanPacketizer.FormatSampleRate44100, received.Buffer[4]);
            Assert.Equal(expectedFrame, BinaryPrimitives.ReadUInt32LittleEndian(received.Buffer.AsSpan(24, 4)));
            Assert.Equal(VbanPacketizer.FloatToInt16(0.25f), BinaryPrimitives.ReadInt16LittleEndian(received.Buffer.AsSpan(28, 2)));
            Assert.Equal(VbanPacketizer.FloatToInt16(-0.25f), BinaryPrimitives.ReadInt16LittleEndian(received.Buffer.AsSpan(30, 2)));
        }
    }
}
