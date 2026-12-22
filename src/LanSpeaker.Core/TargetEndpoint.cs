using System.Net;
using System.Net.Sockets;

namespace LanSpeaker.Core;

/// <summary>
/// Validated unicast iPhone destination (IPv4 address or LAN/.local hostname + UDP port).
/// </summary>
public sealed record TargetEndpoint(string Host, int Port)
{
    public string DisplayText => Port == VbanPacketizer.DefaultPort ? Host : $"{Host}:{Port}";

    public static bool TryParse(
        string? rawInput,
        int defaultPort,
        out TargetEndpoint? endpoint,
        out string? error)
    {
        endpoint = null;
        error = null;

        if (defaultPort is < 1 or > 65535)
        {
            error = "Port must be between 1 and 65535.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(rawInput))
        {
            error = "Enter your iPhone's local IP address (shown in VBAN Receptor Lite) or its .local hostname.";
            return false;
        }

        string trimmed = rawInput.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal) || trimmed.Contains('/') || trimmed.Contains('\\'))
        {
            error = "Enter only a host or IP (for example 192.168.1.42 or My-iPhone.local), without http:// or paths.";
            return false;
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            error = "Target host must not contain spaces.";
            return false;
        }

        // Reject raw IPv6 literals cleanly (VBAN Receptor Lite listens on IPv4 UDP).
        if (trimmed.Count(c => c == ':') > 1 || trimmed.StartsWith('['))
        {
            error = "Use an IPv4 address (like 192.168.1.42) or .local hostname; IPv6 is not supported for VBAN.";
            return false;
        }

        string hostPart = trimmed;
        int port = defaultPort;

        int colonIndex = trimmed.IndexOf(':');
        if (colonIndex >= 0)
        {
            hostPart = trimmed[..colonIndex];
            string portPart = trimmed[(colonIndex + 1)..];
            if (!int.TryParse(portPart, out port) || port is < 1 or > 65535)
            {
                error = "Port must be a number between 1 and 65535 (default is 6980).";
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(hostPart))
        {
            error = "Host name or IPv4 address cannot be empty.";
            return false;
        }

        if (IPAddress.TryParse(hostPart, out var ip))
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork)
            {
                error = "Use an IPv4 address (like 192.168.1.42); IPv6 is not supported.";
                return false;
            }

            if (IsDisallowedBroadcastOrMulticast(ip, out string? ipReason))
            {
                error = ipReason;
                return false;
            }

            endpoint = new TargetEndpoint(ip.ToString(), port);
            return true;
        }

        // Validate DNS / .local mDNS hostname syntax.
        if (Uri.CheckHostName(hostPart) != UriHostNameType.Dns)
        {
            error = $"'{hostPart}' is not a valid IPv4 address or hostname.";
            return false;
        }

        endpoint = new TargetEndpoint(hostPart, port);
        return true;
    }

    private static bool IsDisallowedBroadcastOrMulticast(IPAddress ip, out string? reason)
    {
        byte[] bytes = ip.GetAddressBytes();
        if (bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0 && bytes[3] == 0)
        {
            reason = "0.0.0.0 is not a valid iPhone destination address.";
            return true;
        }

        if (bytes[0] == 255 && bytes[1] == 255 && bytes[2] == 255 && bytes[3] == 255)
        {
            reason = "Broadcast (255.255.255.255) causes Wi-Fi stuttering on iOS. Enter your iPhone's unicast IP instead.";
            return true;
        }

        if (bytes[0] is >= 224 and <= 239)
        {
            reason = "Multicast addresses cause Wi-Fi stuttering on iOS. Enter your iPhone's unicast IP instead.";
            return true;
        }

        reason = null;
        return false;
    }
}
