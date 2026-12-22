using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using LanSpeaker.App.Audio;
using LanSpeaker.Core;

namespace LanSpeaker.App.Tests;

public class AudioStreamControllerPipelineTests
{
    [Fact]
    public async Task StartAsync_CapturesLiveWindowsLoopbackAndStreamsValidVbanPacketsOverUdp()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-e2e-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

            var store = new AppConfigStore(configPath);
            using var controller = new AudioStreamController(store);

            // Verify Windows playback devices are discoverable.
            IReadOnlyList<AudioDeviceInfo> devices = controller.ListActiveRenderDevices();
            Assert.NotEmpty(devices);

            await controller.UpdateTargetAsync(new TargetEndpoint("127.0.0.1", port));

            Assert.Equal(StreamingState.Streaming, controller.Status.State);
            Assert.Equal($"127.0.0.1:{port}", controller.Status.ResolvedEndpoint);
            Assert.False(string.IsNullOrWhiteSpace(controller.Status.ActiveDeviceName));

            // Receive 10 consecutive VBAN packets from live WASAPI loopback (even when Windows is silent,
            // our silent render keep-alive must keep the hardware audio clock pumping).
            uint? previousFrame = null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            for (int i = 0; i < 10; i++)
            {
                UdpReceiveResult result = await receiver.ReceiveAsync(cts.Token);
                byte[] packet = result.Buffer;

                Assert.Equal(VbanPacketizer.PacketSize, packet.Length);
                Assert.Equal("VBAN", Encoding.ASCII.GetString(packet, 0, 4));
                Assert.Equal(VbanPacketizer.FormatSampleRate44100, packet[4]);
                Assert.Equal(VbanPacketizer.FormatSamples256, packet[5]);
                Assert.Equal(VbanPacketizer.FormatChannelsStereo, packet[6]);
                Assert.Equal(VbanPacketizer.FormatDataTypeInt16Pcm, packet[7]);
                Assert.Equal("Stream1", Encoding.ASCII.GetString(packet, 8, 7));

                uint frame = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(24, 4));
                if (previousFrame.HasValue)
                {
                    Assert.Equal(previousFrame.Value + 1, frame);
                }

                previousFrame = frame;
            }

            // Pause cleanly and verify status returns to Paused.
            await controller.PauseAsync();
            Assert.Equal(StreamingState.Paused, controller.Status.State);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task StartAsync_TransitionsToErrorOnUnresolvableHost()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-err-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            var store = new AppConfigStore(configPath);
            using var controller = new AudioStreamController(store);

            await controller.UpdateTargetAsync(new TargetEndpoint("nonexistent-device-xyz-99999.invalid", 6980));

            Assert.Equal(StreamingState.Error, controller.Status.State);
            Assert.False(string.IsNullOrWhiteSpace(controller.Status.ErrorDetail));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
