using System.Net;
using System.Net.Sockets;

namespace LanSpeaker.Core;

/// <summary>
/// Resolves a unicast IPv4 or .local mDNS target and sends pre-built VBAN UDP packets
/// with zero per-packet heap allocations.
/// </summary>
public sealed class UdpVbanSender : IDisposable
{
    // Windows Winsock SIO_UDP_CONNRESET (0x9800000C = -1744830452): disables ICMP Port Unreachable
    // reporting as WSAECONNRESET (10054) on UDP sockets when the iPhone receiver is closed/asleep.
    private const IOControlCode SioUdpConnReset = (IOControlCode)(-1744830452);
    private static readonly byte[] DisableConnResetOption = [0, 0, 0, 0];
    // DSCP Expedited Forwarding (EF = 46 -> TOS 0xB8) hints Wi-Fi WMM Voice priority for low-jitter audio.
    private const int DscpExpeditedForwardingTos = 0xB8;

    private readonly object _sync = new();
    private Socket? _socket;
    private IPEndPoint? _remoteEndPoint;
    private long _connectGeneration;
    private bool _disposed;

    public IPEndPoint? RemoteEndPoint
    {
        get
        {
            lock (_sync)
            {
                return _remoteEndPoint;
            }
        }
    }

    public async Task<IPEndPoint> ConnectAsync(TargetEndpoint target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        if (target.Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "Target port must be between 1 and 65535.");
        }

        long generation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            generation = ++_connectGeneration;
        }

        IPAddress ipAddress = await ResolveIPv4Async(target.Host, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var remoteEndPoint = new IPEndPoint(ipAddress, target.Port);

        var newSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Keep send buffer modest so stale packets never pile up into multi-second latency.
            newSocket.SendBufferSize = 65_536;

            try
            {
                newSocket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, DscpExpeditedForwardingTos);
            }
            catch
            {
                // Best-effort QoS hint; some platforms/policies ignore TOS.
            }

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    newSocket.IOControl(SioUdpConnReset, DisableConnResetOption, null);
                }
                catch
                {
                    // Best-effort protection against ICMP Port Unreachable WSAECONNRESET.
                }
            }

            newSocket.Connect(remoteEndPoint);
        }
        catch
        {
            newSocket.Dispose();
            throw;
        }

        Socket? oldSocket;
        lock (_sync)
        {
            if (_disposed)
            {
                newSocket.Dispose();
                throw new ObjectDisposedException(nameof(UdpVbanSender));
            }

            if (generation != _connectGeneration)
            {
                newSocket.Dispose();
                throw new OperationCanceledException("Connection attempt was superseded by a newer connect or disconnect.");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                newSocket.Dispose();
                throw new OperationCanceledException(cancellationToken);
            }

            oldSocket = _socket;
            _socket = newSocket;
            _remoteEndPoint = remoteEndPoint;
        }

        oldSocket?.Dispose();
        return remoteEndPoint;
    }

    public int Send(ReadOnlySpan<byte> packet)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_socket is null)
            {
                throw new InvalidOperationException("UDP sender is not connected to a target.");
            }

            return _socket.Send(packet, SocketFlags.None);
        }
    }

    public void Disconnect()
    {
        Socket? oldSocket;
        lock (_sync)
        {
            _connectGeneration++;
            oldSocket = _socket;
            _socket = null;
            _remoteEndPoint = null;
        }

        oldSocket?.Dispose();
    }

    public void Dispose()
    {
        Socket? oldSocket;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connectGeneration++;
            oldSocket = _socket;
            _socket = null;
            _remoteEndPoint = null;
        }

        oldSocket?.Dispose();
    }

    private static async Task<IPAddress> ResolveIPv4Async(string host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (TargetEndpoint.TryParseStrictIPv4(host, out IPAddress? parsed) && parsed is not null)
        {
            ValidateUnicastIPv4(parsed);
            return parsed;
        }

        IPAddress[] addresses;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Timed out looking up '{host}' on the local network. Check Wi-Fi or enter the IP shown in VBAN Receptor Lite.");
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(
                $"Could not resolve '{host}' on the local network. Check Wi-Fi or enter the IP shown in VBAN Receptor Lite.",
                ex);
        }

        IPAddress? ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        if (ipv4 is null)
        {
            throw new InvalidOperationException(
                $"'{host}' did not resolve to an IPv4 address. Enter the IPv4 address shown in VBAN Receptor Lite.");
        }

        ValidateUnicastIPv4(ipv4);
        return ipv4;
    }

    private static void ValidateUnicastIPv4(IPAddress ipv4)
    {
        if (TargetEndpoint.IsDisallowedIPv4(ipv4, out string? reason))
        {
            throw new InvalidOperationException(reason ?? $"'{ipv4}' is not a valid unicast IPv4 address.");
        }
    }
}
