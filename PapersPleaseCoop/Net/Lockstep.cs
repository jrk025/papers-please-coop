using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PapersPleaseCoop.Net;

internal struct PInput
{
    public float X, Y;
    public bool Down, Valid;

    public void Write(BinaryWriter w) { w.Write(X); w.Write(Y); w.Write((byte)((Down ? 1 : 0) | (Valid ? 2 : 0))); }
    public static PInput Read(BinaryReader r)
    {
        float x = r.ReadSingle(), y = r.ReadSingle(); byte f = r.ReadByte();
        if (float.IsNaN(x) || float.IsNaN(y) || System.Math.Abs(x) > 1e5 || System.Math.Abs(y) > 1e5) return default;
        return new PInput { X = x, Y = y, Down = (f & 1) != 0, Valid = (f & 2) != 0 };
    }
}

/// Input lockstep. Every copy runs the same game from the same seed and saves; only inputs travel.
/// The host decides each frame's input set (one pointer per player slot) and broadcasts it; a copy
/// executes frame F only when it has frame F's inputs. Local input is scheduled Delay frames ahead.
internal sealed class Lockstep
{
    public const int DefaultDelay = 8, Redundancy = 12, HashEvery = 30, ChunkSize = 900;
    public int Delay { get; private set; } = DefaultDelay;   // frames of input delay, set by the host
    const byte T_Start = 20, T_StartAck = 21, T_Input = 22, T_Frames = 23, T_Hash = 24, T_Stop = 25, T_Status = 26;
    // Steam drops unreliable packets over 1200 bytes: 40 frames x 27 bytes + header = 1092.
    const int MaxFramesPerPacket = 40;
    const double StartBarrierSeconds = 20, FreezeSeconds = 20;

    readonly Session s;
    readonly Action<string> log;
    public bool IsHost => s.Role == Session.RoleKind.Host;

    public bool Running { get; private set; }
    public int Frame { get; private set; }          // next frame to execute
    public PInput[] Current { get; private set; }   // inputs of the frame being executed
    public int StartId { get; private set; }
    public int Stalls, Desyncs;
    public int StallSlot = -1;          // player slot the last stall waited for (-1 = none)
    public double LastStepTime;
    public string Problem = "";
    public string StopReason = "";

    // host: start barrier (wait until every connected guest has loaded before frame 0)
    bool barrierPassed;
    double startTime;
    // guest: diagnostics sent to the host
    int highestMerged = -1;
    double lastStatusSend, lastStatusLog;
    public static string LastError = "";

    /// (seed, save files) -> reboot the game into co-op. null files -> reboot back to normal.
    public Action<int, Dictionary<string, string>> OnStart;
    public Action OnStop;

    // host
    readonly Dictionary<int, PInput>[] slotInputs = { new(), new(), new() };
    readonly Dictionary<int, PInput[]> merged = new();
    readonly Dictionary<int, uint> myHashes = new();
    readonly Dictionary<int, (ulong peer, uint hash)> pendingGuestHashes = new();
    readonly HashSet<ulong> acked = new();
    List<byte[]> startChunks;
    double lastStartSend;
    double lastDesyncLog, lastPump;
    readonly Dictionary<ulong, int> guestNext = new();   // next frame each guest still needs

    // guest
    readonly Dictionary<int, PInput> myInputs = new();
    readonly Dictionary<int, byte[]> rxChunks = new();
    int rxStartId = -1, rxChunkCount;
    int lastSubmitted = -1;

    public Lockstep(Session s, Action<string> log)
    {
        this.s = s; this.log = log;
        s.Extra = Handle;
    }

    void ResetFrames()
    {
        Frame = 0; Stalls = 0; Desyncs = 0; Problem = ""; lastSubmitted = -1; StallSlot = -1;
        LastStepTime = UnityEngine.Time.realtimeSinceStartup;
        foreach (var d in slotInputs) d.Clear();
        merged.Clear(); myHashes.Clear(); pendingGuestHashes.Clear(); myInputs.Clear(); guestNext.Clear(); highestMerged = -1;
    }

    // ---------------- host ----------------

    public void HostStart(int seed, Dictionary<string, string> files)
    {
        StartId++;
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        Delay = DefaultDelay;
        w.Write(seed); w.Write((byte)Delay); w.Write((ushort)files.Count);
        foreach (var kv in files) { WriteStr(w, kv.Key); WriteStr(w, kv.Value); }
        var payload = ms.ToArray();
        startChunks = new List<byte[]>();
        for (int i = 0; i < payload.Length; i += ChunkSize)
        {
            var c = new byte[System.Math.Min(ChunkSize, payload.Length - i)];
            Buffer.BlockCopy(payload, i, c, 0, c.Length);
            startChunks.Add(c);
        }
        acked.Clear();
        lastStartSend = -10;
        barrierPassed = false;
        startTime = UnityEngine.Time.realtimeSinceStartup;
        ResetFrames();
        LastStepTime = UnityEngine.Time.realtimeSinceStartup;
        Running = true;
        log($"lockstep start #{StartId}: seed={seed}, {files.Count} save strings, {payload.Length} bytes in {startChunks.Count} chunks");
        OnStart?.Invoke(seed, files);
    }

    public void HostStop(string why = "host stopped the co-op game")
    {
        if (!Running) return;
        foreach (var kv in s.GuestPeers) s.SendPacket(kv.Key, T_Stop, w => w.Write(StartId), true);
        StopLocal(why);
    }

    public void StopLocal(string why)
    {
        if (!Running) return;
        Running = false;
        StopReason = why;
        log($"lockstep stopped at frame {Frame}: {why}");
        OnStop?.Invoke();
    }

    /// Called every Unity frame (resends the start package until each guest acknowledges it).
    public void Update(double now)
    {
        if (!Running) return;
        // Pump ~20x per second even while stalled: guests resend recent inputs and report the frame
        // they need; the host resends every frame a guest is still missing.
        if (now - lastPump >= 0.05)
        {
            lastPump = now;
            if (IsHost) { foreach (var kv in s.GuestPeers) if (acked.Contains(kv.Key)) SendFramesTo(kv.Key, Frame - 1); }
            else SendInputs();
        }
        if (!IsHost && now - lastStatusSend >= 1.0)
        {
            lastStatusSend = now;
            string err = LastError.Length > 300 ? LastError.Substring(0, 300) : LastError;
            s.SendPacket(s.HostPeer, T_Status, w => { w.Write(StartId); w.Write(Frame); w.Write(highestMerged); w.Write(lastSubmitted); WriteStr(w, err); }, true);
        }
        // Watchdog: never freeze forever.
        bool waitingToStart = IsHost && !barrierPassed;
        if (!waitingToStart && now - LastStepTime > FreezeSeconds)
        {
            string who = StallSlot >= 0 && s.Players[StallSlot] != null ? s.Players[StallSlot].Name : (IsHost ? "a player" : "the host");
            Problem = $"STOPPED: NO PROGRESS FROM {who} FOR {FreezeSeconds:0} S";
            log($"watchdog: no progress for {now - LastStepTime:0} s at frame {Frame}, waiting for slot {StallSlot}; stopping co-op");
            if (IsHost) HostStop(Problem); else StopLocal(Problem);
            return;
        }
        if (!IsHost || startChunks == null || now - lastStartSend < 0.5) return;
        lastStartSend = now;
        foreach (var kv in s.GuestPeers)
        {
            if (acked.Contains(kv.Key)) continue;
            for (int i = 0; i < startChunks.Count; i++)
            {
                var chunk = startChunks[i]; int idx = i, count = startChunks.Count;
                s.SendPacket(kv.Key, T_Start, w => { w.Write(StartId); w.Write((ushort)idx); w.Write((ushort)count); w.Write((ushort)chunk.Length); w.Write(chunk); }, true);
            }
        }
    }

    /// Host: player slots connected to the lobby but not part of the running synced game.
    public List<byte> SlotsNotInGame()
    {
        var list = new List<byte>();
        if (!IsHost || !Running) return list;
        foreach (var kv in s.GuestPeers) if (!acked.Contains(kv.Key)) list.Add(kv.Value);
        return list;
    }

    // ---------------- per frame ----------------

    public bool TryBeginFrame()
    {
        if (!Running) return false;
        int f = Frame;
        if (IsHost)
        {
            if (!barrierPassed)
            {
                int missing = -1;
                foreach (var kv in s.GuestPeers) if (!acked.Contains(kv.Key)) { missing = kv.Value; break; }
                double waited = UnityEngine.Time.realtimeSinceStartup - startTime;
                if (missing >= 0 && waited < StartBarrierSeconds) { Stalls++; StallSlot = missing; LastStepTime = UnityEngine.Time.realtimeSinceStartup; return false; }
                barrierPassed = true;
                log(missing >= 0 ? $"player {missing + 1} did not load within {StartBarrierSeconds:0} s; starting without them"
                                 : $"everyone loaded in {waited:0.0} s; starting");
            }
            if (!merged.TryGetValue(f, out var m))
            {
                m = new PInput[Session.MaxPlayers];
                if (f >= Delay)
                {
                    if (!slotInputs[0].TryGetValue(f, out m[0])) { Stalls++; StallSlot = 0; return false; }
                    foreach (var kv in s.GuestPeers)
                    {
                        if (!acked.Contains(kv.Key)) continue;            // not in this game (yet)
                        if (!slotInputs[kv.Value].TryGetValue(f, out m[kv.Value])) { Stalls++; StallSlot = kv.Value; return false; }
                    }
                }
                merged[f] = m;
            }
            foreach (var kv in s.GuestPeers) if (acked.Contains(kv.Key)) SendFramesTo(kv.Key, f);
            Current = m;
        }
        else
        {
            if (!merged.TryGetValue(f, out var m)) { Stalls++; StallSlot = 0; return false; }
            Current = m;
        }
        StallSlot = -1;
        LastStepTime = UnityEngine.Time.realtimeSinceStartup;
        return true;
    }

    /// Local player's input, sampled while executing the current frame; scheduled Delay frames ahead.
    public void SubmitLocal(PInput input)
    {
        int f = Frame + Delay;
        if (f <= lastSubmitted) return;
        lastSubmitted = f;
        if (IsHost) { slotInputs[0][f] = input; return; }
        myInputs[f] = input;
        SendInputs();
    }

    void SendInputs()
    {
        int last = lastSubmitted, first = System.Math.Max(0, last - Redundancy + 1);
        int n = last >= 0 ? last - first + 1 : 0;
        int need = Frame;
        s.SendPacket(s.HostPeer, T_Input, w =>
        {
            w.Write(StartId); w.Write(need); w.Write(first); w.Write((byte)n);
            for (int i = first; i < first + n; i++) (myInputs.TryGetValue(i, out var p) ? p : default).Write(w);
        }, false);
    }

    public void EndFrame(uint hash)
    {
        int f = Frame;
        if (f % HashEvery == 0)
        {
            if (IsHost)
            {
                myHashes[f] = hash;
                if (pendingGuestHashes.TryGetValue(f, out var g)) { Compare(f, g.peer, g.hash); pendingGuestHashes.Remove(f); }
            }
            else s.SendPacket(s.HostPeer, T_Hash, w => { w.Write(StartId); w.Write(f); w.Write(hash); }, false);
        }
        Frame = f + 1;
        int old = f - 120;
        merged.Remove(f - 600); myInputs.Remove(old); myHashes.Remove(old - 600);
        foreach (var d in slotInputs) d.Remove(old);
    }

    void SendFramesTo(ulong peer, int last)
    {
        int first = guestNext.TryGetValue(peer, out var g) ? g : 0;
        if (last < first) return;
        if (last - first + 1 > MaxFramesPerPacket) last = first + MaxFramesPerPacket - 1;
        int a = first, b = last;
        s.SendPacket(peer, T_Frames, w =>
        {
            w.Write(StartId); w.Write(a); w.Write((byte)(b - a + 1));
            for (int i = a; i <= b; i++)
            {
                var m = merged.TryGetValue(i, out var mm) ? mm : new PInput[Session.MaxPlayers];
                for (int k = 0; k < Session.MaxPlayers; k++) m[k].Write(w);
            }
        }, false);
    }

    void Compare(int f, ulong peer, uint guestHash)
    {
        if (!myHashes.TryGetValue(f, out var mine)) { pendingGuestHashes[f] = (peer, guestHash); return; }
        if (mine == guestHash) return;
        Desyncs++;
        Problem = $"DESYNC AT FRAME {f}";
        if (Desyncs == 1 || DateTime.UtcNow.Subtract(DateTime.MinValue).TotalSeconds - lastDesyncLog > 5)
        {
            lastDesyncLog = DateTime.UtcNow.Subtract(DateTime.MinValue).TotalSeconds;
            log($"DESYNC with player {s.SlotOfPeer(peer) + 1} at frame {f}: host {mine:x8} guest {guestHash:x8} (total {Desyncs})");
        }
    }

    // ---------------- receive ----------------

    internal void Handle(ulong from, byte type, BinaryReader r)
    {
        int startId = r.ReadInt32();
        if (IsHost)
        {
            if (startId != StartId || !Running) return;
            byte slot = s.SlotOfPeer(from);
            if (slot >= Session.MaxPlayers) return;
            switch (type)
            {
                case T_StartAck:
                    if (acked.Add(from)) log($"player {slot + 1} loaded the co-op game");
                    break;
                case T_Input:
                {
                    int need = r.ReadInt32();
                    if (!guestNext.TryGetValue(from, out var cur) || need > cur) guestNext[from] = need;
                    int first = r.ReadInt32(); int n = r.ReadByte();
                    for (int i = 0; i < n; i++)
                    {
                        var p = PInput.Read(r);
                        if (first + i >= Frame) slotInputs[slot][first + i] = p;
                    }
                    break;
                }
                case T_Status:
                {
                    int gf = r.ReadInt32(), gm = r.ReadInt32(), gs = r.ReadInt32(); string err = ReadStr(r);
                    double t = UnityEngine.Time.realtimeSinceStartup;
                    bool stuck = t - LastStepTime > 1.0;
                    if (t - lastStatusLog > (stuck ? 2 : 15) || err.Length > 0 && t - lastStatusLog > 2)
                    {
                        lastStatusLog = t;
                        log($"player {slot + 1} status: at frame {gf}, has frames up to {gm}, sent input up to {gs}; host at frame {Frame}" +
                            (err.Length > 0 ? $"; their last error: {err}" : ""));
                    }
                    break;
                }
                case T_Hash:
                {
                    int f = r.ReadInt32(); uint h = r.ReadUInt32();
                    Compare(f, from, h);
                    break;
                }
            }
            return;
        }

        switch (type)
        {
            case T_Start:
            {
                int idx = r.ReadUInt16(), count = r.ReadUInt16(), len = r.ReadUInt16();
                var data = r.ReadBytes(len);
                if (startId == StartId && Running) { SendAck(); return; }   // already loaded; ack again
                if (startId != rxStartId) { rxStartId = startId; rxChunks.Clear(); rxChunkCount = count; }
                rxChunks[idx] = data;
                if (rxChunks.Count < rxChunkCount) return;
                var ms = new MemoryStream();
                for (int i = 0; i < rxChunkCount; i++) ms.Write(rxChunks[i]);
                ms.Position = 0;
                var br = new BinaryReader(ms);
                int seed = br.ReadInt32(); int delay = br.ReadByte(); int nFiles = br.ReadUInt16();
                var files = new Dictionary<string, string>();
                for (int i = 0; i < nFiles; i++) { string k = ReadStr(br); files[k] = ReadStr(br); }
                StartId = startId;
                Delay = System.Math.Clamp(delay, 2, 30);
                ResetFrames();
                Running = true;
                log($"lockstep start #{startId} received: seed={seed}, {files.Count} save strings");
                OnStart?.Invoke(seed, files);
                SendAck();
                break;
            }
            case T_Frames:
            {
                if (startId != StartId || !Running) return;
                int first = r.ReadInt32(); int n = r.ReadByte();
                for (int i = 0; i < n; i++)
                {
                    var m = new PInput[Session.MaxPlayers];
                    for (int k = 0; k < Session.MaxPlayers; k++) m[k] = PInput.Read(r);
                    if (first + i >= Frame) merged[first + i] = m;
                    if (first + i > highestMerged) highestMerged = first + i;
                }
                break;
            }
            case T_Stop:
                if (startId == StartId) StopLocal("host stopped the co-op game");
                break;
        }
    }

    void SendAck() => s.SendPacket(s.HostPeer, T_StartAck, w => w.Write(StartId), true);

    static void WriteStr(BinaryWriter w, string v)
    {
        var b = Encoding.UTF8.GetBytes(v ?? ""); w.Write(b.Length); w.Write(b);
    }

    static string ReadStr(BinaryReader r) { int n = r.ReadInt32(); return Encoding.UTF8.GetString(r.ReadBytes(n)); }
}
