using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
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
            if (!TryParseStrictPort(portPart, out port))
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

        if (TryParseStrictIPv4(hostPart, out IPAddress? ip) && ip is not null)
        {
            if (IsDisallowedIPv4(ip, out string? ipReason))
            {
                error = ipReason;
                return false;
            }

            endpoint = new TargetEndpoint(ip.ToString(), port);
            return true;
        }

        // Reject malformed numeric/dot inputs (BSD shorthand, octal, out-of-range octets like 192.168.1.300).
        if (IsAllDigitsOrDots(hostPart))
        {
            error = $"'{hostPart}' is not a valid IPv4 address. Use four decimal octets like 192.168.1.42.";
            return false;
        }

        // Validate RFC 1123 DNS / .local mDNS hostname syntax.
        if (!IsValidHostname(hostPart))
        {
            error = $"'{hostPart}' is not a valid IPv4 address or hostname.";
            return false;
        }

        endpoint = new TargetEndpoint(hostPart, port);
        return true;
    }

    internal static bool TryParseStrictIPv4(string text, out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        string[] parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        Span<byte> octets = stackalloc byte[4];
        for (int i = 0; i < 4; i++)
        {
            string part = parts[i];
            if (part.Length is < 1 or > 3)
            {
                return false;
            }

            // Reject leading zeros (e.g. "0177" octal ambiguity) while allowing "0".
            if (part.Length > 1 && part[0] == '0')
            {
                return false;
            }

            if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out byte value))
            {
                return false;
            }

            octets[i] = value;
        }

        address = new IPAddress(octets);
        return true;
    }

    internal static bool IsDisallowedIPv4(IPAddress ip, out string? reason)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork)
        {
            reason = "Use an IPv4 address (like 192.168.1.42); IPv6 is not supported.";
            return true;
        }

        byte[] bytes = ip.GetAddressBytes();
        if (bytes[0] == 0)
        {
            reason = $"{ip} is not a valid routable iPhone destination address (0.0.0.0/8 is reserved).";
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

        if (bytes[0] >= 240)
        {
            reason = $"{ip} is in a reserved IPv4 range (240.0.0.0/4) and cannot be used as a unicast target.";
            return true;
        }

        if (IsLocalSubnetDirectedBroadcast(bytes))
        {
            reason = $"Subnet broadcast ({ip}) causes Wi-Fi stuttering on iOS. Enter your iPhone's unicast IP instead.";
            return true;
        }

        reason = null;
        return false;
    }

    private static bool TryParseStrictPort(string portPart, out int port)
    {
        port = 0;
        if (portPart.Length is < 1 or > 5)
        {
            return false;
        }

        if (portPart[0] == '0')
        {
            return false;
        }

        if (!int.TryParse(portPart, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
        {
            return false;
        }

        if (parsed is < 1 or > 65535)
        {
            return false;
        }

        port = parsed;
        return true;
    }

    private static bool IsAllDigitsOrDots(string text)
    {
        foreach (char c in text)
        {
            if (c != '.' && !char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return text.Length > 0;
    }

    private static bool IsValidHostname(string host)
    {
        if (host.Length is < 1 or > 253 || host[0] == '.' || host[^1] == '.')
        {
            return false;
        }

        string[] labels = host.Split('.');
        for (int i = 0; i < labels.Length; i++)
        {
            string label = labels[i];
            if (label.Length is < 1 or > 63)
            {
                return false;
            }

            if (label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            bool allDigits = true;
            foreach (char c in label)
            {
                bool isDigit = char.IsAsciiDigit(c);
                bool isValid = isDigit || char.IsAsciiLetter(c) || c == '-';
                if (!isValid)
                {
                    return false;
                }

                if (!isDigit)
                {
                    allDigits = false;
                }
            }

            // RFC 3696 / RFC 1123: rightmost label (TLD or single-label host) cannot be all numeric.
            if (i == labels.Length - 1 && allDigits)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLocalSubnetDirectedBroadcast(byte[] targetBytes)
    {
        try
        {
            uint targetValue = ToUInt32BigEndian(targetBytes);
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                IPInterfaceProperties props;
                try
                {
                    props = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation unicast in props.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                        unicast.IPv4Mask is null)
                    {
                        continue;
                    }

                    uint maskValue = ToUInt32BigEndian(unicast.IPv4Mask.GetAddressBytes());
                    // Only check normal subnets (skip /32 host routes and 0.0.0.0).
                    if (maskValue is 0u or uint.MaxValue)
                    {
                        continue;
                    }

                    uint localValue = ToUInt32BigEndian(unicast.Address.GetAddressBytes());
                    uint broadcastValue = localValue | ~maskValue;
                    if (targetValue == broadcastValue)
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Best-effort local interface inspection.
        }

        return false;
    }

    private static uint ToUInt32BigEndian(byte[] bytes) =>
        ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
}
