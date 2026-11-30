using System;
using System.Collections.Generic;
using HarmonyLib;
using PapersPleaseCoop.Net;

namespace PapersPleaseCoop.Game;

/// Game side of versus mode: same seed for everyone's Endless run, live score, end of run.
/// Several independent hooks feed the same state, because not every game method is reachable
/// through Harmony in this IL2CPP build (the Endless constructor hook did not fire in practice).
internal static class VersusGame
{
    internal static Versus Current;
    internal static play.day.Endless Tracked;
    internal static bool InOwnStart;                      // our own fadeToEndlessDay call
    internal static (string style, string course)? PlayPressed;   // PLAY on the Endless screen, handled by the runner
    internal static double LastEndlessScreenTime = -10;
    internal static bool OnEndlessScreen => UnityEngine.Time.realtimeSinceStartup - LastEndlessScreenTime < 0.5;
    static bool loggedTracking;

    static global::Game GameObj => ScreenMap.Hu?.game?.TryCast<global::Game>();

    public static data.EndlessLib Lib()
    {
        try { return GameObj?.bootstrap?.db?.endlessLib; } catch { return null; }
    }

    /// (id, display name) of every course or style in the game's Endless catalog.
    public static List<(string id, string name)> Courses() => Read(Lib()?.getCourses(), o => { var c = o.Cast<data.EndlessCourse>(); return (c.id, c.name); });
    public static List<(string id, string name)> Styles() => Read(Lib()?.getStyles(), o => { var c = o.Cast<data.EndlessStyle>(); return (c.id, c.name); });

    static List<(string, string)> Read(global::Array arr, Func<Il2CppSystem.Object, (string, string)> f)
    {
        var list = new List<(string, string)>();
        if (arr is null) return list;
        for (int i = 0; i < arr.length; i++)
        {
            try { var o = arr.__get(i); if (!(o is null)) list.Add(f(o)); } catch { }
        }
        return list;
    }

    /// Sends this game into the Endless run (style, course) with the round's seed.
    public static bool StartRun(string styleId, string courseId, Action<string> log)
    {
        try
        {
            var b = GameObj?.bootstrap;
            var lib = b?.db?.endlessLib;
            if (lib is null) { log("versus: game not ready (no Endless catalog)"); return false; }
            Tracked = null; loggedTracking = false;
            // Same seed generator state on every PC, so whatever seed the game draws for this run matches.
            if (Current != null && Current.PendingSeed != 0) b.endlessSeedGenRand = new app.Rand(Current.PendingSeed);
            var id = new data.EndlessId(lib, styleId, courseId);
            InOwnStart = true;
            try { b.gameTransition.fadeToEndlessDay(id); } finally { InOwnStart = false; }
            log($"versus: loading Endless {styleId}/{courseId}");
            return true;
        }
        catch (Exception e) { log("versus: could not start the Endless run: " + e.Message); return false; }
    }

    /// Adopts the running Endless (first one seen after a round starts) and reports its score.
    internal static void Observe(play.day.Endless e, string from)
    {
        var v = Current;
        if (v == null || !v.RoundActive || e is null) return;
        if (Tracked is null || Tracked.WasCollected)
        {
            Tracked = e;
            v.ActualSeed = e.randomSeed;
            if (!loggedTracking)
            {
                loggedTracking = true;
                Plugin.L.LogInfo($"[coop] versus: tracking my Endless run (seen in {from}), seed {e.randomSeed}, round seed {v.RoundSeed}");
            }
        }
        else if (Tracked.Pointer != e.Pointer) return;
        v.ReportLocal(e.score, Versus.StatePlaying);
    }

    /// Round over for everyone: end this game's run if it is still going (shows the results screen).
    /// Call from the runner's Update, never from inside a game hook.
    public static void EndLocalRun(Action<string> log)
    {
        var e = Tracked;
        if (e is null || e.WasCollected) return;
        try
        {
            if (!e.running) return;
            log($"versus: round over, ending my run (score {e.score})");
            e.end(null);
        }
        catch (Exception ex)
        {
            log("versus: could not end the run (" + ex.Message + "); going to the main menu");
            try { GameObj?.bootstrap?.gameTransition?.fadeToMainMenu(); } catch { }
        }
    }

    internal static void Finished(int score, bool quit, string from)
    {
        var v = Current;
        if (v == null || !v.RoundActive) return;
        var me = v.MyEntry;
        if (me.State >= Versus.StateFinished) return;
        Plugin.L.LogInfo($"[coop] versus: my run ended ({from}), score {score}{(quit ? " (quit)" : "")}");
        v.ReportLocal(score, quit ? Versus.StateQuit : Versus.StateFinished);
    }
}

[HarmonyPatch(typeof(play.day.Endless), nameof(play.day.Endless.__hx_ctor_play_day_Endless))]
static class EndlessSeedCtor
{
    static void Prefix(ref int __6)
    {
        var v = VersusGame.Current;
        if (v == null || v.PendingSeed == 0) return;
        Plugin.L.LogInfo($"[coop] versus: Endless constructor seed {__6} -> {v.PendingSeed}");
        __6 = v.PendingSeed;
    }
}

[HarmonyPatch(typeof(play.day.Endless), nameof(play.day.Endless.start))]
static class EndlessSeedStart
{
    static void Prefix(play.day.Endless __instance)
    {
        var v = VersusGame.Current;
        if (v == null || !v.RoundActive) return;
        if (v.PendingSeed != 0)
        {
            Plugin.L.LogInfo($"[coop] versus: Endless.start seed {__instance.randomSeed} -> {v.PendingSeed}");
            __instance.randomSeed = v.PendingSeed;
            v.PendingSeed = 0;
        }
        VersusGame.Tracked = null;
        VersusGame.Observe(__instance, "start");
    }
}

[HarmonyPatch(typeof(play.day.Endless), nameof(play.day.Endless.update))]
static class EndlessScoreUpdate
{
    static void Postfix(play.day.Endless __instance) => VersusGame.Observe(__instance, "update");
}

[HarmonyPatch(typeof(play.day.border.EndlessScoreboard), nameof(play.day.border.EndlessScoreboard.update))]
static class EndlessScoreboardUpdate
{
    static void Postfix(play.day.border.EndlessScoreboard __instance)
    {
        try { VersusGame.Observe(__instance.endless, "scoreboard"); } catch { }
    }
}

[HarmonyPatch(typeof(play.day.Endless), nameof(play.day.Endless.end))]
static class EndlessEnd
{
    static void Prefix(play.day.Endless __instance, Il2CppSystem.Object __0)
    {
        bool quit = !(__0 is null) && __0.ToString() == "True";
        VersusGame.Observe(__instance, "end");
        VersusGame.Finished(__instance.score, quit, "Endless.end");
    }
}

// The results screen: the game's own verdict that the run is over, with the final score.
[HarmonyPatch(typeof(play.GameTransition), nameof(play.GameTransition.fadeToEndlessResult))]
static class EndlessResultScreen
{
    static void Prefix(play.day.EndlessResult __0)
    {
        if (__0 is null) return;
        VersusGame.Finished(__0.score, false, "results screen");
    }
}

// PLAY on the built-in Endless screen: in a versus lobby with friends it starts a synced round instead.
[HarmonyPatch(typeof(play.GameTransition), nameof(play.GameTransition.fadeToEndlessDay))]
static class EndlessPlayButton
{
    static bool Prefix(data.EndlessId __0)
    {
        if (VersusGame.InOwnStart || __0 is null) return true;
        var v = VersusGame.Current;
        if (v == null || !v.Enabled || !v.HasOpponents) return true;     // solo: play normally
        if (v.RoundActive) return false;                                 // a round is already starting
        VersusGame.PlayPressed = (__0.styleId, __0.courseId);
        Plugin.L.LogInfo($"[coop] versus: PLAY pressed on the Endless screen ({__0.styleId}/{__0.courseId})");
        return false;
    }
}

[HarmonyPatch(typeof(play.screen.EndlessScreen), nameof(play.screen.EndlessScreen.update))]
static class EndlessScreenSeen
{
    static void Postfix() => VersusGame.LastEndlessScreenTime = UnityEngine.Time.realtimeSinceStartup;
}
