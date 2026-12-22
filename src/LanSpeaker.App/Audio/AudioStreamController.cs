using System.Net;
using System.Net.Sockets;
using LanSpeaker.Core;
using NAudio.CoreAudioApi;

namespace LanSpeaker.App.Audio;

/// <summary>
/// Single coordinator owning the audio capture pipeline, VBAN packetizer, UDP sender,
/// persisted config, and explicit StreamingStatus transitions.
/// </summary>
internal sealed class AudioStreamController : IDisposable
{
    private const int MaxConsecutiveSendErrors = 50;

    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private readonly AppConfigStore _configStore;
    private readonly AudioDeviceService _deviceService;
    private readonly VbanPacketizer _packetizer = new();
    private readonly UdpVbanSender _udpSender = new();
    private readonly byte[] _packetBuffer = new byte[VbanPacketizer.PacketSize];

    private WasapiLoopbackPipeline? _pipeline;
    private AppConfig _config;
    private StreamingStatus _status;
    private int _consecutiveSendErrors;
    private bool _disposed;

    public AppConfig Config => _config;
    public StreamingStatus Status => _status;

    public event Action<StreamingStatus>? StatusChanged;

    public AudioStreamController(AppConfigStore configStore)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _config = _configStore.Load(out _);
        _status = StreamingStatus.Paused(GetTargetDisplay(_config));

        _deviceService = new AudioDeviceService();
        _deviceService.DefaultRenderDeviceChanged += OnDefaultRenderDeviceChanged;
    }

    public IReadOnlyList<AudioDeviceInfo> ListActiveRenderDevices() =>
        _deviceService.ListActiveRenderDevices();

    public async Task InitializeAsync()
    {
        if (_config.AutoStartStreaming && _config.TryGetTargetEndpoint(out _, out _))
        {
            await StartAsync().ConfigureAwait(false);
        }
        else
        {
            SetStatus(StreamingStatus.Paused(GetTargetDisplay(_config)));
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _transitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await StartLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task PauseAsync()
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            StopLocked();
            SetStatus(StreamingStatus.Paused(GetTargetDisplay(_config)));
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task ToggleAsync()
    {
        if (_status.State is StreamingState.Streaming or StreamingState.Starting)
        {
            await PauseAsync().ConfigureAwait(false);
        }
        else
        {
            await StartAsync().ConfigureAwait(false);
        }
    }

    public async Task UpdateTargetAsync(TargetEndpoint target)
    {
        ArgumentNullException.ThrowIfNull(target);

        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _config = _config with
            {
                TargetHost = target.Host,
                TargetPort = target.Port
            };
            _configStore.Save(_config);

            bool shouldStart = _status.State is StreamingState.Streaming or StreamingState.Error
                || _config.AutoStartStreaming;

            if (shouldStart)
            {
                await StartLockedAsync(CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                SetStatus(StreamingStatus.Paused(target.DisplayText));
            }
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task UpdateAudioSourceAsync(AudioSourceMode mode, string? pinnedDeviceId)
    {
        await _transitionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _config = _config with
            {
                AudioSourceMode = mode,
                PinnedDeviceId = mode == AudioSourceMode.PinnedDevice ? pinnedDeviceId : null
            };
            _configStore.Save(_config);

            if (_status.State is StreamingState.Streaming or StreamingState.Error)
            {
                await StartLockedAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    private async Task StartLockedAsync(CancellationToken cancellationToken)
    {
        StopLocked();

        if (!_config.TryGetTargetEndpoint(out TargetEndpoint? target, out string? validationError) || target is null)
        {
            SetStatus(StreamingStatus.Paused(null));
            if (!string.IsNullOrWhiteSpace(validationError) && !string.IsNullOrWhiteSpace(_config.TargetHost))
            {
                SetStatus(StreamingStatus.Error("Invalid iPhone target", validationError));
            }

            return;
        }

        SetStatus(StreamingStatus.Starting(target.DisplayText));

        try
        {
            IPEndPoint resolved = await _udpSender.ConnectAsync(target, cancellationToken).ConfigureAwait(false);
            MMDevice captureDevice = _deviceService.ResolveCaptureDevice(_config.AudioSourceMode, _config.PinnedDeviceId);

            _packetizer.ResetFrameCounter();
            _consecutiveSendErrors = 0;

            var pipeline = new WasapiLoopbackPipeline(
                captureDevice,
                OnStereoFrameReady,
                OnPipelineFatalError);

            pipeline.Start();
            _pipeline = pipeline;

            SetStatus(StreamingStatus.Streaming($"{resolved.Address}:{resolved.Port}", pipeline.DeviceName));
        }
        catch (Exception ex)
        {
            StopLocked();
            SetStatus(StreamingStatus.Error($"Error: {ex.Message}", ex.Message));
        }
    }

    private void OnStereoFrameReady(ReadOnlySpan<float> interleavedStereoFrame)
    {
        try
        {
            int length = _packetizer.WritePacket(interleavedStereoFrame, _packetBuffer);
            _udpSender.Send(_packetBuffer.AsSpan(0, length));
            _consecutiveSendErrors = 0;
        }
        catch (SocketException ex)
        {
            int count = Interlocked.Increment(ref _consecutiveSendErrors);
            if (count >= MaxConsecutiveSendErrors)
            {
                OnPipelineFatalError(new InvalidOperationException(
                    $"UDP send failed repeatedly ({ex.SocketErrorCode}). Check Wi-Fi or Windows Firewall for UDP port {_config.TargetPort}.",
                    ex));
            }
        }
        catch (ObjectDisposedException)
        {
            // Expected during clean stop/restart.
        }
        catch (InvalidOperationException)
        {
            // Sender disconnected mid-shutdown.
        }
    }

    private void OnPipelineFatalError(Exception ex)
    {
        _ = Task.Run(async () =>
        {
            await _transitionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed)
                {
                    return;
                }

                StopLocked();
                SetStatus(StreamingStatus.Error($"Error: {ex.Message}", ex.Message));
            }
            finally
            {
                _transitionGate.Release();
            }
        });
    }

    private void OnDefaultRenderDeviceChanged()
    {
        _ = Task.Run(async () =>
        {
            await _transitionGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed ||
                    _config.AudioSourceMode != AudioSourceMode.FollowDefault ||
                    _status.State != StreamingState.Streaming)
                {
                    return;
                }

                await StartLockedAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _transitionGate.Release();
            }
        });
    }

    private void StopLocked()
    {
        _pipeline?.Dispose();
        _pipeline = null;
        _udpSender.Disconnect();
        _consecutiveSendErrors = 0;
    }

    private void SetStatus(StreamingStatus next)
    {
        _status = next;
        StatusChanged?.Invoke(next);
    }

    private static string? GetTargetDisplay(AppConfig config) =>
        config.TryGetTargetEndpoint(out TargetEndpoint? endpoint, out _) && endpoint is not null
            ? endpoint.DisplayText
            : null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _deviceService.DefaultRenderDeviceChanged -= OnDefaultRenderDeviceChanged;

        _transitionGate.Wait();
        try
        {
            StopLocked();
        }
        finally
        {
            _transitionGate.Release();
        }

        _udpSender.Dispose();
        _deviceService.Dispose();
        _transitionGate.Dispose();
    }
}
