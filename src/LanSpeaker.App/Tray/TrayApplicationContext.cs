using LanSpeaker.App.Audio;
using LanSpeaker.Core;

namespace LanSpeaker.App.Tray;

/// <summary>
/// Owns the Windows system-tray icon, context menu, and user interactions,
/// delegating all audio and networking state to AudioStreamController.
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly SynchronizationContext _uiContext;
    private readonly AudioStreamController _controller;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;

    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _detailItem;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _setTargetItem;
    private readonly ToolStripMenuItem _audioSourceMenu;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _quitItem;

    private readonly Dictionary<StreamingState, Icon> _icons;
    private bool _dialogOpen;
    private bool _disposed;

    public TrayApplicationContext(AudioStreamController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _icons = new Dictionary<StreamingState, Icon>
        {
            [StreamingState.Paused] = TrayIconFactory.CreateStatusIcon(StreamingState.Paused),
            [StreamingState.Starting] = TrayIconFactory.CreateStatusIcon(StreamingState.Starting),
            [StreamingState.Streaming] = TrayIconFactory.CreateStatusIcon(StreamingState.Streaming),
            [StreamingState.Error] = TrayIconFactory.CreateStatusIcon(StreamingState.Error)
        };

        _statusItem = new ToolStripMenuItem("lan-speaker") { Enabled = false };
        _detailItem = new ToolStripMenuItem("") { Enabled = false, Visible = false };
        _toggleItem = new ToolStripMenuItem("Start Streaming", null, (_, _) => RunUiAsync(OnToggleClickedAsync));
        _setTargetItem = new ToolStripMenuItem("Set iPhone IP / Hostname...", null, (_, _) => RunUiAsync(PromptForTargetAsync));
        _audioSourceMenu = new ToolStripMenuItem("Audio Source");
        _startupItem = new ToolStripMenuItem("Start with Windows", null, OnToggleStartupClicked)
        {
            CheckOnClick = false,
            Checked = StartupManager.IsEnabled()
        };
        _quitItem = new ToolStripMenuItem("Quit", null, (_, _) => ExitThread());

        _menu = new ContextMenuStrip();
        _menu.Opening += (_, _) => RebuildAudioSourceMenu();
        _menu.Items.AddRange(
        [
            _statusItem,
            _detailItem,
            new ToolStripSeparator(),
            _toggleItem,
            _setTargetItem,
            _audioSourceMenu,
            _startupItem,
            new ToolStripSeparator(),
            _quitItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _icons[StreamingState.Paused],
            Text = "lan-speaker",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.MouseUp += OnNotifyIconMouseUp;

        _controller.StatusChanged += OnStatusChanged;
        ApplyStatus(_controller.Status);

        RunUiAsync(InitializeAsync);
    }

    private async Task InitializeAsync()
    {
        await _controller.InitializeAsync();

        if (string.IsNullOrWhiteSpace(_controller.Config.TargetHost))
        {
            _notifyIcon.ShowBalloonTip(
                4000,
                "lan-speaker",
                "Enter your iPhone's IP from VBAN Receptor Lite to start streaming.",
                ToolTipIcon.Info);

            await PromptForTargetAsync();
        }
    }

    private void OnNotifyIconMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_controller.Config.TargetHost))
        {
            RunUiAsync(PromptForTargetAsync);
        }
        else
        {
            RunUiAsync(OnToggleClickedAsync);
        }
    }

    private Task OnToggleClickedAsync() => _controller.ToggleAsync();

    private async Task PromptForTargetAsync()
    {
        if (_dialogOpen || _disposed)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            string? current = _controller.Config.TryGetTargetEndpoint(out TargetEndpoint? ep, out _) && ep is not null
                ? ep.DisplayText
                : _controller.Config.TargetHost;

            using var dialog = new TargetHostDialog(current);
            if (dialog.ShowDialog() == DialogResult.OK && dialog.ResultEndpoint is not null)
            {
                await _controller.UpdateTargetAsync(dialog.ResultEndpoint);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void RebuildAudioSourceMenu()
    {
        _audioSourceMenu.DropDownItems.Clear();

        AppConfig cfg = _controller.Config;
        var followDefaultItem = new ToolStripMenuItem("Follow Windows Default")
        {
            Checked = cfg.AudioSourceMode == AudioSourceMode.FollowDefault
        };
        followDefaultItem.Click += (_, _) =>
            RunUiAsync(() => _controller.UpdateAudioSourceAsync(AudioSourceMode.FollowDefault, null));
        _audioSourceMenu.DropDownItems.Add(followDefaultItem);

        IReadOnlyList<AudioDeviceInfo> devices;
        try
        {
            devices = _controller.ListActiveRenderDevices();
        }
        catch
        {
            devices = Array.Empty<AudioDeviceInfo>();
        }

        if (devices.Count == 0)
        {
            return;
        }

        _audioSourceMenu.DropDownItems.Add(new ToolStripSeparator());

        foreach (AudioDeviceInfo device in devices)
        {
            string label = device.IsDefault
                ? $"{device.FriendlyName} (Default)"
                : device.FriendlyName;

            bool isPinned = cfg.AudioSourceMode == AudioSourceMode.PinnedDevice
                && string.Equals(cfg.PinnedDeviceId, device.Id, StringComparison.OrdinalIgnoreCase);

            var item = new ToolStripMenuItem(label) { Checked = isPinned };
            string capturedId = device.Id;
            item.Click += (_, _) =>
                RunUiAsync(() => _controller.UpdateAudioSourceAsync(AudioSourceMode.PinnedDevice, capturedId));

            _audioSourceMenu.DropDownItems.Add(item);
        }
    }

    private void OnToggleStartupClicked(object? sender, EventArgs e)
    {
        try
        {
            bool next = !StartupManager.IsEnabled();
            StartupManager.SetEnabled(next);
            _startupItem.Checked = next;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Could not update Windows Startup setting:\n{ex.Message}",
                "lan-speaker",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnStatusChanged(StreamingStatus status)
    {
        if (_disposed)
        {
            return;
        }

        _uiContext.Post(_ =>
        {
            if (!_disposed)
            {
                ApplyStatus(status);
            }
        }, null);
    }

    private void ApplyStatus(StreamingStatus status)
    {
        _notifyIcon.Icon = _icons[status.State];
        _notifyIcon.Text = TruncateTrayTooltip($"lan-speaker: {status.Summary}");

        _statusItem.Text = status.Summary;

        if (!string.IsNullOrWhiteSpace(status.ActiveDeviceName))
        {
            _detailItem.Text = $"Source: {status.ActiveDeviceName}";
            _detailItem.Visible = true;
        }
        else if (!string.IsNullOrWhiteSpace(status.ErrorDetail) &&
                 !string.Equals(status.ErrorDetail, status.Summary, StringComparison.Ordinal))
        {
            _detailItem.Text = status.ErrorDetail;
            _detailItem.Visible = true;
        }
        else
        {
            _detailItem.Visible = false;
        }

        _toggleItem.Text = status.State switch
        {
            StreamingState.Streaming => "Pause Streaming",
            StreamingState.Starting => "Cancel / Pause",
            StreamingState.Error => "Retry Streaming",
            _ => "Start Streaming"
        };
    }

    private static string TruncateTrayTooltip(string text)
    {
        // WinForms NotifyIcon.Text throws ArgumentOutOfRangeException above 63 characters.
        const int maxLength = 63;
        return text.Length <= maxLength ? text : string.Concat(text.AsSpan(0, maxLength - 1), "…");
    }

    private void RunUiAsync(Func<Task> action)
    {
        _ = RunSafeAsync(action);
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            if (!_disposed)
            {
                ApplyStatus(StreamingStatus.Error($"Error: {ex.Message}", ex.Message));
            }
        }
    }

    protected override void ExitThreadCore()
    {
        Cleanup();
        base.ExitThreadCore();
    }

    private void Cleanup()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _controller.StatusChanged -= OnStatusChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _controller.Dispose();

        foreach (Icon icon in _icons.Values)
        {
            icon.Dispose();
        }
    }
}
