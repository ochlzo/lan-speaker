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
    private bool _disposed;

    public event Action? DefaultRenderDeviceChanged;

    public AudioDeviceService()
    {
        _notificationClient = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notificationClient.DefaultDeviceChanged += OnDefaultDeviceChanged;
    }

    public IReadOnlyList<AudioDeviceInfo> ListActiveRenderDevices()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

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
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (mode == AudioSourceMode.PinnedDevice && !string.IsNullOrWhiteSpace(pinnedDeviceId))
        {
            try
            {
                MMDevice pinned = _enumerator.GetDevice(pinnedDeviceId);
                if (pinned.State == DeviceState.Active)
                {
                    return pinned;
                }

                pinned.Dispose();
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
        if (_disposed || e.Flow != DataFlow.Render || e.Role != Role.Multimedia)
        {
            return;
        }

        CancellationTokenSource cts;
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            cts = _debounceCts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, cts.Token).ConfigureAwait(false);
                if (!_disposed)
                {
                    DefaultRenderDeviceChanged?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer device change event.
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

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
