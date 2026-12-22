using System.Net;
using System.Net.Sockets;

namespace LanSpeaker.Core;

/// <summary>
/// Resolves a unicast IPv4 or .local mDNS target and sends pre-built VBAN UDP packets
/// with zero per-packet heap allocations.
/// </summary>
public sealed class UdpVbanSender : IDisposable
{
    private readonly object _sync = new();
    private Socket? _socket;
    private bool _disposed;

    public IPEndPoint? RemoteEndPoint { get; private set; }

    public async Task<IPEndPoint> ConnectAsync(TargetEndpoint target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);

        IPAddress ipAddress = await ResolveIPv4Async(target.Host, cancellationToken).ConfigureAwait(false);
        var remoteEndPoint = new IPEndPoint(ipAddress, target.Port);

        var newSocket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Keep send buffer modest so stale packets never pile up into multi-second latency.
            newSocket.SendBufferSize = 65_536;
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

            oldSocket = _socket;
            _socket = newSocket;
            RemoteEndPoint = remoteEndPoint;
        }

        oldSocket?.Dispose();
        return remoteEndPoint;
    }

    public int Send(ReadOnlySpan<byte> packet)
    {
        Socket? socket;
        lock (_sync)
        {
            socket = _socket;
        }

        if (socket is null)
        {
            throw new InvalidOperationException("UDP sender is not connected to a target.");
        }

        return socket.Send(packet, SocketFlags.None);
    }

    public void Disconnect()
    {
        Socket? oldSocket;
        lock (_sync)
        {
            oldSocket = _socket;
            _socket = null;
            RemoteEndPoint = null;
        }

        oldSocket?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
    }

    private static async Task<IPAddress> ResolveIPv4Async(string host, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(host, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
        {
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

        return ipv4;
    }
}
