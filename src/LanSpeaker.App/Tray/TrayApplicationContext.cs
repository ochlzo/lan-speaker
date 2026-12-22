using LanSpeaker.App.Audio;
using LanSpeaker.Core;

namespace LanSpeaker.App.Tray;

/// <summary>
/// Owns the Windows system-tray icon, context menu, and user interactions,
/// delegating all audio and networking state to AudioStreamController.
/// Caller (<see cref="Program"/>) owns the controller lifetime.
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
    private TargetHostDialog? _activeDialog;
    private bool _modalOpen;
    private int _disposed;

    public TrayApplicationContext(AudioStreamController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));

        // Install a single WindowsFormsSynchronizationContext explicitly so _uiContext and
        // WinForms controls/async continuations all share the same UI context.
        if (SynchronizationContext.Current is null)
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }

        _uiContext = SynchronizationContext.Current!;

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
        _setTargetItem = new ToolStripMenuItem("Set Mobile Phone IP / Hostname...", null, (_, _) => RunUiAsync(PromptForTargetAsync));
        _audioSourceMenu = new ToolStripMenuItem("Audio Source");
        _startupItem = new ToolStripMenuItem("Start with Windows", null, OnToggleStartupClicked)
        {
            CheckOnClick = false,
            Checked = StartupManager.IsEnabled()
        };
        _quitItem = new ToolStripMenuItem("Quit", null, (_, _) => ExitThread());

        _menu = new ContextMenuStrip();
        _menu.Opening += OnMenuOpening;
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

        // Defer startup initialization (and any first-run modal prompt) until Application.Run()
        // has entered the message loop so Quit/ExitThread always exits cleanly.
        Application.Idle += OnFirstApplicationIdle;
    }

    private void OnFirstApplicationIdle(object? sender, EventArgs e)
    {
        Application.Idle -= OnFirstApplicationIdle;
        if (Volatile.Read(ref _disposed) == 0)
        {
            RunUiAsync(InitializeAsync);
        }
    }

    private async Task InitializeAsync()
    {
        await _controller.InitializeAsync();

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_controller.Config.TargetHost))
        {
            string tipText = string.IsNullOrWhiteSpace(_controller.InitialConfigWarning)
                ? "Enter the IP address shown in VBAN Receptor Lite on your phone."
                : _controller.InitialConfigWarning;

            _notifyIcon.ShowBalloonTip(
                4000,
                "lan-speaker",
                tipText,
                string.IsNullOrWhiteSpace(_controller.InitialConfigWarning) ? ToolTipIcon.Info : ToolTipIcon.Warning);

            await PromptForTargetAsync();
        }
    }

    private void OnMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            e.Cancel = true;
            return;
        }

        _startupItem.Checked = StartupManager.IsEnabled();
        SetMenuActionsEnabled(!_modalOpen);
        RebuildAudioSourceMenu();
    }

    private void OnNotifyIconMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (_activeDialog is { IsDisposed: false })
        {
            _activeDialog.Activate();
            return;
        }

        if (_modalOpen)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_controller.Config.TargetHost))
        {
            RunUiAsync(PromptForTargetAsync);
        }
        else
        {
            RunUiAsync(() => _controller.ToggleAsync());
        }
    }

    private Task OnToggleClickedAsync()
    {
        if (_modalOpen || Volatile.Read(ref _disposed) != 0)
        {
            return Task.CompletedTask;
        }

        return _controller.Status.State is StreamingState.Streaming or StreamingState.Starting
            ? _controller.PauseAsync()
            : _controller.StartAsync();
    }

    private async Task PromptForTargetAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (_activeDialog is { IsDisposed: false })
        {
            _activeDialog.Activate();
            return;
        }

        if (_modalOpen)
        {
            return;
        }

        _modalOpen = true;
        SetMenuActionsEnabled(false);

        TargetEndpoint? chosenEndpoint = null;
        try
        {
            string? current = _controller.Config.TryGetTargetEndpoint(out TargetEndpoint? ep, out _) && ep is not null
                ? ep.DisplayText
                : _controller.Config.TargetHost;

            using var dialog = new TargetHostDialog(current);
            _activeDialog = dialog;
            if (dialog.ShowDialog() == DialogResult.OK && dialog.ResultEndpoint is not null)
            {
                chosenEndpoint = dialog.ResultEndpoint;
            }
        }
        finally
        {
            _activeDialog = null;
            _modalOpen = false;
            if (Volatile.Read(ref _disposed) == 0)
            {
                SetMenuActionsEnabled(true);
            }
        }

        if (chosenEndpoint is not null && Volatile.Read(ref _disposed) == 0)
        {
            await _controller.UpdateTargetAsync(chosenEndpoint);
        }
    }

    private void RebuildAudioSourceMenu()
    {
        DisposeDropDownItems(_audioSourceMenu.DropDownItems);

        AppConfig cfg = _controller.Config;
        var followDefaultItem = new ToolStripMenuItem("Follow Windows Default")
        {
            Checked = cfg.AudioSourceMode == AudioSourceMode.FollowDefault,
            Enabled = !_modalOpen
        };
        followDefaultItem.Click += (_, _) =>
        {
            if (!_modalOpen && Volatile.Read(ref _disposed) == 0)
            {
                RunUiAsync(() => _controller.UpdateAudioSourceAsync(AudioSourceMode.FollowDefault, null));
            }
        };
        _audioSourceMenu.DropDownItems.Add(followDefaultItem);

        IReadOnlyList<AudioDeviceInfo> devices;
        bool enumerationFailed = false;
        try
        {
            devices = _controller.ListActiveRenderDevices();
        }
        catch
        {
            devices = Array.Empty<AudioDeviceInfo>();
            enumerationFailed = true;
        }

        if (enumerationFailed)
        {
            _audioSourceMenu.DropDownItems.Add(new ToolStripSeparator());
            _audioSourceMenu.DropDownItems.Add(new ToolStripMenuItem("Could not list audio devices") { Enabled = false });
            return;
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

            var item = new ToolStripMenuItem(label)
            {
                Checked = isPinned,
                Enabled = !_modalOpen
            };
            string capturedId = device.Id;
            item.Click += (_, _) =>
            {
                if (!_modalOpen && Volatile.Read(ref _disposed) == 0)
                {
                    RunUiAsync(() => _controller.UpdateAudioSourceAsync(AudioSourceMode.PinnedDevice, capturedId));
                }
            };

            _audioSourceMenu.DropDownItems.Add(item);
        }
    }

    private static void DisposeDropDownItems(ToolStripItemCollection items)
    {
        while (items.Count > 0)
        {
            ToolStripItem item = items[0];
            items.RemoveAt(0);
            item.Dispose();
        }
    }

    private void OnToggleStartupClicked(object? sender, EventArgs e)
    {
        if (_modalOpen || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            bool next = !StartupManager.IsEnabled();
            StartupManager.SetEnabled(next);
            _startupItem.Checked = next;
        }
        catch (Exception ex)
        {
            _modalOpen = true;
            SetMenuActionsEnabled(false);
            try
            {
                MessageBox.Show(
                    $"Could not update Windows Startup setting:\n{ex.Message}",
                    "lan-speaker",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
            finally
            {
                _modalOpen = false;
                if (Volatile.Read(ref _disposed) == 0)
                {
                    SetMenuActionsEnabled(true);
                }
            }
        }
    }

    private void SetMenuActionsEnabled(bool enabled)
    {
        _toggleItem.Enabled = enabled;
        _setTargetItem.Enabled = enabled;
        _audioSourceMenu.Enabled = enabled;
        _startupItem.Enabled = enabled;
    }

    private void OnStatusChanged(StreamingStatus status)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _uiContext.Post(_ =>
            {
                if (Volatile.Read(ref _disposed) == 0)
                {
                    ApplyStatus(status);
                }
            }, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Expected if shutdown tears down the synchronization context concurrently.
        }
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

    internal static string TruncateTrayTooltip(string text)
    {
        // Keep tray tooltip concise (modern .NET WinForms allows up to 127 chars; legacy limit was 63).
        const int maxLength = 63;
        if (text.Length <= maxLength)
        {
            return text;
        }

        int cut = maxLength - 1;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return string.Concat(text.AsSpan(0, cut), "…");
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
            // Never desync tray icon/menu from AudioStreamController.Status; surface the error
            // via balloon notification and re-sync the UI to the controller's authoritative state.
            if (Volatile.Read(ref _disposed) == 0)
            {
                string message = string.IsNullOrWhiteSpace(ex.Message)
                    ? "An unexpected error occurred."
                    : ex.Message;

                _notifyIcon.ShowBalloonTip(
                    4000,
                    "lan-speaker",
                    message,
                    ToolTipIcon.Error);
                ApplyStatus(_controller.Status);
            }
        }
    }

    protected override void ExitThreadCore()
    {
        Cleanup();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Cleanup();
        }

        base.Dispose(disposing);
    }

    private void Cleanup()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Application.Idle -= OnFirstApplicationIdle;
        _controller.StatusChanged -= OnStatusChanged;
        _menu.Opening -= OnMenuOpening;
        _notifyIcon.MouseUp -= OnNotifyIconMouseUp;

        if (_activeDialog is { IsDisposed: false } openDialog)
        {
            try
            {
                openDialog.DialogResult = DialogResult.Cancel;
                openDialog.Close();
            }
            catch
            {
                // Ignore if already closing.
            }
        }

        DisposeDropDownItems(_audioSourceMenu.DropDownItems);

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();

        foreach (Icon icon in _icons.Values)
        {
            icon.Dispose();
        }
    }
}
