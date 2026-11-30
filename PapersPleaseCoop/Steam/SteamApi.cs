using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace PapersPleaseCoop.Steam;

// Thin P/Invoke layer over the game's own steam_api64.dll (flat API). The game has already called
// SteamAPI_Init; we only use the interface accessors. No callbacks are registered: async results
// are polled through ISteamUtils.
internal static class SteamApi
{
    const string Dll = "steam_api64";
    public const uint AppId = 239030;

    static bool resolverSet;
    public static void InstallResolver()
    {
        if (resolverSet) return;
        resolverSet = true;
        NativeLibrary.SetDllImportResolver(typeof(SteamApi).Assembly, (name, asm, path) =>
        {
            if (name != Dll) return IntPtr.Zero;
            var h = GetModuleHandleW("steam_api64.dll");
            return h != IntPtr.Zero ? h : IntPtr.Zero;
        });
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);

    // Accessors
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_SteamUser_v021();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_SteamFriends_v017();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_SteamMatchmaking_v009();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_SteamNetworking_v006();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_SteamUtils_v010();

    // ISteamUser
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong SteamAPI_ISteamUser_GetSteamID(IntPtr self);

    // ISteamFriends
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_ISteamFriends_GetPersonaName(IntPtr self);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_ISteamFriends_GetFriendPersonaName(IntPtr self, ulong id);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int SteamAPI_ISteamFriends_GetFriendCount(IntPtr self, int flags);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong SteamAPI_ISteamFriends_GetFriendByIndex(IntPtr self, int i, int flags);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamFriends_GetFriendGamePlayed(IntPtr self, ulong id, byte[] friendGameInfo24);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(IntPtr self, ulong lobby);

    // ISteamMatchmaking
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong SteamAPI_ISteamMatchmaking_CreateLobby(IntPtr self, int lobbyType, int maxMembers);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong SteamAPI_ISteamMatchmaking_JoinLobby(IntPtr self, ulong lobby);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern void SteamAPI_ISteamMatchmaking_LeaveLobby(IntPtr self, ulong lobby);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern int SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(IntPtr self, ulong lobby);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(IntPtr self, ulong lobby, int i);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern ulong SteamAPI_ISteamMatchmaking_GetLobbyOwner(IntPtr self, ulong lobby);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamMatchmaking_SetLobbyData(IntPtr self, ulong lobby, byte[] key, byte[] value);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr SteamAPI_ISteamMatchmaking_GetLobbyData(IntPtr self, ulong lobby, byte[] key);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamMatchmaking_RequestLobbyData(IntPtr self, ulong lobby);

    // ISteamNetworking (classic P2P)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamNetworking_SendP2PPacket(IntPtr self, ulong remote, byte[] data, uint size, int sendType, int channel);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamNetworking_IsP2PPacketAvailable(IntPtr self, out uint size, int channel);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamNetworking_ReadP2PPacket(IntPtr self, byte[] dest, uint destSize, out uint size, out ulong remote, int channel);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(IntPtr self, ulong remote);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamNetworking_CloseP2PSessionWithUser(IntPtr self, ulong remote);

    // ISteamUtils (async call polling)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamUtils_IsAPICallCompleted(IntPtr self, ulong call, [MarshalAs(UnmanagedType.I1)] out bool failed);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ISteamUtils_GetAPICallResult(IntPtr self, ulong call, byte[] buf, int size, int expectedCallback, [MarshalAs(UnmanagedType.I1)] out bool failed);

    static IntPtr user, friends, mm, net, utils;

    public static bool Available { get; private set; }
    public static string LastError { get; private set; } = "";

    public static bool TryInit()
    {
        if (Available) return true;
        try
        {
            InstallResolver();
            user = SteamAPI_SteamUser_v021();
            friends = SteamAPI_SteamFriends_v017();
            mm = SteamAPI_SteamMatchmaking_v009();
            net = SteamAPI_SteamNetworking_v006();
            utils = SteamAPI_SteamUtils_v010();
            if (user == IntPtr.Zero || friends == IntPtr.Zero || mm == IntPtr.Zero || net == IntPtr.Zero || utils == IntPtr.Zero)
            { LastError = "Steam interfaces not available (is Steam running?)"; return false; }
            if (SteamAPI_ISteamUser_GetSteamID(user) == 0) { LastError = "Not logged in to Steam"; return false; }
            Available = true;
            return true;
        }
        catch (Exception e) { LastError = e.GetType().Name + ": " + e.Message; return false; }
    }

    static string Utf8(IntPtr p) => p == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(p) ?? "";
    static byte[] Z(string s) { var b = Encoding.UTF8.GetBytes(s); System.Array.Resize(ref b, b.Length + 1); return b; }

    public static ulong MySteamId => SteamAPI_ISteamUser_GetSteamID(user);
    public static string MyName => Utf8(SteamAPI_ISteamFriends_GetPersonaName(friends));
    public static string NameOf(ulong id) => Utf8(SteamAPI_ISteamFriends_GetFriendPersonaName(friends, id));

    public const int LobbyFriendsOnly = 1;
    public static ulong CreateLobby(int maxMembers) => SteamAPI_ISteamMatchmaking_CreateLobby(mm, LobbyFriendsOnly, maxMembers);
    public static ulong JoinLobby(ulong lobby) => SteamAPI_ISteamMatchmaking_JoinLobby(mm, lobby);
    public static void LeaveLobby(ulong lobby) => SteamAPI_ISteamMatchmaking_LeaveLobby(mm, lobby);
    public static ulong LobbyOwner(ulong lobby) => SteamAPI_ISteamMatchmaking_GetLobbyOwner(mm, lobby);
    public static bool SetLobbyData(ulong lobby, string k, string v) => SteamAPI_ISteamMatchmaking_SetLobbyData(mm, lobby, Z(k), Z(v));
    public static string GetLobbyData(ulong lobby, string k) => Utf8(SteamAPI_ISteamMatchmaking_GetLobbyData(mm, lobby, Z(k)));
    static readonly HashSet<ulong> requestedLobbyData = new();
    /// "versus", "coop" or "" (not known yet). Asks Steam for a friend's lobby data the first time.
    public static string LobbyMode(ulong lobby)
    {
        string m = GetLobbyData(lobby, "pp_mode");
        if (m.Length == 0 && requestedLobbyData.Add(lobby)) SteamAPI_ISteamMatchmaking_RequestLobbyData(mm, lobby);
        return m;
    }

    public static void InviteDialog(ulong lobby) => SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog(friends, lobby);

    public static List<ulong> LobbyMembers(ulong lobby)
    {
        var list = new List<ulong>();
        int n = SteamAPI_ISteamMatchmaking_GetNumLobbyMembers(mm, lobby);
        for (int i = 0; i < n; i++) list.Add(SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex(mm, lobby, i));
        return list;
    }

    /// Friends currently in a Papers, Please lobby: (friend id, name, lobby id).
    public static List<(ulong id, string name, ulong lobby)> FriendsInLobbies()
    {
        const int Immediate = 4;
        var list = new List<(ulong, string, ulong)>();
        var buf = new byte[24];
        int n = SteamAPI_ISteamFriends_GetFriendCount(friends, Immediate);
        for (int i = 0; i < n; i++)
        {
            ulong f = SteamAPI_ISteamFriends_GetFriendByIndex(friends, i, Immediate);
            System.Array.Clear(buf);
            if (!SteamAPI_ISteamFriends_GetFriendGamePlayed(friends, f, buf)) continue;
            ulong gameId = BitConverter.ToUInt64(buf, 0);
            ulong lobby = BitConverter.ToUInt64(buf, 16);
            if ((gameId & 0xFFFFFF) == AppId && lobby != 0) list.Add((f, NameOf(f), lobby));
        }
        return list;
    }

    /// Polls an async call. Returns null while pending; otherwise (ok, buffer).
    public static (bool ok, byte[] data)? PollCall(ulong call, int callbackId, int size)
    {
        if (SteamPeek.TryTake(call, out bool pok, out byte[] pdata)) return (pok, pdata);
        if (!SteamAPI_ISteamUtils_IsAPICallCompleted(utils, call, out bool failed)) return failed ? (false, null) : null;
        var buf = new byte[size];
        bool got = SteamAPI_ISteamUtils_GetAPICallResult(utils, call, buf, size, callbackId, out bool failed2);
        return (got && !failed2, buf);
    }

    public const int SendUnreliableNoDelay = 1, SendReliable = 2;
    public static bool Send(ulong to, byte[] data, int len, bool reliable) =>
        SteamAPI_ISteamNetworking_SendP2PPacket(net, to, data, (uint)len, reliable ? SendReliable : SendUnreliableNoDelay, 0);

    static readonly byte[] rx = new byte[4096];
    public static bool TryRead(out ulong from, out byte[] data)
    {
        from = 0; data = null;
        if (!SteamAPI_ISteamNetworking_IsP2PPacketAvailable(net, out uint size, 0)) return false;
        if (!SteamAPI_ISteamNetworking_ReadP2PPacket(net, rx, (uint)rx.Length, out uint got, out from, 0)) return false;
        data = new byte[got];
        Buffer.BlockCopy(rx, 0, data, 0, (int)got);
        return true;
    }

    public static void Accept(ulong who) => SteamAPI_ISteamNetworking_AcceptP2PSessionWithUser(net, who);
    public static void Close(ulong who) => SteamAPI_ISteamNetworking_CloseP2PSessionWithUser(net, who);
}
