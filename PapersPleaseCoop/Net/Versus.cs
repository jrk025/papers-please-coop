using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PapersPleaseCoop.Net;

/// Versus mode: every player runs their own Endless booth with the SAME seed (same travelers),
/// scores are shared live, and the highest score when everyone is done wins.
/// Star topology: the host starts rounds and relays the scoreboard.
internal sealed class Versus
{
    const byte VS_MODE = 30, VS_ROUND = 31, VS_SCORE = 32, VS_BOARD = 33, VS_END = 34, VS_REQUEST = 35;
    public const byte StateNone = 0, StatePlaying = 1, StateFinished = 2, StateQuit = 3;

    public struct Entry { public int Score; public byte State; }

    readonly Session s;
    readonly Action<string> log;
    public bool IsHost => s.Role == Session.RoleKind.Host;

    public bool Enabled { get; private set; }          // the lobby is a versus lobby
    public int RoundId { get; private set; }
    public int RoundSeed { get; private set; }
    public string StyleId { get; private set; } = "";
    public string CourseId { get; private set; } = "";
    public bool RoundActive { get; private set; }
    public readonly Entry[] Board = new Entry[Session.MaxPlayers];
    readonly bool[] inRound = new bool[Session.MaxPlayers];
    readonly string[] roundNames = new string[Session.MaxPlayers];   // names kept even if someone leaves
    public string Result = "";                         // "" while playing / before the first round
    public double ResultTime;

    /// Runner: load the Endless run (styleId, courseId) in this game.
    public Action<string, string> OnRoundStart;
    /// Runner: the round is over for everyone -> end this game's run if it is still going.
    public Action OnRoundEnd;

    // Seed for the next Endless created in this game (consumed by the Endless constructor patch).
    public int PendingSeed;
    public int ActualSeed;                             // seed the current local Endless really got
    double lastSend, lastModeSend;

    public Versus(Session s, Action<string> log, bool enabled)
    {
        this.s = s; this.log = log; Enabled = enabled;
    }

    // ---------------- host ----------------

    /// Anyone pressing PLAY on the Endless screen: the host starts the round, a guest asks the host.
    public void RequestRound(string styleId, string courseId)
    {
        if (!Enabled || RoundActive) return;
        if (IsHost) { HostStartRound(styleId, courseId); return; }
        log($"versus: asking the host to start {styleId}/{courseId}");
        s.SendPacket(s.HostPeer, VS_REQUEST, w => { WriteStr(w, styleId); WriteStr(w, courseId); }, true);
    }

    public void HostStartRound(string styleId, string courseId)
    {
        if (!IsHost || !Enabled) return;
        RoundId++;
        int seed = new Random().Next(1, int.MaxValue);
        foreach (var kv in s.GuestPeers) SendRound(kv.Key, RoundId, seed, styleId, courseId);
        log($"versus round {RoundId}: style={styleId} course={courseId} seed={seed}");
        Begin(RoundId, seed, styleId, courseId);
    }

    void SendRound(ulong peer, int id, int seed, string style, string course) =>
        s.SendPacket(peer, VS_ROUND, w => { w.Write(id); w.Write(seed); WriteStr(w, style); WriteStr(w, course); }, true);

    void Begin(int id, int seed, string style, string course)
    {
        RoundId = id; RoundSeed = seed; StyleId = style; CourseId = course;
        RoundActive = true; Result = "";
        for (int i = 0; i < Board.Length; i++) { Board[i] = default; inRound[i] = s.Players[i] != null; roundNames[i] = s.Players[i]?.Name; }
        Board[s.MySlot < Session.MaxPlayers ? s.MySlot : 0].State = StatePlaying;
        PendingSeed = seed;
        ActualSeed = 0;
        OnRoundStart?.Invoke(style, course);
    }

    // ---------------- local game -> board ----------------

    /// Called by the Endless hooks with this game's live score.
    public bool HasOpponents => s.PlayerCount >= 2;
    public Entry MyEntry => s.MySlot < Session.MaxPlayers ? Board[s.MySlot] : default;

    public void ReportLocal(int score, byte state)
    {
        if (!RoundActive || s.MySlot >= Session.MaxPlayers) return;
        var e = Board[s.MySlot];
        if (e.State >= StateFinished && state == StatePlaying) return;   // already done
        Board[s.MySlot] = new Entry { Score = score, State = state };
        if (IsHost && state >= StateFinished) CheckRoundOver(UnityEngine.Time.realtimeSinceStartup);
        else if (!IsHost && state >= StateFinished) lastSend = 0;   // tell the host now
    }

    public void Update(double now)
    {
        if (IsHost && Enabled && now - lastModeSend > 2)
        {
            lastModeSend = now;
            foreach (var kv in s.GuestPeers) s.SendPacket(kv.Key, VS_MODE, w => { w.Write((byte)1); w.Write(RoundId); }, true);
        }
        if (!Enabled || now - lastSend < 0.25) return;
        lastSend = now;
        if (IsHost)
        {
            // players who left count as done with their last score
            for (int i = 1; i < Session.MaxPlayers; i++)
                if (RoundActive && inRound[i] && s.Players[i] == null && Board[i].State < StateFinished) Board[i].State = StateQuit;
            foreach (var kv in s.GuestPeers)
                s.SendPacket(kv.Key, VS_BOARD, w =>
                {
                    w.Write(RoundId); w.Write((byte)Board.Length);
                    for (int i = 0; i < Board.Length; i++) { w.Write(Board[i].Score); w.Write(Board[i].State); }
                    WriteStr(w, Result);
                }, false);
            CheckRoundOver(now);
        }
        else if (RoundActive || Result.Length > 0)
        {
            var me = s.MySlot < Session.MaxPlayers ? Board[s.MySlot] : default;
            s.SendPacket(s.HostPeer, VS_SCORE, w => { w.Write(RoundId); w.Write(me.Score); w.Write(me.State); w.Write(ActualSeed); }, false);
        }
    }

    /// The first player whose run is over (penalty, time up, quit) ends the round for everyone;
    /// the scores at that moment decide.
    void CheckRoundOver(double now)
    {
        if (!RoundActive) return;
        int doneSlot = -1;
        for (int i = 0; i < Session.MaxPlayers; i++)
            if (inRound[i] && Board[i].State >= StateFinished) { doneSlot = i; break; }
        if (doneSlot < 0) return;

        int best = int.MinValue, winners = 0, bestSlot = -1;
        for (int i = 0; i < Session.MaxPlayers; i++)
        {
            if (!inRound[i]) continue;
            if (Board[i].Score > best) { best = Board[i].Score; winners = 1; bestSlot = i; }
            else if (Board[i].Score == best) winners++;
        }
        RoundActive = false;
        ResultTime = now;
        var parts = new List<string>();
        for (int i = 0; i < Session.MaxPlayers; i++) if (inRound[i]) parts.Add($"{NameOf(i)} {Board[i].Score}");
        Result = winners > 1 ? $"DRAW! {string.Join(" - ", parts)}" : $"{NameOf(bestSlot)} WINS! {string.Join(" - ", parts)}";
        string why = $"{NameOf(doneSlot)} {(Board[doneSlot].State == StateQuit ? "quit" : "is done")}";
        log($"versus round {RoundId} over ({why}): {Result}");
        foreach (var kv in s.GuestPeers) s.SendPacket(kv.Key, VS_END, w => { w.Write(RoundId); WriteStr(w, Result); }, true);
        OnRoundEnd?.Invoke();
    }

    string NameOf(int slot) => s.Players[slot]?.Name ?? roundNames[slot] ?? $"PLAYER {slot + 1}";

    // ---------------- receive ----------------

    public void Handle(ulong from, byte type, BinaryReader r)
    {
        if (IsHost)
        {
            if (type == VS_REQUEST)
            {
                string st = ReadStr(r), co = ReadStr(r);
                if (!RoundActive) { log($"versus: player {s.SlotOfPeer(from) + 1} pressed PLAY ({st}/{co})"); HostStartRound(st, co); }
                return;
            }
            if (type != VS_SCORE) return;
            byte slot = s.SlotOfPeer(from);
            if (slot >= Session.MaxPlayers) return;
            int id = r.ReadInt32(), score = r.ReadInt32(); byte state = r.ReadByte(); int seed = r.ReadInt32();
            if (id != RoundId) return;
            if (!RoundActive && Result.Length > 0) return;
            if (Board[slot].State >= StateFinished && state == StatePlaying) return;
            Board[slot] = new Entry { Score = score, State = state };
            if (state >= StateFinished) CheckRoundOver(UnityEngine.Time.realtimeSinceStartup);
            if (seed != 0 && seed != ActualSeed && !seedWarned[slot])
            {
                seedWarned[slot] = true;
                log(ActualSeed == 0 ? $"player {slot + 1} runs seed {seed}" :
                    $"WARNING: player {slot + 1} runs seed {seed}, host runs {ActualSeed}: travelers will differ");
            }
            return;
        }

        switch (type)
        {
            case VS_MODE:
            {
                bool on = r.ReadByte() == 1; int hostRound = r.ReadInt32();
                if (on && !Enabled) log("this is a versus lobby");
                Enabled = on;
                break;
            }
            case VS_ROUND:
            {
                int id = r.ReadInt32(), seed = r.ReadInt32(); string style = ReadStr(r), course = ReadStr(r);
                if (id == RoundId && (RoundActive || Result.Length > 0)) return;   // duplicate
                Enabled = true;
                log($"versus round {id} from host: style={style} course={course} seed={seed}");
                Begin(id, seed, style, course);
                break;
            }
            case VS_END:
            {
                int id = r.ReadInt32(); string result = ReadStr(r);
                if (id != RoundId || !RoundActive) return;
                RoundActive = false; Result = result; ResultTime = UnityEngine.Time.realtimeSinceStartup;
                log($"versus round {id} over: {result}");
                OnRoundEnd?.Invoke();
                break;
            }
            case VS_BOARD:
            {
                int id = r.ReadInt32(); int n = r.ReadByte();
                var entries = new Entry[n];
                for (int i = 0; i < n; i++) { entries[i].Score = r.ReadInt32(); entries[i].State = r.ReadByte(); }
                string result = ReadStr(r);
                if (id != RoundId) return;
                for (int i = 0; i < n && i < Board.Length; i++) if (i != s.MySlot) Board[i] = entries[i];
                if (result.Length > 0 && Result.Length == 0)
                {
                    bool wasActive = RoundActive;
                    Result = result; RoundActive = false; ResultTime = UnityEngine.Time.realtimeSinceStartup;
                    log($"versus round {id} over: {result}");
                    if (wasActive) OnRoundEnd?.Invoke();
                }
                break;
            }
        }
    }

    readonly bool[] seedWarned = new bool[Session.MaxPlayers];

    static void WriteStr(BinaryWriter w, string v)
    {
        var b = Encoding.UTF8.GetBytes(v ?? "");
        if (b.Length > 200) System.Array.Resize(ref b, 200);
        w.Write((byte)b.Length); w.Write(b);
    }

    static string ReadStr(BinaryReader r) { int n = r.ReadByte(); return Encoding.UTF8.GetString(r.ReadBytes(n)); }
}
