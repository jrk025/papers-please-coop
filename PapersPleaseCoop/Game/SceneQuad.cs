using System;
using UnityEngine;

namespace PapersPleaseCoop.Game;

/// A textured quad in the scene, cloned from HostUnity.phantomCursor (the game's own on-screen
/// cursor quad for recordings), positioned in screen pixels (IMGUI coordinates, origin top-left).
internal sealed class SceneQuad
{
    GameObject go;
    Transform tr;
    Material mat;
    Vector3 meshCenter, meshSize;
    float z;
    Texture2D shown;
    static bool loggedInfo;

    public static SceneQuad Create(string name)
    {
        var hu = ScreenMap.Hu;
        if (hu is null || hu.WasCollected) return null;
        MeshRenderer src = hu.phantomCursor;
        string from = "phantomCursor";
        if (src is null) { src = hu.screenQuad; from = "screenQuad"; }
        if (src is null) return null;

        var q = new SceneQuad();
        var cloneObj = UnityEngine.Object.Instantiate(src.gameObject.Cast<UnityEngine.Object>());
        q.go = cloneObj.Cast<GameObject>();
        q.go.name = "PPCoop_" + name;
        q.tr = q.go.transform;
        var mr = q.go.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<MeshRenderer>()).Cast<MeshRenderer>();
        q.mat = mr.material;
        var mf = q.go.GetComponent(Il2CppInterop.Runtime.Il2CppType.Of<MeshFilter>()).Cast<MeshFilter>();
        var b = mf.sharedMesh.bounds;
        q.meshCenter = b.center; q.meshSize = b.size;
        // Halfway between the camera and the game's screen quad, so we're always in front of it.
        var cam = ScreenMap.Cam;
        float screenZ = hu.screenQuad is null ? 0f : hu.screenQuad.transform.position.z;
        q.z = cam is null ? screenZ - 1f : (cam.transform.position.z + screenZ) * 0.5f;
        mr.sortingOrder = 1000;
        q.go.SetActive(false);

        if (!loggedInfo)
        {
            loggedInfo = true;
            Plugin.L.LogInfo($"[coop] scene quads cloned from {from}: mesh center={b.center} size={b.size} z={q.z} " +
                             $"shader={(q.mat.shader is null ? "?" : q.mat.shader.name)} srcActive={src.gameObject.activeSelf} " +
                             $"screenQuad z={hu.screenQuad?.transform.position.z} camera z={ScreenMap.Cam?.transform.position.z}");
        }
        return q;
    }

    public void Show(Rect gui, Texture2D tex)
    {
        var cam = ScreenMap.Cam;
        if (cam is null || go is null || go.WasCollected) return;
        if (!ReferenceEquals(tex, shown)) { mat.mainTexture = tex; shown = tex; }

        // World units per screen pixel, measured (works for any camera setup).
        Vector3 p0 = cam.ScreenToWorldPoint(new Vector3(0, 0, 10)), p1 = cam.ScreenToWorldPoint(new Vector3(100, 100, 10));
        float ux = (p1.x - p0.x) / 100f, uy = (p1.y - p0.y) / 100f;
        Vector3 c = cam.ScreenToWorldPoint(new Vector3(gui.center.x, Screen.height - gui.center.y, 10));

        float sx = gui.width * ux / (meshSize.x == 0 ? 1 : meshSize.x);
        float sy = gui.height * uy / (meshSize.y == 0 ? 1 : meshSize.y);
        tr.localScale = new Vector3(sx, sy, 1);
        tr.position = new Vector3(c.x - meshCenter.x * sx, c.y - meshCenter.y * sy, z);
        if (!go.activeSelf) go.SetActive(true);
    }

    public void Hide() { if (!(go is null) && !go.WasCollected && go.activeSelf) go.SetActive(false); }

    public bool Alive => !(go is null) && !go.WasCollected;
}
