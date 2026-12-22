using LanSpeaker.Core;

namespace LanSpeaker.App.Tray;

internal static class TrayIconFactory
{
    public static Icon CreateStatusIcon(StreamingState state)
    {
        string resource = state switch
        {
            StreamingState.Streaming => "Buddy.ico",
            StreamingState.Starting => "Starting.ico",
            StreamingState.Paused => "Paused.ico",
            StreamingState.Error => "Error.ico",
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null)
        };

        using var stream = typeof(TrayIconFactory).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing tray icon resource '{resource}'.");

        // Select the hand-drawn frame for the system tray's current DPI.
        return new Icon(stream, SystemInformation.SmallIconSize);
    }
}
