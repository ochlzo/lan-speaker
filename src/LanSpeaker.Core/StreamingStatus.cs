namespace LanSpeaker.Core;

public enum StreamingState
{
    Paused,
    Starting,
    Streaming,
    Error
}

/// <summary>
/// Explicit, immutable state snapshot for the streaming session so UI and controller
/// never disagree on whether audio is active or faulted.
/// </summary>
public sealed record StreamingStatus(
    StreamingState State,
    string Summary,
    string? ResolvedEndpoint = null,
    string? ActiveDeviceName = null,
    string? ErrorDetail = null)
{
    public static StreamingStatus Paused(string? targetDisplay = null) =>
        new(
            StreamingState.Paused,
            string.IsNullOrWhiteSpace(targetDisplay)
                ? "Paused — No phone address set"
                : $"Paused ({targetDisplay})");

    public static StreamingStatus Starting(string targetDisplay) =>
        new(
            StreamingState.Starting,
            $"Connecting to {targetDisplay}...");

    public static StreamingStatus Streaming(string resolvedEndpoint, string activeDeviceName) =>
        new(
            StreamingState.Streaming,
            $"Streaming → {resolvedEndpoint}",
            ResolvedEndpoint: resolvedEndpoint,
            ActiveDeviceName: activeDeviceName);

    public static StreamingStatus Error(string summary, string? detail = null) =>
        new(
            StreamingState.Error,
            summary,
            ErrorDetail: detail ?? summary);
}
