using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;

namespace PapersPleaseCoop.Steam;

/// The game's Steamworks.NET pulls every Steam callback itself (manual dispatch) and drops the ones it
/// never registered, such as "a friend accepted your lobby invite" and our lobby create/join results.
/// A postfix on its GetNextCallback lets us read each callback right after the game receives it,
/// without consuming it.
internal static class SteamPeek
{
    const int GameLobbyJoinRequested = 333;   // { CSteamID lobby; CSteamID friend; }
    const int SteamAPICallCompleted = 703;    // { SteamAPICall_t call; int callbackId; uint size; }

    public static bool Installed { get; private set; }
    public static ulong PendingInviteLobby;   // set when the player accepts a Steam invite in-game

    static readonly Dictionary<ulong, (int id, int size)> watched = new();
    static readonly Dictionary<ulong, (bool ok, byte[] data)> captured = new();

    [DllImport("steam_api64", CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    static extern bool SteamAPI_ManualDispatch_GetAPICallResult(int pipe, ulong call, byte[] buf, int size, int expected, [MarshalAs(UnmanagedType.I1)] out bool failed);

    public static void Install(Harmony harmony)
    {
        try
        {
            SteamApi.InstallResolver();
            var target = typeof(Steamworks.NativeMethods).GetMethod("SteamAPI_ManualDispatch_GetNextCallback", BindingFlags.Public | BindingFlags.Static);
            if (target == null) { Plugin.L.LogWarning("[coop] Steam peek: GetNextCallback not found; invites while in game won't work"); return; }
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(SteamPeek).GetMethod(nameof(Postfix), BindingFlags.NonPublic | BindingFlags.Static)));
            Installed = true;
            Plugin.L.LogInfo("[coop] Steam peek installed (in-game invites, reliable lobby results)");
        }
        catch (Exception e) { Plugin.L.LogWarning("[coop] Steam peek not installed: " + e.Message); }
    }

    /// Ask for an async call's result to be captured when Steam announces it.
    public static void Watch(ulong call, int callbackId, int size) { lock (watched) watched[call] = (callbackId, size); }

    public static bool TryTake(ulong call, out bool ok, out byte[] data)
    {
        lock (watched)
        {
            if (captured.TryGetValue(call, out var r)) { captured.Remove(call); watched.Remove(call); ok = r.ok; data = r.data; return true; }
        }
        ok = false; data = null; return false;
    }

    static void Postfix(Steamworks.HSteamPipe __0, IntPtr __1, bool __result)
    {
        if (!__result || __1 == IntPtr.Zero) return;
        try
        {
            int id = Marshal.ReadInt32(__1, 4);
            IntPtr param = Marshal.ReadIntPtr(__1, 8);
            if (param == IntPtr.Zero) return;
            if (id == GameLobbyJoinRequested)
            {
                ulong lobby = (ulong)Marshal.ReadInt64(param, 0), friend = (ulong)Marshal.ReadInt64(param, 8);
                PendingInviteLobby = lobby;
                Plugin.L.LogInfo($"[coop] Steam invite accepted: join lobby {lobby} (from friend {friend})");
            }
            else if (id == SteamAPICallCompleted)
            {
                ulong call = (ulong)Marshal.ReadInt64(param, 0);
                (int id, int size) w;
                lock (watched) { if (!watched.TryGetValue(call, out w)) return; }
                var buf = new byte[w.size];
                bool got = SteamAPI_ManualDispatch_GetAPICallResult(__0.m_HSteamPipe, call, buf, w.size, w.id, out bool failed);
                lock (watched) captured[call] = (got && !failed, buf);
            }
        }
        catch (Exception e) { Plugin.L.LogWarning("[coop] Steam peek: " + e.Message); }
    }
}
