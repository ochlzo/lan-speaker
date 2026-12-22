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
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly object _startCancelLock = new();
    private readonly AppConfigStore _configStore;
    private readonly AudioDeviceService _deviceService;
    private readonly VbanPacketizer _packetizer = new();
    private readonly UdpVbanSender _udpSender = new();
    private readonly byte[] _packetBuffer = new byte[VbanPacketizer.PacketSize];

    private enum StartCancelReason
    {
        None,
        UserPause,
        Superseded
    }

    private CancellationTokenSource? _activeStartCts;
    private StartCancelReason _activeStartCancelReason;
    private WasapiLoopbackPipeline? _pipeline;
    private volatile AppConfig _config;
    private volatile StreamingStatus _status;
    private bool _wantsStreaming;
    private long _sessionId;
    private int _consecutiveSendErrors;
    private int _disposed;

    public AppConfig Config => _config;
    public StreamingStatus Status => _status;
    public string? InitialConfigWarning { get; }

    public event Action<StreamingStatus>? StatusChanged;

    public AudioStreamController(AppConfigStore configStore)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _config = _configStore.Load(out string? loadWarning);
        InitialConfigWarning = loadWarning;
        _status = StreamingStatus.Paused(GetTargetDisplay(_config));

        _deviceService = new AudioDeviceService();
        _deviceService.DefaultRenderDeviceChanged += OnDefaultRenderDeviceChanged;
    }

    public IReadOnlyList<AudioDeviceInfo> ListActiveRenderDevices() =>
        _deviceService.ListActiveRenderDevices();

    public async Task InitializeAsync()
    {
        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            AppConfig cfg = _config;
            if (!string.IsNullOrWhiteSpace(cfg.TargetHost) &&
                !cfg.TryGetTargetEndpoint(out _, out string? validationError))
            {
                _wantsStreaming = false;
                SetStatus(StreamingStatus.Error("Invalid iPhone target", validationError));
                return;
            }

            if (cfg.AutoStartStreaming && cfg.TryGetTargetEndpoint(out _, out _))
            {
                _wantsStreaming = true;
                await StartLockedAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }

            _wantsStreaming = false;
            if (!string.IsNullOrWhiteSpace(InitialConfigWarning))
            {
                SetStatus(StreamingStatus.Error("Config warning", InitialConfigWarning));
            }
            else
            {
                SetStatus(StreamingStatus.Paused(GetTargetDisplay(cfg)));
            }
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (!await TryEnterGateAsync(cancellationToken).ConfigureAwait(false))
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return;
        }

        try
        {
            _wantsStreaming = true;
            await StartLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task PauseAsync()
    {
        CancelActiveStartAttempt(StartCancelReason.UserPause);

        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            _wantsStreaming = false;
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
        bool cancelledActiveStart = CancelActiveStartAttempt(StartCancelReason.UserPause);

        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return;
        }

        try
        {
            if (cancelledActiveStart || _status.State is StreamingState.Streaming or StreamingState.Starting)
            {
                _wantsStreaming = false;
                StopLocked();
                SetStatus(StreamingStatus.Paused(GetTargetDisplay(_config)));
            }
            else
            {
                _wantsStreaming = true;
                await StartLockedAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _transitionGate.Release();
        }
    }

    public async Task UpdateTargetAsync(TargetEndpoint target)
    {
        ArgumentNullException.ThrowIfNull(target);
        CancelActiveStartAttempt(StartCancelReason.Superseded);

        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return;
        }

        try
        {
            bool hadTarget = !string.IsNullOrWhiteSpace(_config.TargetHost);
            AppConfig nextConfig = _config with
            {
                TargetHost = target.Host,
                TargetPort = target.Port
            };

            // Persist before updating in-memory state so disk and memory stay consistent on I/O errors.
            _configStore.Save(nextConfig);
            _config = nextConfig;

            bool shouldStart = _wantsStreaming
                || _status.State is StreamingState.Streaming or StreamingState.Starting or StreamingState.Error
                || (!hadTarget && nextConfig.AutoStartStreaming);

            if (shouldStart)
            {
                _wantsStreaming = true;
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
        CancelActiveStartAttempt(StartCancelReason.Superseded);

        if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return;
        }

        try
        {
            AppConfig nextConfig = _config with
            {
                AudioSourceMode = mode,
                PinnedDeviceId = mode == AudioSourceMode.PinnedDevice ? pinnedDeviceId : null
            };

            // Persist before updating in-memory state so disk and memory stay consistent on I/O errors.
            _configStore.Save(nextConfig);
            _config = nextConfig;

            if (_wantsStreaming || _status.State is StreamingState.Streaming or StreamingState.Starting or StreamingState.Error)
            {
                _wantsStreaming = true;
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

        AppConfig cfg = _config;
        if (!cfg.TryGetTargetEndpoint(out TargetEndpoint? target, out string? validationError) || target is null)
        {
            _wantsStreaming = false;
            if (!string.IsNullOrWhiteSpace(validationError) && !string.IsNullOrWhiteSpace(cfg.TargetHost))
            {
                SetStatus(StreamingStatus.Error("Invalid iPhone target", validationError));
            }
            else
            {
                SetStatus(StreamingStatus.Paused(null));
            }

            return;
        }

        SetStatus(StreamingStatus.Starting(target.DisplayText));

        CancellationTokenSource attemptCts;
        try
        {
            attemptCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token, cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            StopLocked();
            return;
        }

        lock (_startCancelLock)
        {
            _activeStartCts = attemptCts;
            _activeStartCancelReason = StartCancelReason.None;
        }

        MMDevice? captureDevice = null;
        WasapiLoopbackPipeline? pipeline = null;

        try
        {
            IPEndPoint resolved = await _udpSender.ConnectAsync(target, attemptCts.Token).ConfigureAwait(false);
            attemptCts.Token.ThrowIfCancellationRequested();

            captureDevice = _deviceService.ResolveCaptureDevice(cfg.AudioSourceMode, cfg.PinnedDeviceId);

            long sessionId = Interlocked.Increment(ref _sessionId);
            _packetizer.ResetFrameCounter();
            Interlocked.Exchange(ref _consecutiveSendErrors, 0);

            pipeline = new WasapiLoopbackPipeline(
                captureDevice,
                frame => OnStereoFrameReady(sessionId, frame),
                ex => OnPipelineFatalError(sessionId, ex, isDeviceError: true));
            captureDevice = null; // Ownership transferred to pipeline.

            pipeline.Start();
            string activeDeviceName = pipeline.DeviceName;
            _pipeline = pipeline;
            pipeline = null; // Ownership transferred to _pipeline.

            SetStatus(StreamingStatus.Streaming($"{resolved.Address}:{resolved.Port}", activeDeviceName));
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0 || _shutdownCts.IsCancellationRequested)
        {
            pipeline?.Dispose();
            captureDevice?.Dispose();
            StopLocked();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            pipeline?.Dispose();
            captureDevice?.Dispose();
            StopLocked();

            StartCancelReason reason;
            lock (_startCancelLock)
            {
                reason = _activeStartCancelReason;
            }

            // Leave _wantsStreaming intact when superseded by UpdateTargetAsync / UpdateAudioSourceAsync
            // so the incoming update connects immediately instead of dropping to Paused.
            if (reason != StartCancelReason.Superseded)
            {
                _wantsStreaming = false;
                SetStatus(StreamingStatus.Paused(GetTargetDisplay(_config)));
            }
        }
        catch (OperationCanceledException)
        {
            pipeline?.Dispose();
            captureDevice?.Dispose();
            _wantsStreaming = false;
            StopLocked();
            SetStatus(StreamingStatus.Paused(GetTargetDisplay(_config)));
            throw;
        }
        catch (Exception ex)
        {
            pipeline?.Dispose();
            captureDevice?.Dispose();
            StopLocked();
            SetStatus(StreamingStatus.Error("Streaming error", ex.Message));
        }
        finally
        {
            lock (_startCancelLock)
            {
                if (ReferenceEquals(_activeStartCts, attemptCts))
                {
                    _activeStartCts = null;
                    _activeStartCancelReason = StartCancelReason.None;
                }
            }

            attemptCts.Dispose();
        }
    }

    private void OnStereoFrameReady(long sessionId, ReadOnlySpan<float> interleavedStereoFrame)
    {
        if (Volatile.Read(ref _sessionId) != sessionId)
        {
            return;
        }

        try
        {
            int length = _packetizer.WritePacket(interleavedStereoFrame, _packetBuffer);
            _udpSender.Send(_packetBuffer.AsSpan(0, length));
            Interlocked.Exchange(ref _consecutiveSendErrors, 0);
        }
        catch (SocketException ex)
        {
            int count = Interlocked.Increment(ref _consecutiveSendErrors);
            if (count == MaxConsecutiveSendErrors)
            {
                OnPipelineFatalError(
                    sessionId,
                    new InvalidOperationException(
                        $"UDP send failed repeatedly ({ex.SocketErrorCode}). Check Wi-Fi or Windows Firewall for UDP port {_config.TargetPort}.",
                        ex),
                    isDeviceError: false);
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

    private void OnPipelineFatalError(long sessionId, Exception ex, bool isDeviceError)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _sessionId) != sessionId)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
            {
                return;
            }

            try
            {
                if (Volatile.Read(ref _sessionId) != sessionId)
                {
                    return;
                }

                // Keep _wantsStreaming true on audio device loss so FollowDefault recovers when
                // Windows finishes switching to the next default playback device.
                if (!isDeviceError)
                {
                    _wantsStreaming = false;
                }

                StopLocked();
                SetStatus(StreamingStatus.Error(
                    isDeviceError ? "Audio device error" : "Network send error",
                    ex.Message));
            }
            finally
            {
                _transitionGate.Release();
            }
        });
    }

    private void OnDefaultRenderDeviceChanged()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            if (!await TryEnterGateAsync(CancellationToken.None).ConfigureAwait(false))
            {
                return;
            }

            try
            {
                if (_config.AudioSourceMode != AudioSourceMode.FollowDefault || !_wantsStreaming)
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

    private async Task<bool> TryEnterGateAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                _shutdownCts.Token,
                cancellationToken);
            await _transitionGate.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0 || _shutdownCts.IsCancellationRequested)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }

        if (Volatile.Read(ref _disposed) != 0)
        {
            try
            {
                _transitionGate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Gate already disposed during shutdown.
            }

            return false;
        }

        return true;
    }

    private bool CancelActiveStartAttempt(StartCancelReason reason)
    {
        lock (_startCancelLock)
        {
            if (_activeStartCts is null)
            {
                return false;
            }

            if (_activeStartCts.IsCancellationRequested)
            {
                if (reason == StartCancelReason.UserPause)
                {
                    _activeStartCancelReason = StartCancelReason.UserPause;
                }

                return false;
            }

            _activeStartCancelReason = reason;
            try
            {
                _activeStartCts.Cancel();
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    private void StopLocked()
    {
        Interlocked.Increment(ref _sessionId);
        _pipeline?.Dispose();
        _pipeline = null;
        _udpSender.Disconnect();
        Interlocked.Exchange(ref _consecutiveSendErrors, 0);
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
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _deviceService.DefaultRenderDeviceChanged -= OnDefaultRenderDeviceChanged;

        try
        {
            _shutdownCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore.
        }

        CancelActiveStartAttempt(StartCancelReason.UserPause);

        _transitionGate.Wait();
        try
        {
            _wantsStreaming = false;
            StopLocked();
        }
        finally
        {
            _transitionGate.Release();
        }

        _udpSender.Dispose();
        _deviceService.Dispose();
        _shutdownCts.Dispose();
        _transitionGate.Dispose();
    }
}
