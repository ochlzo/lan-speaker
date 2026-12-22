using LanSpeaker.Core;
using NAudio.CoreAudioApi;

namespace LanSpeaker.App.Audio;

public sealed record AudioDeviceInfo(string Id, string FriendlyName, bool IsDefault);

/// <summary>
/// Enumerates Windows playback devices and forwards debounced default-playback-device change notifications.
/// </summary>
internal sealed class AudioDeviceService : IDisposable
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notificationClient;
    private readonly object _debounceLock = new();
    private CancellationTokenSource? _debounceCts;
    private int _disposed;

    public event Action? DefaultRenderDeviceChanged;

    public AudioDeviceService()
    {
        _notificationClient = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notificationClient.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    public IReadOnlyList<AudioDeviceInfo> ListActiveRenderDevices()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        string? defaultId = null;
        if (_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out MMDevice? defaultDevice) &&
            defaultDevice is not null)
        {
            using (defaultDevice)
            {
                defaultId = defaultDevice.ID;
            }
        }

        var devices = new List<AudioDeviceInfo>();
        using MMDeviceCollection collection = _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        foreach (MMDevice device in collection)
        {
            using (device)
            {
                devices.Add(new AudioDeviceInfo(
                    device.ID,
                    device.FriendlyName,
                    string.Equals(device.ID, defaultId, StringComparison.OrdinalIgnoreCase)));
            }
        }

        return devices;
    }

    public MMDevice ResolveCaptureDevice(AudioSourceMode mode, string? pinnedDeviceId)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (mode == AudioSourceMode.PinnedDevice)
        {
            if (string.IsNullOrWhiteSpace(pinnedDeviceId))
            {
                throw new InvalidOperationException(
                    "No pinned audio device is selected. Pick a device or switch to Follow Windows Default.");
            }

            MMDevice? pinned = null;
            try
            {
                pinned = _enumerator.GetDevice(pinnedDeviceId);
                if (pinned.State == DeviceState.Active)
                {
                    MMDevice active = pinned;
                    pinned = null;
                    return active;
                }

                throw new InvalidOperationException(
                    "Your pinned audio device is not active right now. Pick another device or switch to Follow Windows Default.");
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "Could not open your pinned audio device. Pick another device or switch to Follow Windows Default.",
                    ex);
            }
            finally
            {
                pinned?.Dispose();
            }
        }

        if (_enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out MMDevice? defaultDevice) &&
            defaultDevice is not null)
        {
            return defaultDevice;
        }

        throw new InvalidOperationException("No active Windows playback device found to capture.");
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || e.Flow != DataFlow.Render || e.Role != Role.Multimedia)
        {
            return;
        }

        CancellationToken token;
        lock (_debounceLock)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, token).ConfigureAwait(false);
                if (Volatile.Read(ref _disposed) == 0 && !token.IsCancellationRequested)
                {
                    DefaultRenderDeviceChanged?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer device change event or service disposal.
            }
            catch (ObjectDisposedException)
            {
                // Defensive guard during disposal.
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }

        _notificationClient.DefaultDeviceChanged -= OnDefaultDeviceChanged;
        _notificationClient.Dispose();
        _enumerator.Dispose();
    }
}
