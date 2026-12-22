using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using LanSpeaker.Core;

namespace LanSpeaker.App.Audio;

/// <summary>
/// Drains 256-sample stereo frames from a bounded PacedFrameRing and transmits 1,052-byte VBAN UDP
/// packets at a smooth ~5.805 ms cadence using Windows high-resolution waitable timers and
/// opted-out background timer throttling, preventing burst-induced Overload/Underrun in VBAN Receptor Lite.
/// </summary>
internal sealed class PacedVbanSenderLoop : IDisposable
{
    private const double NominalPacketIntervalMs = 1000.0 * VbanPacketizer.SamplesPerPacket / VbanPacketizer.SampleRate; // ~5.804988 ms
    private const double CatchUpPacketIntervalMs = NominalPacketIntervalMs * 0.97; // ~5.63 ms gentle drift trim
    private const int PrebufferTargetFrames = 3; // ~17.4 ms cushion against ~10.7 ms WASAPI chunks
    private const int CatchUpQueueThreshold = 6; // Gently trim drift if >= 6 frames (~34.8 ms) queued
    private const int MaxConsecutiveSendErrors = 50;

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private readonly PacedFrameRing _ring = new(PacedFrameRing.DefaultCapacity, VbanPacketizer.InterleavedFloatCount);
    private readonly VbanPacketizer _packetizer;
    private readonly UdpVbanSender _udpSender;
    private readonly int _targetPort;
    private readonly Action<Exception> _onFatalError;
    private readonly ManualResetEvent _stopEvent = new(initialState: false);
    private readonly Thread _workerThread;

    private readonly float[] _frameScratch = new float[VbanPacketizer.InterleavedFloatCount];
    private readonly float[] _silenceFrame = new float[VbanPacketizer.InterleavedFloatCount];
    private readonly byte[] _packetBuffer = new byte[VbanPacketizer.PacketSize];

    private int _stopping;
    private int _disposed;

    public PacedVbanSenderLoop(
        VbanPacketizer packetizer,
        UdpVbanSender udpSender,
        int targetPort,
        Action<Exception> onFatalError)
    {
        _packetizer = packetizer ?? throw new ArgumentNullException(nameof(packetizer));
        _udpSender = udpSender ?? throw new ArgumentNullException(nameof(udpSender));
        _targetPort = targetPort;
        _onFatalError = onFatalError ?? throw new ArgumentNullException(nameof(onFatalError));

        _workerThread = new Thread(RunLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "LanSpeaker.VbanPacer"
        };
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        WindowsTimerPrecision.DisableBackgroundTimerThrottling();
        _workerThread.Start();
    }

    public void EnqueueFrame(ReadOnlySpan<float> interleavedStereoFrame)
    {
        if (Volatile.Read(ref _stopping) != 0)
        {
            return;
        }

        _ring.Enqueue(interleavedStereoFrame);
    }

    private void RunLoop()
    {
        WindowsTimerPrecision.DisableBackgroundTimerThrottling();
        bool timerPeriodRaised = timeBeginPeriod(1) == 0;
        int consecutiveSendErrors = 0;

        try
        {
            using var waitTimer = new WindowsTimerPrecision.HighResolutionWaitTimer(_stopEvent);

            // Wait briefly for 2 frames (~11.6 ms) so the receiver starts with a smooth cushion.
            var warmup = Stopwatch.StartNew();
            while (Volatile.Read(ref _stopping) == 0 &&
                   _ring.Count < PrebufferTargetFrames &&
                   warmup.ElapsedMilliseconds < 150)
            {
                if (waitTimer.WaitOrStop(1.0))
                {
                    return;
                }
            }

            var clock = Stopwatch.StartNew();
            double nextSendTimeMs = 0.0;

            while (Volatile.Read(ref _stopping) == 0)
            {
                bool hasAudio = _ring.TryDequeue(_frameScratch, out int remainingCount);
                ReadOnlySpan<float> frameToSend = hasAudio ? _frameScratch : _silenceFrame;

                try
                {
                    int packetLength = _packetizer.WritePacket(frameToSend, _packetBuffer);
                    _udpSender.Send(_packetBuffer.AsSpan(0, packetLength));
                    consecutiveSendErrors = 0;
                }
                catch (SocketException ex)
                {
                    consecutiveSendErrors++;
                    if (consecutiveSendErrors == MaxConsecutiveSendErrors &&
                        Interlocked.Exchange(ref _stopping, 1) == 0)
                    {
                        _onFatalError(new InvalidOperationException(
                            $"UDP send failed repeatedly ({ex.SocketErrorCode}). Check Wi-Fi or Windows Firewall for UDP port {_targetPort}.",
                            ex));
                        return;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (InvalidOperationException)
                {
                    return;
                }

                // Gently trim crystal clock drift if buffered frames creep upward.
                double intervalMs = remainingCount >= CatchUpQueueThreshold
                    ? CatchUpPacketIntervalMs
                    : NominalPacketIntervalMs;

                nextSendTimeMs += intervalMs;

                // Re-anchor if the thread was ever stalled by OS sleep/hibernation.
                double nowMs = clock.Elapsed.TotalMilliseconds;
                if (nowMs - nextSendTimeMs > 50.0)
                {
                    nextSendTimeMs = nowMs;
                }

                double remainingMs = nextSendTimeMs - nowMs;
                if (remainingMs > 0.8)
                {
                    // Sleep in kernel via high-res waitable timer up to ~0.4 ms before deadline (near-zero CPU).
                    if (waitTimer.WaitOrStop(remainingMs - 0.4))
                    {
                        return;
                    }
                }

                while (Volatile.Read(ref _stopping) == 0 && clock.Elapsed.TotalMilliseconds < nextSendTimeMs)
                {
                    Thread.SpinWait(20);
                }
            }
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _stopping) != 0)
        {
            // Expected during clean shutdown.
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref _stopping, 1) == 0)
            {
                _onFatalError(ex);
            }
        }
        finally
        {
            if (timerPeriodRaised)
            {
                timeEndPeriod(1);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _stopping, 1);
        _stopEvent.Set();

        bool joined = true;
        if (_workerThread.IsAlive && Thread.CurrentThread != _workerThread)
        {
            joined = _workerThread.Join(TimeSpan.FromSeconds(1));
        }

        _ring.Reset();
        if (joined)
        {
            _stopEvent.Dispose();
        }
    }
}
