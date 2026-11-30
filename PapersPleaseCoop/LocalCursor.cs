using System;
using HarmonyLib;
using PapersPleaseCoop.Game;
using PapersPleaseCoop.Net;
using UnityEngine;

namespace PapersPleaseCoop;

/// Runs before the game reads its input each frame:
///  - samples the local player's real mouse straight from Unity (or the test bot),
///  - in a lockstep game, submits it for a later frame and replaces the game's pointers with the
///    frame's merged inputs (slot N = player N),
///  - otherwise just keeps clicks on the co-op panel from reaching the game.
[HarmonyPatch(typeof(app.ent.Input), nameof(app.ent.Input.update))]
static class LocalCursor
{
    internal static CursorState Current;
    internal static float RealX, RealY;
    internal static bool RealValid;

    static void Prefix(app.ent.HostState __0)
    {
        try
        {
            var m = UnityEngine.Input.mousePosition;
            var gui = new Vector2(m.x, Screen.height - m.y);
            RealValid = ScreenMapExt.TryGuiToWorld(gui, out RealX, out RealY);
            bool down = UnityEngine.Input.GetMouseButton(0) && !CoopRunner.MouseOverPanel;
            Current = Plugin.Args.Bot ? Bot.Next() : new CursorState { X = RealX, Y = RealY, Down = down, Valid = RealValid };

            var ls = LockstepGate.Ls;
            if (LockstepGate.InStep && ls != null && ls.Running)
            {
                ls.SubmitLocal(new PInput { X = Current.X, Y = Current.Y, Down = Current.Down, Valid = Current.Valid });
                LockstepInput.Apply(__0, ls.Current);
            }
            else if (CoopRunner.MouseOverPanel)
            {
                __0.hostPointers.__get(0).Cast<app.ent.HostPointer>().down = false;
            }
        }
        catch (Exception e) { Plugin.L.LogError("LocalCursor: " + e); }
    }
}

/// Test bot (--coop-bot): wanders the middle of the screen, alternating clicks and drags.
/// Stays away from the corners (quit button, settings).
static class Bot
{
    static readonly System.Random rng = new();
    static float x = 285, y = 160, tx = 285, ty = 160;
    static double next, downUntil;
    static bool dragging, clicked;

    // --coop-bot-script: (lockstep frame, world x, world y) clicks from the title screen into day 1:
    // STORY, NEW, then NEXT through the intro and WALK TO WORK. Positions measured from screenshots.
    static readonly (int frame, float x, float y)[] Day1Script =
    {
        (120, 281, 245), (300, 36, 89),
        (540, 282, 298), (780, 282, 298), (1020, 282, 298), (1260, 282, 298),
        (1500, 282, 298), (1740, 282, 298), (1980, 282, 298), (2220, 282, 298),
    };

    public static CursorState Next()
    {
        var ls = LockstepGate.Ls;
        if (Plugin.Args.BotScript && ls != null && ls.Running && ls.Frame < 2400)
        {
            foreach (var st in Day1Script)
            {
                if (ls.Frame < st.frame - 30 || ls.Frame >= st.frame + 6) continue;
                x = st.x; y = st.y;
                return new CursorState { X = x, Y = y, Down = ls.Frame >= st.frame, Valid = true };
            }
            return new CursorState { X = x, Y = y, Down = false, Valid = true };
        }
        double t = Time.realtimeSinceStartup;
        if (t > next)
        {
            dragging = rng.Next(2) == 0;
            clicked = false;
            tx = 100 + rng.Next(371); ty = 60 + rng.Next(241);
            next = t + 1.5 + rng.NextDouble();
        }
        float dx = tx - x, dy = ty - y, dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist > 0.01f) { float s = MathF.Min(4f, dist) / dist; x += dx * s; y += dy * s; }
        bool arrived = dist < 3;
        bool down;
        if (dragging) down = !arrived;
        else
        {
            if (arrived && !clicked) { clicked = true; downUntil = t + 0.12; }
            down = t < downUntil;
        }
        return new CursorState { X = x, Y = y, Down = down, Valid = true };
    }
}
