using LanSpeaker.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace LanSpeaker.App.Audio;

/// <summary>
/// Captures Windows playback audio from one MMDevice via NAudio 3.4 WasapiRecorder loopback,
/// keeps the audio clock running through quiet gaps with a silent render stream,
/// resamples to 44.1 kHz stereo float32, and emits exact 256-sample stereo frames.
/// </summary>
internal sealed class WasapiLoopbackPipeline : IDisposable
{
    private const double MaxBufferedMilliseconds = 80.0;
    private const int MinInputFramesPerRead = 64;

    private readonly MMDevice _device;
    private readonly StereoFrameHandler _onFrameReady;
    private readonly Action<Exception> _onFatalError;
    private readonly object _processLock = new();

    private readonly WasapiRecorder _recorder;
    private readonly WasapiPlayer? _silenceKeepAlive;
    private readonly BufferedWaveProvider _inputBuffer;
    private readonly ISampleProvider _outputProvider;
    private readonly StereoFrameChunker _chunker = new(VbanPacketizer.InterleavedFloatCount);
    private readonly float[] _resampledScratch = new float[VbanPacketizer.InterleavedFloatCount * 4];
    private byte[] _captureScratch = Array.Empty<byte>();
    private readonly int _minInputBytes;

    private volatile bool _stopping;
    private bool _disposed;

    public string DeviceName { get; }
    public string DeviceId { get; }

    public WasapiLoopbackPipeline(
        MMDevice device,
        StereoFrameHandler onFrameReady,
        Action<Exception> onFatalError)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _onFrameReady = onFrameReady ?? throw new ArgumentNullException(nameof(onFrameReady));
        _onFatalError = onFatalError ?? throw new ArgumentNullException(nameof(onFatalError));

        DeviceName = device.FriendlyName;
        DeviceId = device.ID;

        _recorder = new WasapiRecorderBuilder()
            .WithDevice(device)
            .WithSharedMode()
            .WithLoopbackCapture()
            .WithPollingSync()
            .WithBufferLength(20)
            .WithMmcssThreadPriority("Pro Audio")
            .Build();

        WaveFormat captureFormat = _recorder.WaveFormat;

        _inputBuffer = new BufferedWaveProvider(captureFormat, TimeSpan.FromMilliseconds(200))
        {
            ReadFully = false,
            DiscardOnBufferOverflow = true
        };

        _minInputBytes = Math.Max(captureFormat.BlockAlign * MinInputFramesPerRead, captureFormat.BlockAlign);

        ISampleProvider stereoProvider = new StereoNormalizingSampleProvider(_inputBuffer.ToSampleProvider());
        _outputProvider = stereoProvider.WaveFormat.SampleRate == VbanPacketizer.SampleRate
            ? stereoProvider
            : new WdlResamplingSampleProvider(stereoProvider, VbanPacketizer.SampleRate);

        _silenceKeepAlive = TryCreateSilentKeepAlive(device, captureFormat);

        _recorder.DataAvailable += OnDataAvailable;
        _recorder.RecordingStopped += OnRecordingStopped;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        try
        {
            _silenceKeepAlive?.Play();
        }
        catch
        {
            // Keep-alive is best-effort; loopback capture still functions when audio plays.
        }

        _recorder.StartRecording();
    }

    private void OnDataAvailable(
        ReadOnlySpan<byte> buffer,
        AudioClientBufferFlags flags,
        long devicePosition,
        long qpcPosition)
    {
        if (_stopping || buffer.IsEmpty)
        {
            return;
        }

        lock (_processLock)
        {
            if (_stopping)
            {
                return;
            }

            try
            {
                // Cap buffered audio so a transient stall never turns into permanent multi-second lag.
                if (_inputBuffer.BufferedDuration.TotalMilliseconds > MaxBufferedMilliseconds)
                {
                    _inputBuffer.ClearBuffer();
                    _chunker.Reset();
                }

                if (_captureScratch.Length < buffer.Length)
                {
                    _captureScratch = new byte[buffer.Length];
                }

                if (flags.HasFlag(AudioClientBufferFlags.Silent))
                {
                    Array.Clear(_captureScratch, 0, buffer.Length);
                }
                else
                {
                    buffer.CopyTo(_captureScratch);
                }

                _inputBuffer.AddSamples(_captureScratch, 0, buffer.Length);

                while (!_stopping && _inputBuffer.BufferedBytes >= _minInputBytes)
                {
                    int floatsRead = _outputProvider.Read(_resampledScratch.AsSpan());
                    if (floatsRead <= 0)
                    {
                        break;
                    }

                    // Stereo provider always yields pairs; guard against odd trailing sample defensively.
                    int evenFloats = floatsRead - (floatsRead % 2);
                    if (evenFloats > 0)
                    {
                        _chunker.Push(_resampledScratch.AsSpan(0, evenFloats), _onFrameReady);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_stopping)
                {
                    _stopping = true;
                    _onFatalError(ex);
                }
            }
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (!_stopping && e.Exception is not null)
        {
            _stopping = true;
            _onFatalError(e.Exception);
        }
    }

    private static WasapiPlayer? TryCreateSilentKeepAlive(MMDevice device, WaveFormat format)
    {
        try
        {
            var silentPlayer = new WasapiPlayerBuilder()
                .WithDevice(device)
                .WithSharedMode()
                .WithEventSync()
                .WithLatency(50)
                .Build();

            silentPlayer.Init(new SilenceProvider(format));
            return silentPlayer;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping = true;

        _recorder.DataAvailable -= OnDataAvailable;
        _recorder.RecordingStopped -= OnRecordingStopped;

        try
        {
            _recorder.StopRecording();
        }
        catch
        {
            // Ignore shutdown errors if device was already removed.
        }

        lock (_processLock)
        {
            _chunker.Reset();
            _inputBuffer.ClearBuffer();
        }

        _recorder.Dispose();

        if (_silenceKeepAlive is not null)
        {
            try
            {
                _silenceKeepAlive.Stop();
            }
            catch
            {
                // Ignore shutdown errors on best-effort keepalive.
            }

            _silenceKeepAlive.Dispose();
        }

        _device.Dispose();
    }
}
