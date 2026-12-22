using LanSpeaker.Core;

namespace LanSpeaker.App.Tray;

/// <summary>
/// Minimal native dialog for entering and validating the mobile phone's IPv4 address or .local hostname.
/// </summary>
internal sealed class TargetHostDialog : Form
{
    private readonly TextBox _inputBox;
    private readonly Label _errorLabel;

    public TargetEndpoint? ResultEndpoint { get; private set; }

    public TargetHostDialog(string? currentTargetDisplay)
    {
        Text = "Set Mobile Phone IP / Hostname — lan-speaker";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(420, 175);
        ShowInTaskbar = true;
        TopMost = true;

        var instructionLabel = new Label
        {
            Text = "Enter the IPv4 address shown in VBAN Receptor Lite\nor a hostname such as My-Phone.local. The default port is 6980.",
            Location = new Point(16, 14),
            Size = new Size(388, 38)
        };

        _inputBox = new TextBox
        {
            Text = currentTargetDisplay ?? string.Empty,
            Location = new Point(16, 60),
            Size = new Size(388, 25),
            PlaceholderText = "192.168.1.42"
        };

        _errorLabel = new Label
        {
            ForeColor = Color.FromArgb(185, 28, 28),
            Location = new Point(16, 92),
            Size = new Size(388, 38),
            Text = string.Empty
        };

        var saveButton = new Button
        {
            Text = "Save",
            Location = new Point(242, 134),
            Size = new Size(78, 28)
        };
        saveButton.Click += OnSaveClicked;

        var cancelButton = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Location = new Point(326, 134),
            Size = new Size(78, 28)
        };

        AcceptButton = saveButton;
        CancelButton = cancelButton;

        Controls.Add(instructionLabel);
        Controls.Add(_inputBox);
        Controls.Add(_errorLabel);
        Controls.Add(saveButton);
        Controls.Add(cancelButton);
    }

    private void OnSaveClicked(object? sender, EventArgs e)
    {
        if (!TargetEndpoint.TryParse(
            _inputBox.Text,
            VbanPacketizer.DefaultPort,
            out TargetEndpoint? endpoint,
            out string? error) || endpoint is null)
        {
            _errorLabel.Text = error ?? "Invalid target.";
            _inputBox.Focus();
            _inputBox.SelectAll();
            return;
        }

        ResultEndpoint = endpoint;
        DialogResult = DialogResult.OK;
    }
}
