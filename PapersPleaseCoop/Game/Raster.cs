using UnityEngine;

namespace PapersPleaseCoop.Game;

/// CPU canvas (top-down rows) that uploads to a Texture2D. Used because every IMGUI/Graphics
/// texture-draw path is stripped from this game's IL2CPP build.
internal sealed class Raster
{
    public readonly int W, H;
    readonly Color32[] px;

    public Raster(int w, int h) { W = w; H = h; px = new Color32[w * h]; }

    public void Fill(int x, int y, int w, int h, Color32 c)
    {
        for (int yy = System.Math.Max(0, y); yy < System.Math.Min(H, y + h); yy++)
            for (int xx = System.Math.Max(0, x); xx < System.Math.Min(W, x + w); xx++)
                px[yy * W + xx] = c;
    }

    public void Set(int x, int y, Color32 c) { if (x >= 0 && y >= 0 && x < W && y < H) px[y * W + x] = c; }

    public static Color32 Rgba(byte r, byte g, byte b, byte a) { Color32 c = default; c.r = r; c.g = g; c.b = b; c.a = a; return c; }

    public static int TextWidth(string s) => PixelFont.Normalize(s).Length * 6;

    public void Text(int x, int y, string s, Color32 c, bool shadow = true)
    {
        string n = PixelFont.Normalize(s);
        if (shadow) Raw(x + 1, y + 1, n, Raster.Rgba(0, 0, 0, 220));
        Raw(x, y, n, c);
    }

    void Raw(int x, int y, string n, Color32 c)
    {
        foreach (char ch in n)
        {
            var rows = PixelFont.Font[ch];
            for (int r = 0; r < 7; r++)
                for (int b = 0; b < 5; b++)
                    if ((rows[r] >> (4 - b) & 1) != 0) Set(x + b, y + r, c);
            x += 6;
        }
    }

    /// Pattern rows: 'W' = fill colour, 'B' = outline, anything else transparent.
    public static Raster FromPattern(string[] rows, Color32 fill, Color32 outline)
    {
        var r = new Raster(rows[0].Length, rows.Length);
        for (int y = 0; y < r.H; y++)
            for (int x = 0; x < r.W; x++)
                r.px[y * r.W + x] = rows[y][x] == 'W' ? fill : rows[y][x] == 'B' ? outline : default;
        return r;
    }

    /// Copies another raster at double size (non-transparent pixels only).
    public void Blit2x(Raster src, int x, int y)
    {
        for (int sy = 0; sy < src.H; sy++)
            for (int sx = 0; sx < src.W; sx++)
            {
                var c = src.px[sy * src.W + sx];
                if (c.a == 0) continue;
                Set(x + sx * 2, y + sy * 2, c); Set(x + sx * 2 + 1, y + sy * 2, c);
                Set(x + sx * 2, y + sy * 2 + 1, c); Set(x + sx * 2 + 1, y + sy * 2 + 1, c);
            }
    }

    public Texture2D Upload(Texture2D tex)
    {
        if (tex is null || tex.WasCollected || tex.width != W || tex.height != H)
            tex = new Texture2D(W, H, TextureFormat.RGBA32, false, false)
            { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        // The cloned phantom-cursor quad maps texture row 0 to the top (checked on screen), so rows
        // go up unflipped.
        tex.SetPixels32(px);
        tex.Apply();
        return tex;
    }
}
