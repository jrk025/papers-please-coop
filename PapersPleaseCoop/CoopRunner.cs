using System;
using System.Collections.Generic;
using PapersPleaseCoop.Game;
using PapersPleaseCoop.Net;
using PapersPleaseCoop.Steam;
using UnityEngine;

namespace PapersPleaseCoop;

/// Drives the lobby and session each frame and draws the co-op panel (F3) and other players' cursors.
public partial class CoopRunner : MonoBehaviour
{
    public CoopRunner(IntPtr ptr) : base(ptr) { }

    internal static bool MouseOverPanel;

    static readonly Color[] SlotColors =
    {
        new(1f, 0.4f, 0.35f, 1f), new(0.4f, 0.75f, 1f, 1f), new(0.5f, 0.95f, 0.5f, 1f),
    };
    static readonly Color PanelBg = new(0.08f, 0.08f, 0.07f, 0.92f), PanelEdge = new(0.55f, 0.5f, 0.4f, 1f);
    static readonly Color ButtonBg = new(0.28f, 0.26f, 0.22f, 1f), ButtonHover = new(0.42f, 0.38f, 0.3f, 1f);
    static readonly Color TextCol = new(0.92f, 0.9f, 0.82f, 1f), Dim = new(0.65f, 0.63f, 0.58f, 1f);

    Session session;
    SteamLobby lobby;
    bool panelOpen;
    string message = "";
    List<(ulong id, string name, ulong lobby)> friends = new();
    double lastFriendsRefresh = -10, lastStatusLog;
    bool autoStarted;
    readonly List<(Rect rect, Action act)> drawnButtons = new();

    static double Now => Time.realtimeSinceStartup;
    static void Log(string s) => Plugin.L.LogInfo("[coop] " + s);

    static Vector2 MouseGui()
    {
        var m = UnityEngine.Input.mousePosition;
        return new Vector2(m.x, Screen.height - m.y);
    }

    void Update()
    {
        try
        {
            // F1: co-op lobby, F2: versus lobby, F3: menu.
            // Read every key each frame (edge detection), then act on at most one.
            bool f1 = KeyInput.Pressed(KeyInput.VK_F1), f2 = KeyInput.Pressed(KeyInput.VK_F2), f3 = KeyInput.Pressed(KeyInput.VK_F3);
            bool click = KeyInput.Pressed(KeyInput.VK_LBUTTON);
            if (f3) panelOpen = !panelOpen;
            else if (f1) QuickHost(versusMode: false);
            else if (f2) QuickHost(versusMode: true);
            if (VersusGame.PlayPressed is { } play)
            {
                VersusGame.PlayPressed = null;
                versus?.RequestRound(play.style, play.course);
            }
            if (panelOpen && click)
            {
                var mp = MouseGui();
                foreach (var (rect, act) in drawnButtons.ToArray()) if (rect.Contains(mp)) { act(); break; }
            }
            AutoStartFromArgs();
            if (Plugin.Args.QuitAfterSeconds > 0 && Now > Plugin.Args.QuitAfterSeconds) { Log("test switch: quitting the game"); Plugin.Args.QuitAfterSeconds = 0; Application.Quit(); }
            CheckAutoClose();

            HandleInvite();
            if (lobby != null)
            {
                lobby.Update(Now);
                if (lobby.Current == SteamLobby.State.InLobby && session == null) StartSteamSession();
                if (lobby.Current == SteamLobby.State.Failed)
                {
                    if (lobby.FailedWhileCreating && createRetries < 2)
                    {
                        createRetries++;
                        Log($"lobby creation failed ({lobby.Error}); retrying ({createRetries}/2)");
                        lobby = new SteamLobby(Log); lobby.Create(Now);
                    }
                    else { message = lobby.Error; lobby.ClearError(); lobby = null; }
                }
            }

            if (session != null)
            {
                session.Update(Now, LocalCursor.Current);
                if (session.Ended) { message = session.Status; EndAll(sendBye: false); }
                else if (Now - lastStatusLog > 2) { lastStatusLog = Now; LogStatus(); }
            }

            if (session == null && lobby == null && SteamApi.Available && Now - lastFriendsRefresh > 3)
            {
                lastFriendsRefresh = Now;
                friends = SteamApi.FriendsInLobbies();
            }

            if (session != null && lockstep == null) AttachLockstep();
            lockstep?.Update(Now);
            versus?.Update(Now);
            if (endRunPending) { endRunPending = false; VersusGame.EndLocalRun(Log); }
            CheckAutoStartGame();
        }
        catch (Exception e) { Plugin.L.LogError("CoopRunner.Update: " + e); }
    }

    // ---------------- lockstep co-op game ----------------

    Lockstep lockstep;
    double autoStartGameAt = -1;

    void AttachLockstep()
    {
        lockstep = new Lockstep(session, Log);
        LockstepGate.Ls = lockstep;
        lockstep.OnStart = (seed, files) => RebootGame(seed, files);
        lockstep.OnStop = () => { if (lockstep != null && lockstep.Problem.StartsWith("STOPPED")) message = lockstep.Problem; RebootGame(0, null); };

        versus = new Versus(session, Log, enabled: session.Role == Session.RoleKind.Host ? hostVersusMode : joinedVersus);
        versus.OnRoundStart = (style, course) => VersusGame.StartRun(style, course, Log);
        versus.OnRoundEnd = () => endRunPending = true;
        VersusGame.Current = versus;
        // One router for both layers: 20-29 lockstep, 30+ versus.
        session.Extra = (from, type, r) => { if (type >= 30) versus?.Handle(from, type, r); else lockstep?.Handle(from, type, r); };
        if (versus.Enabled) Log("versus lobby: each player gets their own Endless booth, same travelers");
    }

    // ---------------- versus ----------------

    Versus versus;
    bool hostVersusMode;
    bool endRunPending;
    int courseIdx, styleIdx;
    bool IsVersus => versus != null && versus.Enabled;

    void StartVersusRound()
    {
        var courses = VersusGame.Courses(); var styles = VersusGame.Styles();
        if (courses.Count == 0 || styles.Count == 0) { message = "Endless mode not ready yet - try again on the title screen"; return; }
        message = "";
        versus.HostStartRound(styles[styleIdx % styles.Count].id, courses[courseIdx % courses.Count].id);
    }

    bool IsHostWithFriends => session != null && session.Role == Session.RoleKind.Host && session.PlayerCount >= 2 && lockstep != null;
    bool CanStartCoopGame => IsHostWithFriends && !lockstep.Running;
    const double AutoStartDelay = 3;
    bool hostStoppedManually;
    int lastPlayerCount;

    /// Starts (or restarts, to let new players in) the synced game. Keeps co-op progress if one is running.
    void StartCoopGame()
    {
        if (!IsHostWithFriends) return;
        var files = CoopDisk.Active ? new Dictionary<string, string>(CoopDisk.Files) : CoopSave.FilesForNewGame();
        int seed = new System.Random().Next(1, int.MaxValue);
        message = "";
        autoStartGameAt = -1;
        hostStoppedManually = false;
        lockstep.HostStart(seed, files);
    }

    double startOverConfirmUntil = -1;

    /// Host, F3 menu: put the co-op save aside so the next co-op game starts from the host's own saves.
    /// Two clicks, so it can't happen by accident. The old save is renamed, not deleted.
    void StartOverCoopSave()
    {
        if (Now > startOverConfirmUntil) { startOverConfirmUntil = Now + 5; return; }
        startOverConfirmUntil = -1;
        try
        {
            var moved = CoopSave.StartOver();
            message = moved != null ? "CO-OP SAVE RESET - OLD ONE KEPT IN " + System.IO.Path.GetFileName(moved) : "NO CO-OP SAVE YET";
        }
        catch (Exception e) { message = "COULD NOT RESET THE CO-OP SAVE: " + e.Message; }
    }

    void StopCoopGameByHost()
    {
        hostStoppedManually = true;
        lockstep.HostStop();
    }

    /// Seconds until the automatic start, or -1.
    double AutoStartIn => autoStartGameAt < 0 ? -1 : System.Math.Max(0, autoStartGameAt - Now);

    /// Recreates the game instance: into co-op (seed + in-memory saves) or back to normal (files == null).
    void RebootGame(int seed, Dictionary<string, string> files)
    {
        var hu = ScreenMap.Hu;
        if (hu is null) { Log("cannot reboot: HostUnity not found"); return; }
        if (files != null) { CoopDisk.Files = new Dictionary<string, string>(files); Determinism.Enable(seed); }
        else { CoopDisk.Files = null; Determinism.Disable(); }
        // Only the host keeps the co-op story on disk; guests play from the copy the host sent.
        CoopSave.Persist = files != null && (lockstep?.IsHost ?? false);
        Log(files != null ? "rebooting the game into the co-op game" : "rebooting the game back to single player");
        hu.CreateGame(hu.platform.kind);
        Log("game recreated");
    }

    /// Host: start the synced game automatically a few seconds after a friend joins, so nobody has to
    /// find a button. Not again after the host stopped it, until someone new joins.
    void CheckAutoStartGame()
    {
        int count = session?.PlayerCount ?? 0;
        if (count > lastPlayerCount) hostStoppedManually = false;
        lastPlayerCount = count;
        if (!CanStartCoopGame || hostStoppedManually || IsVersus) { autoStartGameAt = -1; return; }
        double delay = Plugin.Args.AutoStartGameSeconds > 0 ? Plugin.Args.AutoStartGameSeconds : AutoStartDelay;
        if (autoStartGameAt < 0) { autoStartGameAt = Now + delay; Log($"friend joined: the co-op game starts in {delay:0} s"); return; }
        if (Now < autoStartGameAt) return;
        Log("starting the co-op game automatically");
        StartCoopGame();
    }

    void AutoStartFromArgs()
    {
        if (autoStarted || Now < 3) return;
        autoStarted = true;
        var a = Plugin.Args;
        string name = a.Name ?? (SteamApi.TryInit() ? SteamApi.MyName : "Player");
        if (a.Versus) hostVersusMode = true;
        if (a.UdpHostPort > 0)
        {
            session = Session.StartHost(UdpTransport.Host(a.UdpHostPort), name, Log);
            Log($"UDP test host on 127.0.0.1:{a.UdpHostPort} as {name}");
        }
        else if (a.UdpJoinPort > 0)
        {
            session = Session.StartGuest(UdpTransport.Join(a.UdpJoinPort), name, UdpTransport.HostPeerId, Log);
            Log($"UDP test guest -> 127.0.0.1:{a.UdpJoinPort} as {name}");
        }
        else if (a.ConnectLobby != 0 && SteamApi.TryInit())
        {
            lobby = new SteamLobby(Log); lobby.Join(a.ConnectLobby, Now);
        }
        else if (a.SteamHost)
        {
            Log("test switch: hosting a Steam lobby");
            HostSteam();
        }
        if (a.PanelOpen) panelOpen = true;
        if (a.AutoCloseSeconds > 0) autoCloseAt = Now + a.AutoCloseSeconds;
    }

    double autoCloseAt;
    void CheckAutoClose()
    {
        if (autoCloseAt <= 0 || Now < autoCloseAt) return;
        autoCloseAt = 0;
        Log("test switch: auto-closing the lobby");
        EndAll(sendBye: true);
        message = "Left the lobby";
    }

    void HostSteam() => HostSteam(false);

    int createRetries;
    bool joinedVersus;
    bool inviteOnCreate;

    /// F1 (co-op) / F2 (versus): one key per mode. Join a friend's lobby of that mode if there is one,
    /// otherwise host one and open the Steam invite window. Already hosting that mode: invite again.
    /// In a lobby of the other mode: leave it and switch.
    void QuickHost(bool versusMode)
    {
        string want = versusMode ? "versus" : "co-op";
        if (session != null || lobby != null)
        {
            bool inVersus = session != null ? IsVersus : hostVersusMode;
            if (inVersus == versusMode)
            {
                if (session != null && session.Role == Session.RoleKind.Host && lobby != null && lobby.LobbyId != 0) SteamApi.InviteDialog(lobby.LobbyId);
                return;
            }
            Log($"switching to a {want} lobby: leaving the current one");
            EndAll(sendBye: true);
        }
        if (!SteamApi.TryInit()) { message = "Steam: " + SteamApi.LastError; panelOpen = true; return; }
        string tag = versusMode ? "versus" : "coop";
        foreach (var f in friends)
            if (SteamApi.LobbyMode(f.lobby) == tag) { Log($"joining {f.name}'s {want} lobby"); JoinSteam(f.lobby); return; }
        Log($"hosting a {want} lobby and opening the invite window");
        inviteOnCreate = true;
        HostSteam(versusMode);
    }

    void HandleInvite()
    {
        ulong inv = SteamPeek.PendingInviteLobby;
        if (inv == 0) return;
        SteamPeek.PendingInviteLobby = 0;
        if (lobby != null && lobby.LobbyId == inv) return;          // already there
        if (session != null || lobby != null) { Log("accepting a Steam invite: leaving the current lobby first"); EndAll(sendBye: true); }
        message = "JOINING FROM STEAM INVITE...";
        JoinSteam(inv);
    }

    void HostSteam(bool versusMode)
    {
        hostVersusMode = versusMode;
        createRetries = 0;
        if (!SteamApi.TryInit()) { message = "Steam: " + SteamApi.LastError; return; }
        message = "";
        lobby = new SteamLobby(Log); lobby.Create(Now);
    }

    void JoinSteam(ulong lobbyId)
    {
        if (!SteamApi.TryInit()) { message = "Steam: " + SteamApi.LastError; return; }
        message = "";
        lobby = new SteamLobby(Log); lobby.Join(lobbyId, Now);
    }

    void StartSteamSession()
    {
        var l = lobby;
        var me = SteamApi.MySteamId;
        string name = Plugin.Args.Name ?? SteamApi.MyName;
        session = l.IsOwner
            ? Session.StartHost(new SteamTransport(), name, Log)
            : Session.StartGuest(new SteamTransport(), name, SteamApi.LobbyOwner(l.LobbyId), Log);
        session.ExpectedPeers = () =>
        {
            var ids = new List<ulong>();
            if (lobby == null || lobby.LobbyId == 0) return ids;
            foreach (var m in SteamApi.LobbyMembers(lobby.LobbyId)) if (m != me) ids.Add(m);
            return ids;
        };
        if (l.IsOwner) SteamApi.SetLobbyData(l.LobbyId, "pp_mode", hostVersusMode ? "versus" : "coop");
        if (l.IsOwner && inviteOnCreate) { inviteOnCreate = false; SteamApi.InviteDialog(l.LobbyId); }
        else { joinedVersus = SteamApi.GetLobbyData(l.LobbyId, "pp_mode") == "versus"; Log($"joined a {(joinedVersus ? "versus" : "co-op")} lobby"); }
        var members = SteamApi.LobbyMembers(l.LobbyId);
        ulong owner = SteamApi.LobbyOwner(l.LobbyId);
        Log($"Steam session started as {(l.IsOwner ? "host" : "guest")}; lobby members={members.Count} " +
            $"ownerIsMe={owner == me} tag='{SteamApi.GetLobbyData(l.LobbyId, SteamLobby.TagKey)}'");
    }

    void EndAll(bool sendBye)
    {
        if (lockstep != null)
        {
            if (lockstep.Running)
            {
                if (lockstep.IsHost && sendBye) lockstep.HostStop();
                else lockstep.StopLocal("left the session");
            }
            LockstepGate.Ls = null; lockstep = null;
            versus = null; VersusGame.Current = null; joinedVersus = false;
        }
        if (session != null) { if (sendBye) session.Leave(); session.Dispose(); session = null; }
        lobby?.Leave(); lobby = null;
    }

    void OnApplicationQuit() => EndAll(sendBye: true);

    void LogStatus()
    {
        var parts = new List<string>();
        foreach (var p in session.Players)
        {
            if (p == null) continue;
            string mine = p.Slot == session.MySlot ? "(me)" : "";
            string c = p.Cursor.Valid ? $"({p.Cursor.X:0},{p.Cursor.Y:0}){(p.Cursor.Down ? " down" : "")} age={Now - p.LastCursorTime:0.0}s" : "no cursor";
            parts.Add($"P{p.Slot + 1} {p.Name}{mine} {c}");
        }
        Log($"{session.Transport.Kind} {session.Role} '{session.Status}': " + string.Join(" | ", parts));
    }


}
