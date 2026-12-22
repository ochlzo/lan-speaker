using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using LanSpeaker.App.Audio;
using LanSpeaker.App.Tray;
using LanSpeaker.Core;
using NAudio.Wave;

namespace LanSpeaker.App.Tests;

public class AudioStreamControllerPipelineTests
{
    [Fact]
    public void Resampler_48kHzTo441kHzChunkedSineWave_MaintainsContinuityWithZeroSilenceDropouts()
    {
        const int inputRate = 48_000;
        const double frequencyHz = 440.0;
        const float amplitude = 0.8f;
        const int framesPerCallback = 480; // 10 ms at 48 kHz (typical WASAPI loopback polling chunk)
        const int callbackCount = 40;      // 400 ms total

        WaveFormat captureFormat = WaveFormat.CreateIeeeFloatWaveFormat(inputRate, 2);
        var inputBuffer = new BufferedWaveProvider(captureFormat, TimeSpan.FromMilliseconds(200))
        {
            ReadFully = false,
            DiscardOnBufferOverflow = true
        };

        int minInputBytes = captureFormat.BlockAlign * 64;
        ISampleProvider stereoProvider = new StereoNormalizingSampleProvider(inputBuffer.ToSampleProvider());
        ISampleProvider outputProvider = WasapiLoopbackPipeline.CreateOutputProvider(stereoProvider);

        var chunker = new StereoFrameChunker(VbanPacketizer.InterleavedFloatCount);
        float[] resampledScratch = new float[VbanPacketizer.InterleavedFloatCount * 4];
        float[] inputChunkFloats = new float[framesPerCallback * 2];
        byte[] inputChunkBytes = new byte[inputChunkFloats.Length * sizeof(float)];

        var leftSamples = new List<float>();
        var rightSamples = new List<float>();

        long inputFrameIndex = 0;
        for (int cb = 0; cb < callbackCount; cb++)
        {
            for (int f = 0; f < framesPerCallback; f++)
            {
                double t = (double)inputFrameIndex / inputRate;
                float sample = amplitude * MathF.Sin((float)(2.0 * Math.PI * frequencyHz * t));
                inputChunkFloats[f * 2] = sample;
                inputChunkFloats[f * 2 + 1] = -sample;
                inputFrameIndex++;
            }

            MemoryMarshal.AsBytes(inputChunkFloats.AsSpan()).CopyTo(inputChunkBytes);
            inputBuffer.AddSamples(inputChunkBytes, 0, inputChunkBytes.Length);

            while (inputBuffer.BufferedBytes >= minInputBytes)
            {
                int floatsRead = outputProvider.Read(resampledScratch.AsSpan());
                if (floatsRead <= 0)
                {
                    break;
                }

                int evenFloats = floatsRead - (floatsRead % 2);
                if (evenFloats > 0)
                {
                    chunker.Push(resampledScratch.AsSpan(0, evenFloats), frame =>
                    {
                        for (int i = 0; i < frame.Length; i += 2)
                        {
                            leftSamples.Add(frame[i]);
                            rightSamples.Add(frame[i + 1]);
                        }
                    });
                }
            }
        }

        // Expect ~17,000+ output frames (~400 ms * 44.1 kHz minus sinc lookahead and final partial packet).
        Assert.True(leftSamples.Count >= 16_000, $"Expected >= 16000 resampled frames, got {leftSamples.Count}.");

        // Skip initial 64-tap sinc warm-up, then verify smooth continuity across all 40 chunk boundaries.
        // For a 440 Hz sine wave at 44.1 kHz with amplitude 0.8, max sample-to-sample step is:
        // 0.8 * 2 * pi * 440 / 44100 ~= 0.05015. Without HoldBackOnShortReads=true, flushing the kernel
        // to zero on every 10 ms callback produces discontinuities > 0.25 and periodic silence dips.
        const int warmupFrames = 64;
        float maxDelta = 0f;
        for (int i = warmupFrames + 1; i < leftSamples.Count; i++)
        {
            float deltaL = MathF.Abs(leftSamples[i] - leftSamples[i - 1]);
            float deltaR = MathF.Abs(rightSamples[i] - rightSamples[i - 1]);
            maxDelta = MathF.Max(maxDelta, MathF.Max(deltaL, deltaR));
        }

        Assert.True(maxDelta < 0.07f, $"Detected waveform discontinuity (max sample delta = {maxDelta:F4}; expected < 0.07).");

        // Also check sliding 64-frame RMS windows across the entire stream for zero periodic silence dips.
        // Ideal RMS for amplitude 0.8 sine is 0.8 / sqrt(2) ~= 0.5657.
        float minWindowRms = float.MaxValue;
        const int windowSize = 64;
        for (int start = warmupFrames; start + windowSize <= leftSamples.Count; start += windowSize / 2)
        {
            double sumSq = 0;
            for (int j = 0; j < windowSize; j++)
            {
                float s = leftSamples[start + j];
                sumSq += s * s;
            }

            float rms = (float)Math.Sqrt(sumSq / windowSize);
            minWindowRms = MathF.Min(minWindowRms, rms);
        }

        Assert.True(minWindowRms > 0.45f, $"Detected periodic silence/amplitude dropout (min window RMS = {minWindowRms:F4}; expected > 0.45).");
    }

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

            // Updating target while explicitly paused (when a target already exists) must stay Paused.
            await controller.UpdateTargetAsync(new TargetEndpoint("127.0.0.1", port));
            Assert.Equal(StreamingState.Paused, controller.Status.State);

            // ToggleAsync transitions Paused -> Streaming -> Paused cleanly.
            await controller.ToggleAsync();
            Assert.Equal(StreamingState.Streaming, controller.Status.State);

            await controller.ToggleAsync();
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
            Assert.NotEqual(controller.Status.Summary, controller.Status.ErrorDetail);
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
    public async Task Dispose_CancelsPendingSlowDnsPromptlyWithoutBlockingFourSeconds()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-dispose-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            var store = new AppConfigStore(configPath);
            store.Save(new AppConfig
            {
                // .local mDNS lookup for a non-existent host normally takes several seconds before timing out.
                TargetHost = $"nonexistent-lan-speaker-{Guid.NewGuid():N}.local",
                TargetPort = VbanPacketizer.DefaultPort,
                AutoStartStreaming = true
            });

            var controller = new AudioStreamController(store);
            var startingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.StatusChanged += status =>
            {
                if (status.State == StreamingState.Starting)
                {
                    startingEntered.TrySetResult();
                }
            };

            Task startTask = controller.StartAsync();

            // Wait briefly for StartLockedAsync to enter Starting/DNS lookup.
            await Task.WhenAny(startingEntered.Task, Task.Delay(500));

            var sw = Stopwatch.StartNew();
            controller.Dispose();
            sw.Stop();

            await startTask;

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1.5),
                $"Controller.Dispose() took {sw.Elapsed.TotalMilliseconds:F0} ms; expected prompt cancellation << 4 s.");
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
    public async Task UpdateTargetAsync_WhileStartingSlowDns_SupersedesAndStreamsToNewTargetInsteadOfPausing()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-supersede-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

            var store = new AppConfigStore(configPath);
            store.Save(new AppConfig
            {
                // Existing target triggers slow .local DNS lookup while hadTarget == true.
                TargetHost = $"nonexistent-lan-speaker-{Guid.NewGuid():N}.local",
                TargetPort = VbanPacketizer.DefaultPort,
                AutoStartStreaming = true
            });

            using var controller = new AudioStreamController(store);
            var startingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            controller.StatusChanged += status =>
            {
                if (status.State == StreamingState.Starting)
                {
                    startingEntered.TrySetResult();
                }
            };

            Task initialStart = controller.StartAsync();
            await Task.WhenAny(startingEntered.Task, Task.Delay(500));
            Assert.Equal(StreamingState.Starting, controller.Status.State);

            // Supersede the in-flight slow DNS lookup with a reachable local target.
            await controller.UpdateTargetAsync(new TargetEndpoint("127.0.0.1", port));
            await initialStart;

            Assert.Equal(StreamingState.Streaming, controller.Status.State);
            Assert.Equal($"127.0.0.1:{port}", controller.Status.ResolvedEndpoint);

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
    public async Task InitializeAsync_SurfacesInvalidNonEmptyTargetAndCorruptConfigWarnings()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-init-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");
        Directory.CreateDirectory(tempDir);

        try
        {
            var store = new AppConfigStore(configPath);

            // Case 1: Invalid non-empty TargetHost in config.json must show Error, not "Paused — No iPhone IP set".
            File.WriteAllText(configPath, """
                {
                  "targetHost": "192.168.1.300",
                  "targetPort": 6980,
                  "autoStartStreaming": true
                }
                """);

            using (var controller = new AudioStreamController(store))
            {
                await controller.InitializeAsync();
                Assert.Equal(StreamingState.Error, controller.Status.State);
                Assert.Contains("Invalid", controller.Status.Summary, StringComparison.OrdinalIgnoreCase);
            }

            // Case 2: Corrupt JSON surfaces InitialConfigWarning and Error status.
            File.WriteAllText(configPath, "{ invalid json");
            using (var controller = new AudioStreamController(store))
            {
                Assert.False(string.IsNullOrWhiteSpace(controller.InitialConfigWarning));
                await controller.InitializeAsync();
                Assert.Equal(StreamingState.Error, controller.Status.State);
                Assert.Equal(controller.InitialConfigWarning, controller.Status.ErrorDetail);
            }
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
    public void TrayHelpers_TruncateTooltipSafelyAndDetectDotNetHost()
    {
        // High surrogate placed right at index 61 so naive truncation at 62 chars would split the pair.
        string textWithEmojiAtBoundary = new string('a', 61) + "🔊extra";
        string truncated = TrayApplicationContext.TruncateTrayTooltip(textWithEmojiAtBoundary);

        Assert.True(truncated.Length <= 63);
        Assert.EndsWith("…", truncated);
        Assert.False(char.IsHighSurrogate(truncated[^2]));

        Assert.True(StartupManager.IsDotNetHost(@"C:\Program Files\dotnet\dotnet.exe"));
        Assert.False(StartupManager.IsDotNetHost(@"C:\Apps\LanSpeaker.exe"));
        Assert.Equal(@"C:\Apps\LanSpeaker.exe", StartupManager.Unquote("\"C:\\Apps\\LanSpeaker.exe\""));
    }

    [Fact]
    public async Task PacedSender_EmitsSmoothVbanCadenceWithout15msPollingBurstStorms()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lan-speaker-pace-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

            var store = new AppConfigStore(configPath);
            using var controller = new AudioStreamController(store);
            await controller.UpdateTargetAsync(new TargetEndpoint("127.0.0.1", port));
            Assert.Equal(StreamingState.Streaming, controller.Status.State);

            var sw = Stopwatch.StartNew();
            var gapsMs = new List<double>();
            double? lastMs = null;
            uint? previousFrame = null;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            for (int i = 0; i < 60; i++)
            {
                UdpReceiveResult result = await receiver.ReceiveAsync(cts.Token);
                Assert.Equal(VbanPacketizer.PacketSize, result.Buffer.Length);

                uint frame = BinaryPrimitives.ReadUInt32LittleEndian(result.Buffer.AsSpan(24, 4));
                if (previousFrame.HasValue)
                {
                    Assert.Equal(previousFrame.Value + 1, frame);
                }

                previousFrame = frame;

                double now = sw.Elapsed.TotalMilliseconds;
                if (lastMs.HasValue)
                {
                    gapsMs.Add(now - lastMs.Value);
                }

                lastMs = now;
            }

            await controller.PauseAsync();

            double avgGap = gapsMs.Average();
            int burstGaps = gapsMs.Count(g => g < 2.0);
            int largeGaps = gapsMs.Count(g => g > 15.0);

            Assert.InRange(avgGap, 4.5, 7.5);
            Assert.True(burstGaps <= 3, $"Expected <= 3 burst gaps < 2.0 ms across 59 intervals, observed {burstGaps} (min={gapsMs.Min():F2} ms).");
            Assert.True(largeGaps <= 3, $"Expected <= 3 gaps > 15 ms across 59 intervals, observed {largeGaps} (max={gapsMs.Max():F2} ms).");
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
