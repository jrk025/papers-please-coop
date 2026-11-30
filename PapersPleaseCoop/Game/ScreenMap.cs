using System;
using HarmonyLib;
using UnityEngine;

namespace PapersPleaseCoop.Game;

/// Maps game world coordinates (Pointer.worldPos) to IMGUI screen coordinates.
/// The game renders its world into a RenderTexture shown on HostUnity.screenQuad, so the quad's
/// on-screen rectangle is the world rectangle.
internal static class ScreenMap
{
    internal static HostUnity Hu;   // set by HostUnityCapture every frame
    static Camera cam;
    static bool loggedSetup;
    internal static Camera Cam => Ensure() ? cam : null;

    static bool Ensure()
    {
        if (Hu is null || Hu.WasCollected) return false;
        if (!(cam is null) && !cam.WasCollected) return true;
        cam = null;
        string how = "";
        try { var ppc = Hu.pixelPerfectCamera; if (!(ppc is null)) { cam = ppc.GetComponent<Camera>(); how = "pixelPerfectCamera"; } }
        catch (Exception e) { how = "ppc failed: " + e.GetType().Name; }
        if (cam is null) { try { cam = Camera.main; how += " / Camera.main"; } catch (Exception e) { how += " / main failed: " + e.GetType().Name; } }
        if (cam is null)
        {
            try { var all = Camera.allCameras; if (all != null && all.Length > 0) { cam = all[0]; how += " / allCameras[0]"; } }
            catch (Exception e) { how += " / allCameras failed: " + e.GetType().Name; }
        }
        if (!loggedSetup) { loggedSetup = true; Plugin.L.LogInfo($"[coop] screen map camera: {(cam is null ? "NONE" : cam.name)} via {how}"); }
        return !(cam is null);
    }

    public static bool TryWorldSize(out float w, out float h)
    {
        w = h = 0;
        if (Hu is null || Hu.WasCollected) return false;
        var g = Hu.game?.TryCast<global::Game>();
        if (!(g is null)) { w = (float)g.width(); h = (float)g.height(); }
        return w > 0 && h > 0;
    }

    /// Screen rectangle of the game image in IMGUI coordinates (origin top-left).
    public static bool TryGameRect(out Rect r)
    {
        r = default;
        if (!Ensure()) return false;
        var quad = Hu.screenQuad;
        if (quad is null) return false;
        var b = quad.bounds;
        Vector3 a = cam.WorldToScreenPoint(b.min), c = cam.WorldToScreenPoint(b.max);
        float xMin = System.Math.Min(a.x, c.x), xMax = System.Math.Max(a.x, c.x);
        float yMin = System.Math.Min(a.y, c.y), yMax = System.Math.Max(a.y, c.y);
        r = new Rect(xMin, Screen.height - yMax, xMax - xMin, yMax - yMin);
        return r.width > 1 && r.height > 1;
    }

    public static bool TryWorldToGui(float wx, float wy, out Vector2 gui)
    {
        gui = default;
        if (!TryWorldSize(out float w, out float h) || !TryGameRect(out Rect r)) return false;
        gui = new Vector2(r.x + wx / w * r.width, r.y + wy / h * r.height);
        return true;
    }
}

internal static class ScreenMapExt
{
    /// IMGUI pixel position -> game world coordinates.
    public static bool TryGuiToWorld(Vector2 gui, out float wx, out float wy)
    {
        wx = wy = 0;
        if (!ScreenMap.TryWorldSize(out float w, out float h) || !ScreenMap.TryGameRect(out Rect r)) return false;
        wx = (gui.x - r.x) / r.width * w;
        wy = (gui.y - r.y) / r.height * h;
        return true;
    }
}
