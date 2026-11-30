using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PapersPleaseCoop.Net;

internal struct CursorState
{
    public float X, Y;      // game world coordinates (same space as app.ent.Pointer.worldPos)
    public bool Down;
    public bool Valid;
}

internal sealed class PlayerInfo
{
    public byte Slot;
    public string Name = "";
    public CursorState Cursor;
    public double LastCursorTime;
}

/// Star topology: the host owns the roster and relays every cursor to every guest.
/// Slots: 0 = host, 1..2 = guests (matches the game's 3 pointer slots).
internal sealed class Session : IDisposable
{
    public const int MaxPlayers = 3;
    const byte Magic = 0x50, Version = 3;
    const byte T_Hello = 1, T_Welcome = 2, T_Roster = 3, T_Cursor = 4, T_Cursors = 5, T_Bye = 6, T_Full = 7;
    const double Timeout = 8.0, SendInterval = 1.0 / 30.0;

    public enum RoleKind { Host, Guest }
    public RoleKind Role { get; }
    public ITransport Transport { get; }
    public string Status { get; private set; } = "";
    public bool Connected { get; private set; }
    public bool Ended { get; private set; }
    public byte MySlot { get; private set; } = 255;
    public readonly PlayerInfo[] Players = new PlayerInfo[MaxPlayers];

    readonly string myName;
    readonly ulong hostPeer;                       // guest only
    readonly Dictionary<ulong, byte> peerSlot = new(); // host only
    readonly Dictionary<ulong, double> lastHeard = new();
    readonly Action<string> log;
    double now, lastSend, lastHello, lastMaintain, hostLastHeard;
    uint seq, lastSeqFromHost;
    readonly Dictionary<ulong, uint> lastSeqFromPeer = new();
    public Func<IEnumerable<ulong>> ExpectedPeers = () => System.Array.Empty<ulong>();

    Session(RoleKind role, ITransport t, string name, ulong hostPeer, Action<string> log)
    {
        Role = role; Transport = t; myName = name; this.hostPeer = hostPeer; this.log = log;
    }

    public static Session StartHost(ITransport t, string name, Action<string> log)
    {
        var s = new Session(RoleKind.Host, t, name, 0, log);
        s.MySlot = 0;
        s.Players[0] = new PlayerInfo { Slot = 0, Name = name };
        s.Connected = true;
        s.Status = "Hosting";
        return s;
    }

    public static Session StartGuest(ITransport t, string name, ulong hostPeer, Action<string> log)
    {
        var s = new Session(RoleKind.Guest, t, name, hostPeer, log);
        s.Status = "Connecting to host...";
        return s;
    }

    public int PlayerCount { get { int n = 0; foreach (var p in Players) if (p != null) n++; return n; } }

    // --- hooks for the lockstep layer ---
    public Action<ulong, byte, BinaryReader> Extra;
    public ulong HostPeer => hostPeer;
    public IEnumerable<KeyValuePair<ulong, byte>> GuestPeers => peerSlot;
    public byte SlotOfPeer(ulong peer) => peerSlot.TryGetValue(peer, out var s) ? s : (byte)255;

    public void SendPacket(ulong peer, byte type, Action<BinaryWriter> body, bool reliable)
    {
        var w = W(type); body(w); Send(peer, w, reliable);
    }

    public void Update(double time, CursorState local)
    {
        if (Ended) return;
        now = time;
        if (MySlot < MaxPlayers && Players[MySlot] != null) { Players[MySlot].Cursor = local; Players[MySlot].LastCursorTime = now; }

        while (Transport.TryReceive(out ulong from, out byte[] data))
        {
            try { Handle(from, data); }
            catch (Exception e) { log($"bad packet from {from}: {e.Message}"); }
        }

        if (now - lastMaintain > 0.5) { lastMaintain = now; Transport.Maintain(ExpectedPeers()); }

        if (Role == RoleKind.Guest)
        {
            if (!Connected && now - lastHello > 0.5) { lastHello = now; SendHello(); }
            if (Connected && now - hostLastHeard > Timeout) { End("Lost connection to host"); return; }
            if (Connected && now - lastSend >= SendInterval) { lastSend = now; SendMyCursor(local); }
        }
        else
        {
            var dropped = new List<ulong>();
            foreach (var kv in peerSlot)
                if (now - (lastHeard.TryGetValue(kv.Key, out var t) ? t : 0) > Timeout) dropped.Add(kv.Key);
            foreach (var p in dropped) RemovePeer(p, "timed out");
            if (now - lastSend >= SendInterval) { lastSend = now; BroadcastCursors(); }
        }
    }

    void Handle(ulong from, byte[] d)
    {
        if (d.Length < 3 || d[0] != Magic) return;
        if (d[1] != Version) { log($"peer {from} speaks protocol v{d[1]}, we speak v{Version}"); return; }
        var r = new BinaryReader(new MemoryStream(d, 3, d.Length - 3));
        byte type = d[2];
        lastHeard[from] = now;

        // Types >= 20 belong to the lockstep layer; only accepted from known peers.
        if (type >= 20)
        {
            if (Role == RoleKind.Host ? !peerSlot.ContainsKey(from) : from != hostPeer) return;
            if (Role == RoleKind.Guest) hostLastHeard = now;
            Extra?.Invoke(from, type, r);
            return;
        }

        if (Role == RoleKind.Host)
        {
            switch (type)
            {
                case T_Hello:
                {
                    string name = ReadStr(r);
                    if (!peerSlot.TryGetValue(from, out byte slot))
                    {
                        slot = 255;
                        for (byte i = 1; i < MaxPlayers; i++) if (Players[i] == null) { slot = i; break; }
                        if (slot == 255) { Send(from, W(T_Full), true); log($"{name} rejected: lobby full"); return; }
                        peerSlot[from] = slot;
                        Players[slot] = new PlayerInfo { Slot = slot, Name = Clean(name) };
                        log($"{name} joined as player {slot + 1}");
                    }
                    var w = W(T_Welcome); w.Write(slot); Send(from, w, true);
                    BroadcastRoster();
                    break;
                }
                case T_Cursor:
                {
                    if (!peerSlot.TryGetValue(from, out byte slot)) return;
                    uint s = r.ReadUInt32();
                    if (lastSeqFromPeer.TryGetValue(from, out var last) && s <= last) return;
                    lastSeqFromPeer[from] = s;
                    Players[slot].Cursor = ReadCursor(r);
                    Players[slot].LastCursorTime = now;
                    break;
                }
                case T_Bye: RemovePeer(from, "left"); break;
            }
        }
        else
        {
            if (from != hostPeer) return;
            hostLastHeard = now;
            switch (type)
            {
                case T_Welcome:
                    MySlot = r.ReadByte();
                    if (!Connected) log($"connected as player {MySlot + 1}");
                    Connected = true; Status = "Connected";
                    break;
                case T_Full: End("Lobby is full (max 3 players)"); break;
                case T_Bye: End("Host closed the lobby"); break;
                case T_Roster:
                {
                    int n = r.ReadByte();
                    var seen = new bool[MaxPlayers];
                    for (int i = 0; i < n; i++)
                    {
                        byte slot = r.ReadByte(); string name = ReadStr(r);
                        if (slot >= MaxPlayers) continue;
                        seen[slot] = true;
                        Players[slot] ??= new PlayerInfo { Slot = slot };
                        Players[slot].Name = Clean(name);
                    }
                    for (int i = 0; i < MaxPlayers; i++) if (!seen[i]) Players[i] = null;
                    break;
                }
                case T_Cursors:
                {
                    uint s = r.ReadUInt32();
                    if (s <= lastSeqFromHost) return;
                    lastSeqFromHost = s;
                    int n = r.ReadByte();
                    for (int i = 0; i < n; i++)
                    {
                        byte slot = r.ReadByte(); var c = ReadCursor(r);
                        if (slot >= MaxPlayers || slot == MySlot || Players[slot] == null) continue;
                        Players[slot].Cursor = c; Players[slot].LastCursorTime = now;
                    }
                    break;
                }
            }
        }
    }

    void RemovePeer(ulong peer, string why)
    {
        if (!peerSlot.TryGetValue(peer, out byte slot)) return;
        log($"{Players[slot]?.Name} {why}");
        Players[slot] = null;
        peerSlot.Remove(peer); lastHeard.Remove(peer); lastSeqFromPeer.Remove(peer);
        BroadcastRoster();
    }

    void SendHello() { var w = W(T_Hello); WriteStr(w, myName); Send(hostPeer, w, true); }

    void SendMyCursor(CursorState c)
    {
        var w = W(T_Cursor); w.Write(++seq); WriteCursor(w, c); Send(hostPeer, w, false);
    }

    void BroadcastCursors()
    {
        if (peerSlot.Count == 0) return;
        var w = W(T_Cursors); w.Write(++seq);
        var list = new List<PlayerInfo>();
        foreach (var p in Players) if (p != null && p.Cursor.Valid) list.Add(p);
        w.Write((byte)list.Count);
        foreach (var p in list) { w.Write(p.Slot); WriteCursor(w, p.Cursor); }
        foreach (var peer in peerSlot.Keys) Send(peer, w, false);
    }

    void BroadcastRoster()
    {
        var w = W(T_Roster);
        var list = new List<PlayerInfo>();
        foreach (var p in Players) if (p != null) list.Add(p);
        w.Write((byte)list.Count);
        foreach (var p in list) { w.Write(p.Slot); WriteStr(w, p.Name); }
        foreach (var peer in peerSlot.Keys) Send(peer, w, true);
    }

    public void Leave()
    {
        if (Ended) return;
        var w = W(T_Bye);
        if (Role == RoleKind.Host) foreach (var peer in peerSlot.Keys) Send(peer, w, true);
        else if (Connected) Send(hostPeer, w, true);
        End("Left the lobby");
    }

    void End(string why) { Ended = true; Connected = false; Status = why; log(why); }

    public void Dispose() => Transport.Dispose();

    // --- encoding helpers ---
    static BinaryWriter W(byte type)
    {
        var w = new BinaryWriter(new MemoryStream());
        w.Write(Magic); w.Write(Version); w.Write(type);
        return w;
    }

    void Send(ulong peer, BinaryWriter w, bool reliable)
    {
        var ms = (MemoryStream)w.BaseStream;
        Transport.Send(peer, ms.GetBuffer(), (int)ms.Length, reliable);
    }

    static void WriteStr(BinaryWriter w, string s)
    {
        var b = Encoding.UTF8.GetBytes(s ?? "");
        if (b.Length > 64) System.Array.Resize(ref b, 64);
        w.Write((byte)b.Length); w.Write(b);
    }

    static string ReadStr(BinaryReader r) { int n = r.ReadByte(); return Encoding.UTF8.GetString(r.ReadBytes(n)); }

    static string Clean(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s ?? "") if (!char.IsControl(c)) sb.Append(c);
        var t = sb.ToString().Trim();
        return t.Length == 0 ? "Player" : (t.Length > 24 ? t.Substring(0, 24) : t);
    }

    static void WriteCursor(BinaryWriter w, CursorState c)
    {
        w.Write(c.X); w.Write(c.Y); w.Write((byte)((c.Down ? 1 : 0) | (c.Valid ? 2 : 0)));
    }

    static CursorState ReadCursor(BinaryReader r)
    {
        float x = r.ReadSingle(), y = r.ReadSingle(); byte f = r.ReadByte();
        if (float.IsNaN(x) || float.IsNaN(y) || System.Math.Abs(x) > 1e5 || System.Math.Abs(y) > 1e5) return default;
        return new CursorState { X = x, Y = y, Down = (f & 1) != 0, Valid = (f & 2) != 0 };
    }
}
