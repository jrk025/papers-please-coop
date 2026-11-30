using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;

namespace PapersPleaseCoop.Probe;

// Test plugin for the shared-desk idea:
//  1. Redirects saves to a test folder (never the owner's real saves).
//  2. Tracks live desk items.
//  3. Injects a fake pointer into a spare HostState slot and drags a desk item,
//     then logs whether the item moved. Runs automatically once papers are on the desk;
//     F6 reruns the whole sequence.
[BepInPlugin("papersplease.coop.probe", "Papers Please Coop Probe", "0.0.2")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource L;
    internal static string SaveDir;

    public override void Load()
    {
        L = Log;
        SaveDir = System.IO.Path.GetFullPath(System.IO.Path.Combine(Paths.GameRootPath, "..", "..", "test-saves"))
                  + System.IO.Path.DirectorySeparatorChar;
        new Harmony("papersplease.coop.probe").PatchAll(typeof(Plugin).Assembly);
        L.LogInfo($"probe 0.0.2 loaded; save dir -> {SaveDir}");
    }
}

[HarmonyPatch(typeof(app.CommandLine), nameof(app.CommandLine.fromArgs))]
static class SaveDirPatch
{
    static void Postfix(app.CommandLine __result)
    {
        Plugin.L.LogInfo($"CommandLine.fromArgs: savedir was '{__result.savedir}', forcing '{Plugin.SaveDir}'");
        __result.savedir = Plugin.SaveDir;
    }
}

[HarmonyPatch(typeof(play.day.booth.DeskItem), nameof(play.day.booth.DeskItem.react))]
static class DeskItemTrack
{
    internal static readonly List<play.day.booth.DeskItem> Seen = new();

    // Experiment 2: turn on the tablet build's per-item multitouch so pointers 1-2 can grab items.
    static void Prefix(play.day.booth.DeskItem __instance)
    {
        if (!__instance.multitouchEnabled) __instance.multitouchEnabled = true;
    }

    static void Postfix(play.day.booth.DeskItem __instance)
    {
        foreach (var d in Seen) if (d.Pointer == __instance.Pointer) return;
        Seen.Add(__instance);
    }
}

class DragTest
{
    public int Slot; public bool Touch; public string Name;
    public int Frame;
    public play.day.booth.DeskItem Item;
    public double StartX, StartY, Rx, Ry;
    public bool SawDragging, SawCapture;
}

[HarmonyPatch(typeof(app.ent.Input), nameof(app.ent.Input.update))]
static class InputPatch
{
    const double DX = 150, DY = 40;
    static List<play.day.booth.DeskItem> lastFrameItems = new();
    static readonly Queue<DragTest> queue = new();
    static DragTest cur;
    static bool autoDone;
    static int itemsVisibleFrames;
    static int calls;

    static void Enqueue()
    {
        queue.Clear();
        queue.Enqueue(new DragTest { Slot = 1, Touch = false, Name = "slot1-mouse" });
        queue.Enqueue(new DragTest { Slot = 2, Touch = false, Name = "slot2-mouse" });
        queue.Enqueue(new DragTest { Slot = 1, Touch = true, Name = "slot1-touch" });
        queue.Enqueue(new DragTest { Slot = 0, Touch = false, Name = "slot0-control" });
        Plugin.L.LogInfo("drag test sequence queued");
    }

    static app.ent.HostPointer HostPtr(app.ent.HostState hs, int slot) =>
        hs.hostPointers.__get(slot).Cast<app.ent.HostPointer>();

    static app.ent.Pointer GamePtr(app.ent.Input input, int slot) =>
        input.pointers.__get(slot).Cast<app.ent.Pointer>();

    static play.day.booth.DeskItem PickItem()
    {
        foreach (var d in lastFrameItems)
            if (d.visible && !d.dragging) return d;
        return null;
    }

    static void Prefix(app.ent.Input __instance, app.ent.HostState __0)
    {
        calls++;
        lastFrameItems = new List<play.day.booth.DeskItem>(DeskItemTrack.Seen);
        DeskItemTrack.Seen.Clear();

        try
        {
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F6)) { Enqueue(); autoDone = true; }

            int visible = 0;
            foreach (var d in lastFrameItems) if (d.visible) visible++;
            itemsVisibleFrames = visible > 0 ? itemsVisibleFrames + 1 : 0;
            if (!autoDone && itemsVisibleFrames == 120)
            {
                Plugin.L.LogInfo($"{visible} visible desk items for 120 frames: " + string.Join(", ", lastFrameItems.ConvertAll(d => $"{d.id}(vis={d.visible},mt={d.multitouchEnabled})")));
                Enqueue(); autoDone = true;
            }

            if (cur == null && queue.Count > 0)
            {
                cur = queue.Dequeue();
                cur.Item = PickItem();
                if (cur.Item == null) { Plugin.L.LogWarning($"[{cur.Name}] no visible idle desk item, skipped"); cur = null; return; }
                var r = cur.Item.worldRect();
                cur.Rx = r.x; cur.Ry = r.y;
                cur.StartX = r.x + r.w / 2; cur.StartY = r.y + r.h / 2;
                var hp0 = HostPtr(__0, 0);
                Plugin.L.LogInfo($"[{cur.Name}] item {cur.Item.id} rect=({r.x:0},{r.y:0},{r.w:0},{r.h:0}) mt={cur.Item.multitouchEnabled}; real mouse at ({(hp0.worldPos?.x ?? 0):0},{(hp0.worldPos?.y ?? 0):0})");
            }
            if (cur == null) return;

            int f = cur.Frame++;
            var hp = HostPtr(__0, cur.Slot);
            double t = System.Math.Clamp((f - 10) / 30.0, 0, 1);
            double x = cur.StartX + DX * t, y = cur.StartY + DY * t;
            hp.worldPos = new app.vis.PointData(x, y);
            hp.fromTouch = cur.Touch;
            hp.down = f >= 5 && f < 45;
        }
        catch (Exception e) { Plugin.L.LogError(e); cur = null; }
    }

    static void Postfix(app.ent.Input __instance, app.ent.HostState __0)
    {
        if (calls == 1) Plugin.L.LogInfo($"POINTER_COUNT={app.ent.Input.POINTER_COUNT} pointers={__instance.pointers.length} hostPointers={__0.hostPointers.length}");
        if (cur == null) return;
        try
        {
            var gp = GamePtr(__instance, cur.Slot);
            if (cur.Frame == 6 || cur.Frame == 25)
                Plugin.L.LogInfo($"[{cur.Name}] f{cur.Frame}: game pointer down={gp.down} pos=({(gp.worldPos?.x ?? 0):0},{(gp.worldPos?.y ?? 0):0}) capturing={(gp.capturingEnt == null ? "none" : gp.capturingEnt.Pointer == cur.Item.Pointer ? "ITEM" : "other")} item.dragging={cur.Item.dragging}");
            if (cur.Item.dragging) cur.SawDragging = true;
            if (gp.capturingEnt != null && gp.capturingEnt.Pointer == cur.Item.Pointer) cur.SawCapture = true;
            if (cur.Frame >= 75)
            {
                var r = cur.Item.worldRect();
                double mx = r.x - cur.Rx, my = r.y - cur.Ry;
                bool moved = System.Math.Abs(mx) > 20 || System.Math.Abs(my) > 10;
                Plugin.L.LogInfo($"[{cur.Name}] RESULT moved={moved} delta=({mx:0},{my:0}) wanted=({DX},{DY}) sawDragging={cur.SawDragging} sawCapture={cur.SawCapture}");
                cur = null;
            }
        }
        catch (Exception e) { Plugin.L.LogError(e); cur = null; }
    }
}
