using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using PapersPleaseCoop.Game;
using PapersPleaseCoop.Net;

namespace PapersPleaseCoop;

[BepInPlugin(Guid, "Papers Please Co-op", Ver)]
public class Plugin : BasePlugin
{
    public const string Guid = "papersplease.coop", Ver = "0.3.7";
    internal static ManualLogSource L;
    internal static string TestSaveDir = "";
    internal static Args Args;

    public override void Load()
    {
        L = Log;
        TestSaveDir = Config.Bind("Debug", "TestSaveDir", "",
            "If set, the game saves here instead of its normal folder. Only for test copies.").Value;
        Args = Args.Parse(Il2CppSystem.Environment.GetCommandLineArgs());
        BepInEx.Logging.Logger.Listeners.Add(new ErrorCatcher());
        var harmony = new Harmony(Guid);
        harmony.PatchAll(typeof(Plugin).Assembly);
        Steam.SteamPeek.Install(harmony);
        AddComponent<CoopRunner>();
        // Test switch --coop-quit-after: CoopRunner quits normally; this ends a hung test copy too.
        if (Args.QuitAfterSeconds > 0)
        {
            int ms = (Args.QuitAfterSeconds + 20) * 1000;
            new System.Threading.Thread(() =>
            {
                System.Threading.Thread.Sleep(ms);
                L.LogWarning("test switch: still running after --coop-quit-after, ending the process");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }) { IsBackground = true }.Start();
        }
        L.LogInfo($"Papers Please Co-op {Ver} loaded. Args: {Args}. Test save dir: '{TestSaveDir}'");
    }
}

internal sealed class Args
{
    public int UdpHostPort, UdpJoinPort;
    public string Name;
    public bool Bot, BotScript, Versus;
    public ulong ConnectLobby;
    // Test switches: host a Steam lobby on start, open the panel on start, leave after N seconds.
    public bool SteamHost, PanelOpen;
    public int AutoCloseSeconds, AutoStartGameSeconds, QuitAfterSeconds;

    public static Args Parse(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray argv)
    {
        var a = new Args();
        for (int i = 0; i < argv.Length; i++)
        {
            string s = argv[i], next = i + 1 < argv.Length ? argv[i + 1] : null;
            switch (s)
            {
                case "--coop-udp-host": int.TryParse(next, out a.UdpHostPort); i++; break;
                case "--coop-udp-join": int.TryParse(next, out a.UdpJoinPort); i++; break;
                case "--coop-name": a.Name = next; i++; break;
                case "--coop-bot": a.Bot = true; break;
                case "--coop-versus": a.Versus = true; break;
                case "--coop-bot-script": a.Bot = true; a.BotScript = true; break;
                case "+connect_lobby": ulong.TryParse(next, out a.ConnectLobby); i++; break;
                case "--coop-steam-host": a.SteamHost = true; break;
                case "--coop-panel": a.PanelOpen = true; break;
                case "--coop-auto-close": int.TryParse(next, out a.AutoCloseSeconds); i++; break;
                case "--coop-autostart-game": int.TryParse(next, out a.AutoStartGameSeconds); i++; break;
                case "--coop-quit-after": int.TryParse(next, out a.QuitAfterSeconds); i++; break;
            }
        }
        return a;
    }

    public override string ToString() =>
        $"udpHost={UdpHostPort} udpJoin={UdpJoinPort} name={Name ?? "-"} bot={Bot} connectLobby={ConnectLobby} " +
        $"steamHost={SteamHost} panel={PanelOpen} autoClose={AutoCloseSeconds}";
}

[HarmonyPatch(typeof(app.CommandLine), nameof(app.CommandLine.fromArgs))]
static class SaveDirPatch
{
    static void Postfix(app.CommandLine __result)
    {
        if (string.IsNullOrEmpty(Plugin.TestSaveDir)) return;
        __result.savedir = Plugin.TestSaveDir;
        Plugin.L.LogInfo($"saves redirected to {Plugin.TestSaveDir}");
    }
}

