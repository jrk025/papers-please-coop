using System;
using System.Collections.Generic;
using PapersPleaseCoop.Game;
using PapersPleaseCoop.Net;
using PapersPleaseCoop.Steam;
using UnityEngine;

namespace PapersPleaseCoop;

// Drawing: scene quads with CPU-rendered textures. Every IMGUI/Graphics texture-draw path is
// stripped from this game's IL2CPP build, so nothing here uses GUI.*.
public partial class CoopRunner
{
    sealed class RemoteVisual
    {
        public SceneQuad Cursor, Ring, Label;
        public Texture2D CursorTex, RingTex, LabelTex;
        public string LabelKey;
    }

    readonly RemoteVisual[] remote = new RemoteVisual[Session.MaxPlayers];
    SceneQuad panelQuad;
    Texture2D panelTex;
    string panelKey = "";
    double lastDrawError;

    const int Px = 2; // screen pixels per texel, matches the game's chunky look

    static readonly string[] ArrowRows =
    {
        "B.........", "BB........", "BWB.......", "BWWB......", "BWWWB.....", "BWWWWB....",
        "BWWWWWB...", "BWWWWWWB..", "BWWWWWWWB.", "BWWWWWBBBB", "BWWBWWB...", "BWB.BWWB..",
        "BB..BWWB..", "B....BWWB.", ".....BWWB.", "......BB..",
    };

    static string[] RingRows()
    {
        int n = 12; var rows = new string[n];
        for (int y = 0; y < n; y++)
        {
            var c = new char[n];
            for (int x = 0; x < n; x++)
            {
                float d = MathF.Sqrt((x - 5.5f) * (x - 5.5f) + (y - 5.5f) * (y - 5.5f));
                c[x] = d > 4.2f && d < 5.9f ? 'W' : '.';
            }
            rows[y] = new string(c);
        }
        return rows;
    }

    static Color32 C32(Color c) => Raster.Rgba((byte)(c.r * 255), (byte)(c.g * 255), (byte)(c.b * 255), (byte)(c.a * 255));

    void LateUpdate()
    {
        try
        {
            if (ScreenMap.Hu is null) return;
            UpdateRemoteCursors();
            UpdatePanel();
            UpdateBanner();
        }
        catch (Exception e)
        {
            if (Now - lastDrawError > 5) { lastDrawError = Now; Plugin.L.LogError("CoopRunner.draw: " + e); }
        }
    }

    void UpdateRemoteCursors()
    {
        for (int slot = 0; slot < Session.MaxPlayers; slot++)
        {
            var p = session?.Players[slot];
            bool mine = p != null && slot == session.MySlot;
            bool coopGame = lockstep != null && lockstep.Running;
            // Own cursor: drawn only in a co-op game (the game's cursor is hidden there), at the live mouse.
            var c = mine ? LocalCursor.Current : (p?.Cursor ?? default);
            bool show = p != null && c.Valid && !IsVersus && (mine ? coopGame : Now - p.LastCursorTime <= 2);
            Vector2 g = default;
            if (show && !ScreenMap.TryWorldToGui(c.X, c.Y, out g)) show = false;

            var v = remote[slot];
            if (!show) { if (v != null) { v.Cursor?.Hide(); v.Ring?.Hide(); v.Label?.Hide(); } continue; }

            if (v == null || !v.Cursor.Alive)
            {
                var col = C32(SlotColors[slot % SlotColors.Length]);
                v = new RemoteVisual
                {
                    Cursor = SceneQuad.Create($"cursor{slot}"),
                    Ring = SceneQuad.Create($"ring{slot}"),
                    Label = SceneQuad.Create($"label{slot}"),
                };
                if (v.Cursor == null || v.Ring == null || v.Label == null) return;
                v.CursorTex = Raster.FromPattern(ArrowRows, col, Raster.Rgba(15, 15, 15, 255)).Upload(null);
                v.RingTex = Raster.FromPattern(RingRows(), col, default).Upload(null);
                remote[slot] = v;
            }

            if (v.LabelKey != p.Name)
            {
                v.LabelKey = p.Name;
                var r = new Raster(Raster.TextWidth(p.Name) + 2, 9);
                r.Text(0, 0, p.Name, C32(SlotColors[slot % SlotColors.Length]));
                v.LabelTex = r.Upload(v.LabelTex);
            }

            v.Cursor.Show(new Rect(g.x, g.y, 10 * Px, 16 * Px), v.CursorTex);
            if (c.Down) v.Ring.Show(new Rect(g.x - 6 * Px, g.y - 6 * Px, 12 * Px, 12 * Px), v.RingTex); else v.Ring.Hide();
            if (mine) v.Label.Hide(); else v.Label.Show(new Rect(g.x + 10 * Px, g.y + 14 * Px, v.LabelTex.width * Px, v.LabelTex.height * Px), v.LabelTex);
        }
    }

    // Panel items: text rows and buttons, laid out in texels.
    readonly List<(string text, Color col, Action act)> items = new();
    void T(string s, Color? c = null) => items.Add((s, c ?? TextCol, null));
    void B(string s, Action a) => items.Add((s, TextCol, a));

    static readonly Color Good = new(0.55f, 1f, 0.55f, 1f), Warn = new(1f, 0.85f, 0.4f, 1f), Bad = new(1f, 0.5f, 0.4f, 1f);

    string NameOfSlot(int slot) => session?.Players[slot]?.Name ?? $"PLAYER {slot + 1}";

    /// One line that always says whether the games are synced, shown even with the panel closed.
    (string, Color) StatusLine()
    {
        if (session == null)
        {
            if (lobby != null) return (lobby.Current == SteamLobby.State.Creating ? "LOBBY: CREATING... (F3)" : "LOBBY: JOINING... (F3)", Warn);
            if (friends.Count > 0)
            {
                var f = friends[0];
                string mode = ModeName(f.lobby);
                return mode == "VERSUS "
                    ? ($"{f.name} IS HOSTING A VERSUS LOBBY - PRESS F2 TO JOIN", Good)
                    : mode == "CO-OP "
                        ? ($"{f.name} IS HOSTING A CO-OP LOBBY - PRESS F1 TO JOIN", Good)
                        : ($"{f.name} IS HOSTING A LOBBY - F3 TO JOIN", Good);
            }
            if (VersusGame.OnEndlessScreen) return ("PRESS F2 TO PLAY VERSUS WITH A FRIEND (HOSTS + OPENS STEAM INVITE)", Warn);
            return ("F1: HOST CO-OP   F2: HOST VERSUS   F3: MENU", Dim);
        }
        bool host = session.Role == Session.RoleKind.Host;
        if (IsVersus) return VersusStatus(host);
        if (lockstep != null && lockstep.Running)
        {
            if (lockstep.Problem.Length > 0) return ($"CO-OP: {lockstep.Problem} - TELL THE HOST (F3)", Bad);
            if (Now - lockstep.LastStepTime > 1.0)
            {
                string who = host && lockstep.StallSlot > 0 ? NameOfSlot(lockstep.StallSlot) : host ? "OTHER PLAYERS" : NameOfSlot(0);
                return ($"CO-OP: WAITING FOR {who}... (F3)", Warn);
            }
            if (host)
            {
                var waiting = lockstep.SlotsNotInGame();
                if (waiting.Count > 0) return ($"CO-OP: {NameOfSlot(waiting[0])} IS WAITING - F3 TO RESTART AND LET THEM IN", Warn);
            }
            int inGame = session.PlayerCount - (host ? lockstep.SlotsNotInGame().Count : 0);
            return ($"CO-OP: SYNCED - {inGame} PLAYERS (F3)", Good);
        }
        if (host)
        {
            if (session.PlayerCount < 2) return ("CO-OP: LOBBY OPEN - WAITING FOR FRIENDS (F1: STEAM INVITE)", Warn);
            double t = AutoStartIn;
            if (t >= 0) return ($"CO-OP: {NameOfSlot(1)} JOINED - SYNCING IN {System.Math.Ceiling(t):0}...", Good);
            return ("CO-OP: NOT SYNCED - F3 > START CO-OP GAME NOW", Warn);
        }
        return session.Connected
            ? ("CO-OP: CONNECTED - WAITING FOR THE HOST TO START (F3)", Warn)
            : ("CO-OP: CONNECTING TO HOST... (F3)", Warn);
    }

    // Big winner banner for 15 s after a versus round ends.
    SceneQuad bannerQuad;
    Texture2D bannerTex;
    string bannerKey = "";

    void UpdateBanner()
    {
        bool show = IsVersus && versus.Result.Length > 0 && Time.realtimeSinceStartup - versus.ResultTime < 12;
        if (!show) { bannerQuad?.Hide(); return; }
        if (bannerQuad == null || !bannerQuad.Alive) { bannerQuad = SceneQuad.Create("banner"); bannerKey = ""; if (bannerQuad == null) return; }
        int bang = versus.Result.IndexOf('!');
        string headline = bang >= 0 ? versus.Result.Substring(0, bang + 1) : versus.Result;
        string scores = bang >= 0 ? versus.Result.Substring(bang + 1).Trim() : "";
        if (bannerKey != versus.Result)
        {
            bannerKey = versus.Result;
            // One box: big headline drawn 2x inside the texture, scores below at 1x.
            int hw = Raster.TextWidth(headline) * 2, sw = Raster.TextWidth(scores);
            int w = System.Math.Max(hw, sw) + 12, h = scores.Length > 0 ? 30 : 20;
            var r = new Raster(w, h);
            r.Fill(0, 0, w, h, Raster.Rgba(10, 10, 8, 235));
            r.Fill(0, 0, w, 1, C32(Warn)); r.Fill(0, h - 1, w, 1, C32(Warn));
            r.Fill(0, 0, 1, h, C32(Warn)); r.Fill(w - 1, 0, 1, h, C32(Warn));
            var big = new Raster(Raster.TextWidth(headline) + 1, 8);
            big.Text(0, 0, headline, C32(Warn));
            r.Blit2x(big, (w - hw) / 2, 3);
            if (scores.Length > 0) r.Text((w - sw) / 2, 20, scores, C32(TextCol));
            bannerTex = r.Upload(bannerTex);
        }
        if (!ScreenMap.TryGameRect(out Rect g)) return;
        float scale = 2;
        float bw = bannerTex.width * scale, bh = bannerTex.height * scale;
        // Bottom centre, clear of the game's centred texts and the top-left status line.
        bannerQuad.Show(new Rect(g.x + (g.width - bw) / 2, g.y + g.height - bh - g.height * 0.04f, bw, bh), bannerTex);
    }

    static string ModeName(ulong lobby)
    {
        string m = SteamApi.Available ? SteamApi.LobbyMode(lobby) : "";
        return m == "versus" ? "VERSUS " : m == "coop" ? "CO-OP " : "";
    }

    static string StateText(byte st) => st switch
    {
        Versus.StatePlaying => "", Versus.StateFinished => " DONE", Versus.StateQuit => " QUIT", _ => " -",
    };

    string Scores()
    {
        var parts = new List<string>();
        for (int i = 0; i < Session.MaxPlayers; i++)
            if (session.Players[i] != null) parts.Add($"{NameOfSlot(i)} {versus.Board[i].Score}{StateText(versus.Board[i].State)}");
        return string.Join("  |  ", parts);
    }

    (string, Color) VersusStatus(bool host)
    {
        if (versus.RoundActive) return ($"VERSUS: {Scores()}", Good);
        if (versus.Result.Length > 0) return ($"VERSUS: {versus.Result}  (PRESS PLAY FOR A REMATCH)", Warn);
        if (session.PlayerCount < 2) return ("VERSUS LOBBY OPEN - WAITING FOR A FRIEND (F2: STEAM INVITE)", Warn);
        return VersusGame.OnEndlessScreen
            ? ("VERSUS: PICK A MODE AND PRESS PLAY - EVERYONE PLAYS THE SAME RUN", Good)
            : ("VERSUS: OPEN ENDLESS, PICK A MODE AND PRESS PLAY", Warn);
    }

    void VersusItems()
    {
        bool host = session.Role == Session.RoleKind.Host;
        T("VERSUS: EVERYONE PLAYS THEIR OWN ENDLESS BOOTH,", Dim);
        T("SAME TRAVELERS. MOST POINTS WINS.", Dim);
        if (versus.RoundActive || versus.Result.Length > 0) T(Scores(), versus.RoundActive ? Good : Warn);
        if (versus.Result.Length > 0) T(versus.Result, Warn);
        if (!versus.RoundActive) T("EASIEST: PICK A MODE ON THE ENDLESS SCREEN AND PRESS PLAY", Good);
        if (!host) return;
        if (versus.RoundActive) { T("ROUND RUNNING - WAIT FOR EVERYONE TO FINISH", Dim); return; }
        var courses = VersusGame.Courses(); var styles = VersusGame.Styles();
        if (courses.Count == 0 || styles.Count == 0) { T("ENDLESS NOT READY - OPEN THE TITLE SCREEN", Dim); return; }
        var c = courses[courseIdx % courses.Count]; var st = styles[styleIdx % styles.Count];
        B($"COURSE: {Pretty(c)}  (CLICK TO CHANGE)", () => courseIdx = (courseIdx + 1) % courses.Count);
        B($"STYLE: {Pretty(st)}  (CLICK TO CHANGE)", () => styleIdx = (styleIdx + 1) % styles.Count);
        if (session.PlayerCount >= 2) B(versus.Result.Length > 0 ? "START NEXT ROUND" : "START VERSUS ROUND", StartVersusRound);
        else T("WAITING FOR A FRIEND TO JOIN", Dim);
    }

    static string Pretty((string id, string name) x) =>
        string.IsNullOrEmpty(x.name) || x.name.Contains("_") ? x.id.ToUpperInvariant() : x.name;

    void BuildItems()
    {
        items.Clear();
        if (!panelOpen)
        {
            var (text, col) = StatusLine();
            T(text, col);
            return;
        }
        T("PAPERS, PLEASE CO-OP", new Color(1f, 0.85f, 0.4f, 1f));
        T("F3 TO CLOSE    F1: HOST CO-OP    F2: HOST VERSUS", Dim);
        if (message.Length > 0) T(message, new Color(1f, 0.6f, 0.5f, 1f));
        if (session != null)
        {
            T($"{session.Transport.Kind}: {(session.Role == Session.RoleKind.Host ? "YOU ARE HOSTING" : "YOU JOINED")}", Dim);
            T(session.Status, Dim);
            foreach (var p in session.Players)
                if (p != null) T($"PLAYER {p.Slot + 1}: {p.Name}{(p.Slot == session.MySlot ? " (YOU)" : "")}", SlotColors[p.Slot % SlotColors.Length]);
            var (status, statusCol) = StatusLine();
            if (IsVersus) VersusItems();
            else T(status.Replace(" (F3)", ""), statusCol);
            if (IsVersus) { }
            else if (lockstep != null && lockstep.Running)
            {
                if (lockstep.IsHost && lockstep.SlotsNotInGame().Count > 0)
                    B("RESTART CO-OP GAME (LET NEW PLAYERS IN)", StartCoopGame);
                if (lockstep.IsHost) B("STOP CO-OP GAME", StopCoopGameByHost);
            }
            else if (CanStartCoopGame)
                B("START CO-OP GAME NOW", StartCoopGame);
            if (!IsVersus && session.Role == Session.RoleKind.Host)
            {
                if (CoopSave.LastError.Length > 0) T("CO-OP SAVE: " + CoopSave.LastError, Bad);
                else if (CoopSave.Persist) T("CO-OP STORY IS SAVED ON YOUR PC AS YOU PLAY", Dim);
                else T(CoopSave.Exists ? "CO-OP SAVE FOUND: THE NEXT CO-OP GAME CONTINUES IT" : "NO CO-OP SAVE YET: STARTS FROM YOUR OWN SAVES", Dim);
                if (!(lockstep?.Running ?? false) && CoopSave.Exists)
                    B(Now < startOverConfirmUntil ? "CLICK AGAIN TO START A NEW CO-OP SAVE" : "START A NEW CO-OP SAVE", StartOverCoopSave);
            }
            if (session.Role == Session.RoleKind.Host && lobby != null && lobby.LobbyId != 0)
                B("INVITE FRIENDS (STEAM OVERLAY)", () => SteamApi.InviteDialog(lobby.LobbyId));
            B(session.Role == Session.RoleKind.Host ? "CLOSE LOBBY" : "LEAVE LOBBY", () => { EndAll(sendBye: true); message = "Left the lobby"; });
        }
        else if (lobby != null)
        {
            T(lobby.Current == SteamLobby.State.Creating ? "CREATING STEAM LOBBY..." : "JOINING STEAM LOBBY...");
            B("CANCEL", () => { lobby.Leave(); lobby = null; });
        }
        else
        {
            B("HOST CO-OP LOBBY (SHARED DESK)", () => HostSteam(false));
            B("HOST VERSUS LOBBY (ENDLESS, MOST POINTS WINS)", () => HostSteam(true));
            T("FRIENDS HOSTING A LOBBY:", Dim);
            if (!SteamApi.Available && !SteamApi.TryInit()) T("STEAM NOT AVAILABLE: " + SteamApi.LastError, Dim);
            else if (friends.Count == 0) T("NONE RIGHT NOW", Dim);
            foreach (var f in friends) { var id = f.lobby; B($"JOIN {f.name} ({ModeName(f.lobby).Trim()})".Replace(" ()", ""), () => JoinSteam(id)); }
        }
    }

    void UpdatePanel()
    {
        BuildItems();
        const int pad = 6, rowH = 11, btnH = 14;
        int w, h;
        if (panelOpen)
        {
            w = 0; h = pad;
            foreach (var it in items)
            {
                w = System.Math.Max(w, Raster.TextWidth(it.text) + (it.act != null ? 8 : 0));
                h += it.act != null ? btnH + 2 : rowH;
            }
            w += pad * 2; h += pad;
        }
        else { w = Raster.TextWidth(items[0].text) + 4; h = 11; }

        float gx = panelOpen ? 10 : 6, gy = panelOpen ? 10 : 4;
        var panelGui = new Rect(gx, gy, w * Px, h * Px);
        var mouse = MouseGui();
        MouseOverPanel = panelOpen && panelGui.Contains(mouse);

        // Button rects in GUI pixels for hit-testing in Update, and the hovered one.
        var btnRects = new List<(Rect r, Action a)>();
        int hover = -1, y = pad;
        if (panelOpen)
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].act != null)
                {
                    var r = new Rect(gx + pad * Px, gy + y * Px, (w - pad * 2) * Px, btnH * Px);
                    if (r.Contains(mouse)) hover = i;
                    btnRects.Add((r, items[i].act));
                    y += btnH + 2;
                }
                else y += rowH;
            }
        drawnButtons.Clear();
        drawnButtons.AddRange(btnRects);

        var keySb = new System.Text.StringBuilder();
        keySb.Append(panelOpen).Append('|').Append(hover).Append('|');
        foreach (var it in items) keySb.Append(it.text).Append(it.act != null ? "*" : "").Append('|');
        string key = keySb.ToString();

        if (panelQuad == null || !panelQuad.Alive)
        {
            panelQuad = SceneQuad.Create("panel");
            panelKey = "";
            if (panelQuad == null) return;
        }
        if (key != panelKey)
        {
            panelKey = key;
            var ras = new Raster(w, h);
            if (panelOpen)
            {
                ras.Fill(0, 0, w, h, C32(PanelBg));
                ras.Fill(0, 0, w, 1, C32(PanelEdge));
                ras.Fill(0, h - 1, w, 1, C32(PanelEdge));
                y = pad;
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it.act != null)
                    {
                        ras.Fill(pad, y, w - pad * 2, btnH, C32(i == hover ? ButtonHover : ButtonBg));
                        ras.Text(pad + 4, y + 4, it.text, C32(it.col));
                        y += btnH + 2;
                    }
                    else { ras.Text(pad, y + 2, it.text, C32(it.col)); y += rowH; }
                }
            }
            else
            {
                ras.Fill(0, 0, w, h, Raster.Rgba(0, 0, 0, 120));
                ras.Text(2, 2, items[0].text, C32(items[0].col));
            }
            panelTex = ras.Upload(panelTex);
        }
        panelQuad.Show(panelGui, panelTex);
    }
}
