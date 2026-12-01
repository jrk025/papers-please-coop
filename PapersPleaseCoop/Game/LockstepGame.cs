using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using PapersPleaseCoop.Net;
using UnityEngine;

namespace PapersPleaseCoop.Game;

/// Saves during a co-op game live in memory: every copy starts from the same save strings (the host's
/// co-op save), and nothing is written to anyone's real save folder while co-op runs. The host also
/// writes them to its co-op save folder (CoopSave).
internal static class CoopDisk
{
    public static Dictionary<string, string> Files;   // null = normal disk
    public static bool Active => Files != null;

    /// The game's own save folder, or null.
    public static string RealSaveDir()
    {
        var disk = ScreenMap.Hu?.platformDisk;
        if (disk is null) return null;
        string dir = disk.saveDir;
        if (string.IsNullOrEmpty(dir)) dir = disk.getDocumentsDirectory();
        return string.IsNullOrEmpty(dir) ? null : dir;
    }

    /// Host side: read the host's real save strings (call while Files == null).
    public static Dictionary<string, string> ReadAllReal()
    {
        var files = new Dictionary<string, string>();
        var disk = ScreenMap.Hu?.platformDisk;
        if (disk is null) return files;
        string dir = RealSaveDir();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { Plugin.L.LogWarning($"[coop] save dir not found: '{dir}'"); return files; }
        foreach (var path in Directory.GetFiles(dir, "*.sav"))
        {
            string key = Path.GetFileNameWithoutExtension(path);
            string v = disk.getPersistentString(key);
            if (v != null) files[key] = v;
        }
        Plugin.L.LogInfo($"[coop] read {files.Count} save strings from the host's save folder");
        return files;
    }
}

[HarmonyPatch(typeof(HostUnity.UnityPlatformDisk), nameof(HostUnity.UnityPlatformDisk.getPersistentString))]
static class CoopDiskGet
{
    static bool Prefix(string name, ref string __result)
    {
        if (!CoopDisk.Active) return true;
        __result = CoopDisk.Files.TryGetValue(name, out var v) ? v : null;
        return false;
    }
}

[HarmonyPatch(typeof(HostUnity.UnityPlatformDisk), nameof(HostUnity.UnityPlatformDisk.setPersistentString))]
static class CoopDiskSet
{
    static bool Prefix(string name, string value)
    {
        if (!CoopDisk.Active) return true;
        // null removes the string; a missing key reads back as null on every copy alike.
        if (value == null) CoopDisk.Files.Remove(name); else CoopDisk.Files[name] = value;
        CoopSave.OnGameWrite(name, value);
        return false;
    }
}

/// Seed and clock control for a deterministic game.
internal static class Determinism
{
    public static bool Active;
    public static int Seed;
    static double savedFixed = double.NaN;

    public static void Enable(int seed)
    {
        Active = true; Seed = seed;
        if (double.IsNaN(savedFixed)) savedFixed = app.Clock.fixedFrameDelta;
        app.Clock.fixedFrameDelta = 1.0 / 60.0;
        ClockProbe.Logged = 0;
        Plugin.L.LogInfo($"[coop] determinism on: seed={seed}, Clock.fixedFrameDelta {savedFixed} -> {app.Clock.fixedFrameDelta}");
    }

    public static void Disable()
    {
        if (!Active) return;
        Active = false;
        if (!double.IsNaN(savedFixed)) app.Clock.fixedFrameDelta = savedFixed;
    }
}

[HarmonyPatch(typeof(play.Bootstrap), nameof(play.Bootstrap.__hx_ctor_play_Bootstrap))]
static class BootstrapSeed
{
    static void Prefix(ref int __3)
    {
        if (!Determinism.Active) return;
        Plugin.L.LogInfo($"[coop] Bootstrap seed {__3} -> {Determinism.Seed}");
        __3 = Determinism.Seed;
    }
}

[HarmonyPatch(typeof(app.Clock), nameof(app.Clock.update))]
static class ClockProbe
{
    internal static int Logged = 99;
    static void Postfix(app.Clock __instance)
    {
        if (Logged >= 6) return;
        Logged++;
        Plugin.L.LogInfo($"[coop] clock check: dt={__instance.dt:0.#####} time={__instance.time:0.###} frame={__instance.frameCount}");
    }
}

// Keep each player's own window mode even though co-op uses the host's settings.
[HarmonyPatch(typeof(HostUnity.UnityPlatformSys), nameof(HostUnity.UnityPlatformSys.setFullscreen))]
static class KeepWindowMode
{
    static bool Prefix() => !CoopDisk.Active;
}

// During lockstep the game's own cursor would show the host's pointer late; the overlay draws all cursors.
[HarmonyPatch(typeof(play.ui.CursorEnt), nameof(play.ui.CursorEnt.draw))]
static class HideGameCursor
{
    static bool Prefix() => !(LockstepGate.Ls?.Running ?? false);
}

/// Desk items: multitouch on in co-op (so players 2-3 can grab papers), and tracked for the state hash.
[HarmonyPatch(typeof(play.day.booth.DeskItem), nameof(play.day.booth.DeskItem.react))]
static class DeskItems
{
    internal static readonly List<play.day.booth.DeskItem> Seen = new();

    static void Prefix(play.day.booth.DeskItem __instance)
    {
        if (Determinism.Active && !__instance.multitouchEnabled) __instance.multitouchEnabled = true;
    }

    static void Postfix(play.day.booth.DeskItem __instance)
    {
        if (LockstepGate.InStep) Seen.Add(__instance);
    }
}

internal static class StateHash
{
    const uint Prime = 16777619;
    static uint Mix(uint h, int v) { unchecked { for (int i = 0; i < 4; i++) { h ^= (byte)(v >> (i * 8)); h *= Prime; } } return h; }
    static uint Mix(uint h, string s) { foreach (char c in s ?? "") h = Mix(h, c); return h; }

    public static uint Compute(int frame, out string detail)
    {
        uint h = 2166136261;
        h = Mix(h, frame);
        string screen = "";
        try
        {
            var g = ScreenMap.Hu?.game?.TryCast<global::Game>();
            var gs = g?.gameScreen;
            if (!(gs is null)) screen = gs.GetIl2CppType().Name;
        }
        catch { screen = "?"; }
        h = Mix(h, screen);
        int n = 0;
        foreach (var d in DeskItems.Seen)
        {
            try
            {
                var r = d.worldRect();
                h = Mix(h, d.id); h = Mix(h, (int)System.Math.Round(r.x * 16)); h = Mix(h, (int)System.Math.Round(r.y * 16));
                n++;
            }
            catch { }
        }
        detail = $"screen={screen} deskItems={n}";
        return h;
    }
}

/// Runs the game one lockstep frame at a time (60 per second), and only when that frame's inputs are known.
[HarmonyPatch(typeof(HostUnity), nameof(HostUnity.Update))]
static class LockstepGate
{
    internal static Lockstep Ls;
    internal static bool InStep;
    static float budget;
    const float Step = 1f / 60f;
    static double lastLog;

    static bool Prefix(HostUnity __instance)
    {
        ScreenMap.Hu = __instance;
        if (Ls == null || !Ls.Running) return true;
        budget = System.Math.Min(budget + Time.unscaledDeltaTime, 0.1f);
        if (budget < Step - 0.002f) return false;
        if (!Ls.TryBeginFrame()) return false;
        budget = System.Math.Max(0, budget - Step);
        DeskItems.Seen.Clear();
        InStep = true;
        return true;
    }

    static void Postfix()
    {
        if (!InStep) return;
        InStep = false;
        int f = Ls.Frame;
        uint h = f % Lockstep.HashEvery == 0 ? StateHash.Compute(f, out var detail) : 0;
        if (f % 600 == 0 && Time.realtimeSinceStartup - lastLog > 5)
        {
            lastLog = Time.realtimeSinceStartup;
            StateHash.Compute(f, out var d2);
            Plugin.L.LogInfo($"[coop] lockstep frame {f} hash {h:x8} {d2} stalls={Ls.Stalls} desyncs={Ls.Desyncs}");
        }
        Ls.EndFrame(h);
    }
}

/// Feeds the lockstep frame's inputs to the game: pointer slot N = player N.
internal static class LockstepInput
{
    public static void Apply(app.ent.HostState hs, PInput[] frame)
    {
        for (int slot = 0; slot < Session.MaxPlayers && slot < hs.hostPointers.length; slot++)
        {
            var hp = hs.hostPointers.__get(slot).Cast<app.ent.HostPointer>();
            var p = frame[slot];
            hp.fromTouch = false;
            if (p.Valid) { hp.worldPos = new app.vis.PointData(p.X, p.Y); hp.down = p.Down; }
            else { hp.worldPos = new app.vis.PointData(-100, -100); hp.down = false; }
        }
        // No keyboard in co-op: every copy sees no keys held.
        if (hs.keyDowns.length > 0) hs.keyDowns.resize(0);
    }
}
