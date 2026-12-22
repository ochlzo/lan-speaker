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

    [Fact]
    public async Task ConnectAsync_HonorsPreCancelledTokenOnIPv4FastPath()
    {
        using var sender = new UdpVbanSender();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sender.ConnectAsync(new TargetEndpoint("127.0.0.1", VbanPacketizer.DefaultPort), cts.Token));
        Assert.Null(sender.RemoteEndPoint);
    }

    [Theory]
    [InlineData("255.255.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("0.1.2.3")]
    [InlineData("240.0.0.1")]
    public async Task ConnectAsync_RejectsNonUnicastDirectTargetEndpoint(string invalidIp)
    {
        using var sender = new UdpVbanSender();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => sender.ConnectAsync(new TargetEndpoint(invalidIp, VbanPacketizer.DefaultPort)));
        Assert.Null(sender.RemoteEndPoint);
    }

    [Fact]
    public async Task Send_ThrowsExpectedExceptionsBeforeConnectAfterDisconnectAndAfterDispose()
    {
        byte[] packet = new byte[VbanPacketizer.PacketSize];
        var sender = new UdpVbanSender();

        Assert.Throws<InvalidOperationException>(() => sender.Send(packet));

        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

        await sender.ConnectAsync(new TargetEndpoint("127.0.0.1", port));
        Assert.Equal(VbanPacketizer.PacketSize, sender.Send(packet));

        sender.Disconnect();
        Assert.Null(sender.RemoteEndPoint);
        Assert.Throws<InvalidOperationException>(() => sender.Send(packet));

        sender.Dispose();
        sender.Dispose(); // Double dispose is safe.
        Assert.Throws<ObjectDisposedException>(() => sender.Send(packet));
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => sender.ConnectAsync(new TargetEndpoint("127.0.0.1", port)));
    }

    [Fact]
    public async Task ConcurrentSendWithDisconnectReconnectAndDispose_NeverThrowsSocketErrors()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

        var sender = new UdpVbanSender();
        await sender.ConnectAsync(new TargetEndpoint("127.0.0.1", port));

        using var stopCts = new CancellationTokenSource();
        Exception? unexpectedError = null;

        Task sendLoop = Task.Run(() =>
        {
            byte[] packet = new byte[VbanPacketizer.PacketSize];
            while (!stopCts.IsCancellationRequested)
            {
                try
                {
                    sender.Send(packet);
                }
                catch (ObjectDisposedException)
                {
                    // Expected once disposed.
                    break;
                }
                catch (InvalidOperationException)
                {
                    // Expected while disconnected.
                }
                catch (Exception ex)
                {
                    unexpectedError = ex;
                    break;
                }
            }
        });

        for (int i = 0; i < 40; i++)
        {
            sender.Disconnect();
            await sender.ConnectAsync(new TargetEndpoint("127.0.0.1", port));
        }

        sender.Dispose();
        stopCts.Cancel();
        await sendLoop;

        Assert.Null(unexpectedError);
    }

    [Fact]
    public async Task Send_ToClosedLocalUdpPort_SurvivesWindowsConnReset()
    {
        // Bind and immediately close a loopback port so packets hit an unbound UDP port (ICMP Port Unreachable).
        int closedPort;
        using (var temp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        {
            closedPort = ((IPEndPoint)temp.Client.LocalEndPoint!).Port;
        }

        using var sender = new UdpVbanSender();
        await sender.ConnectAsync(new TargetEndpoint("127.0.0.1", closedPort));

        byte[] packet = new byte[VbanPacketizer.PacketSize];
        for (int i = 0; i < 20; i++)
        {
            int sent = sender.Send(packet);
            Assert.Equal(VbanPacketizer.PacketSize, sent);
            await Task.Delay(2);
        }
    }
}
