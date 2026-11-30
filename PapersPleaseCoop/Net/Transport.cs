using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using PapersPleaseCoop.Steam;

namespace PapersPleaseCoop.Net;

internal interface ITransport : IDisposable
{
    string Kind { get; }
    void Send(ulong peer, byte[] data, int len, bool reliable);
    bool TryReceive(out ulong peer, out byte[] data);
    /// Called a few times per second; Steam uses it to accept P2P sessions from lobby members.
    void Maintain(IEnumerable<ulong> expectedPeers);
}

internal sealed class SteamTransport : ITransport
{
    public string Kind => "Steam";
    public void Send(ulong peer, byte[] data, int len, bool reliable) => SteamApi.Send(peer, data, len, reliable);
    public bool TryReceive(out ulong peer, out byte[] data) => SteamApi.TryRead(out peer, out data);
    public void Maintain(IEnumerable<ulong> expectedPeers) { foreach (var p in expectedPeers) SteamApi.Accept(p); }
    public void Dispose() { }
}

/// Debug transport for two copies on one PC. Binds to 127.0.0.1 only (no firewall prompt, not reachable from outside).
internal sealed class UdpTransport : ITransport
{
    public const ulong HostPeerId = 1;
    public string Kind => "UDP (local test)";

    readonly UdpClient udp;
    readonly bool isHost;
    readonly IPEndPoint hostEp;
    readonly Dictionary<ulong, IPEndPoint> byId = new();
    readonly Dictionary<string, ulong> byEp = new();
    ulong nextId = 1000;

    UdpTransport(UdpClient udp, bool isHost, IPEndPoint hostEp)
    {
        this.udp = udp; this.isHost = isHost; this.hostEp = hostEp;
        udp.Client.Blocking = false;
        // Windows: ignore ICMP "port unreachable" resets so a missing host doesn't kill the socket.
        try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); } catch { }
    }

    public static UdpTransport Host(int port) => new(new UdpClient(new IPEndPoint(IPAddress.Loopback, port)), true, null);
    public static UdpTransport Join(int port) => new(new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)), false, new IPEndPoint(IPAddress.Loopback, port));

    public void Send(ulong peer, byte[] data, int len, bool reliable)
    {
        IPEndPoint ep = isHost ? (byId.TryGetValue(peer, out var e) ? e : null) : hostEp;
        if (ep == null) return;
        try { udp.Send(data, len, ep); } catch (SocketException) { }
    }

    public bool TryReceive(out ulong peer, out byte[] data)
    {
        peer = 0; data = null;
        try
        {
            if (udp.Available <= 0) return false;
            IPEndPoint from = null;
            data = udp.Receive(ref from);
            if (!isHost) { peer = HostPeerId; return true; }
            string key = from.ToString();
            if (!byEp.TryGetValue(key, out peer)) { peer = nextId++; byEp[key] = peer; byId[peer] = from; }
            return true;
        }
        catch (SocketException) { return false; }
    }

    public void Maintain(IEnumerable<ulong> expectedPeers) { }
    public void Dispose() => udp.Dispose();
}
