using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using HarmonyLib;

namespace PapersPleaseCoop.Game;

/// The co-op story save, kept on the host's pc in its own folder next to the game's save folder
/// ("...\PapersPlease-coop"). The first co-op game starts from a copy of the host's own saves; from then
/// on every save the co-op game makes is written here, and the next co-op game continues from it.
/// The host's own (single player) saves are never written while co-op runs.
internal static class CoopSave
{
    /// Settings (volume, language, window) always come from the host's own saves, never from the co-op save.
    const string SettingsKey = "settings";
    const string Ext = ".sav";

    /// True on the host while a co-op game runs: the game's save writes go to the co-op folder too.
    public static bool Persist;
    public static string LastError = "";

    static string dir;

    static void Log(string s) => Plugin.L.LogInfo("[coop-save] " + s);

    /// Folder of the co-op save, or null if the game's save folder can't be found.
    public static string Dir
    {
        get
        {
            if (dir != null) return dir;
            string real = CoopDisk.RealSaveDir();
            if (string.IsNullOrEmpty(real)) return null;
            real = Path.TrimEndingDirectorySeparator(Path.GetFullPath(real));
            dir = real + "-coop";
            return dir;
        }
    }

    static bool existsCached;
    static double existsCheckedAt = -10;

    /// Whether a co-op save is on disk. Checked at most once a second (the F3 menu asks every frame).
    public static bool Exists
    {
        get
        {
            double now = UnityEngine.Time.realtimeSinceStartup;
            if (now - existsCheckedAt < 1) return existsCached;
            existsCheckedAt = now;
            var d = Dir;
            existsCached = d != null && Directory.Exists(d) && Directory.GetFiles(d, "*" + Ext).Length > 0;
            return existsCached;
        }
    }

    static void Changed() => existsCheckedAt = -10;

    /// Host: the save strings a new co-op game starts from.
    /// Co-op save on disk: continue it (with the host's current settings). None yet: copy the host's saves.
    public static Dictionary<string, string> FilesForNewGame()
    {
        var real = CoopDisk.ReadAllReal();
        if (Dir == null) { Log("no save folder found: co-op progress can't be saved this time"); return real; }
        try
        {
            if (Exists)
            {
                var files = Load();
                if (real.TryGetValue(SettingsKey, out var s)) files[SettingsKey] = s; else files.Remove(SettingsKey);
                Log($"continuing the co-op save in {Dir} ({files.Count} save strings)");
                return files;
            }
            Directory.CreateDirectory(Dir);
            int n = 0;
            foreach (var kv in real) if (kv.Key != SettingsKey && kv.Value != null) { WriteFile(kv.Key, kv.Value); n++; }
            Log($"new co-op save in {Dir}: started from a copy of the host's {n} save strings");
            Changed();
        }
        catch (Exception e) { Fail("could not prepare the co-op save", e); }
        return real;
    }

    static Dictionary<string, string> Load()
    {
        var files = new Dictionary<string, string>();
        foreach (var path in Directory.GetFiles(Dir, "*" + Ext))
            files[Path.GetFileNameWithoutExtension(path)] = File.ReadAllText(path, Encoding.UTF8);
        return files;
    }

    /// Host, during a co-op game: the game saved (value) or removed (null) one save string.
    public static void OnGameWrite(string key, string value)
    {
        if (!Persist || key == SettingsKey || Dir == null) return;
        try
        {
            if (!SafeKey(key)) { Log($"skipped a save string with an unexpected name: '{key}'"); return; }
            if (value == null)
            {
                string path = Path.Combine(Dir, key + Ext);
                if (File.Exists(path)) File.Delete(path);
                Log($"removed '{key}'");
            }
            else
            {
                Directory.CreateDirectory(Dir);
                WriteFile(key, value);
                Log($"saved '{key}' ({value.Length} chars)");
            }
            LastError = "";
            Changed();
        }
        catch (Exception e) { Fail($"could not save '{key}'", e); }
    }

    /// Host: put the current co-op save aside (renamed, not deleted). The next co-op game starts again
    /// from a copy of the host's own saves. Returns the folder it was moved to, or null.
    public static string StartOver()
    {
        if (!Exists) return null;
        string to = Dir + "-old-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        Directory.Move(Dir, to);
        Changed();
        Log($"co-op save moved aside to {to}");
        return to;
    }

    static void WriteFile(string key, string value)
    {
        if (!SafeKey(key)) return;
        string path = Path.Combine(Dir, key + Ext), tmp = path + ".tmp";
        File.WriteAllText(tmp, value, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null);
        else File.Move(tmp, path);
    }

    static bool SafeKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 120) return false;
        foreach (char c in key)
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.')) return false;
        return key[0] != '.';
    }

    static void Fail(string what, Exception e)
    {
        LastError = what.ToUpperInvariant();
        Plugin.L.LogError($"[coop-save] {what}: {e.Message}");
    }
}

/// While co-op runs, the game must not touch files on disk directly (copies, deletes): every copy
/// plays from the in-memory saves, and the host's own save folder stays as it was.
/// (One patch class per method: IL2CPP detours can't hand a shared prefix __originalMethod.)
static class CoopFileGuard
{
    static readonly HashSet<string> logged = new();

    /// Prefix result: true = let the game run it (normal play), false = skip it (co-op game).
    public static bool Allow(string what)
    {
        if (!CoopDisk.Active) return true;
        if (logged.Add(what)) Plugin.L.LogInfo($"[coop-save] co-op game: skipped {what} (own save folder is not touched)");
        return false;
    }
}

[HarmonyPatch(typeof(sys.io.File), nameof(sys.io.File.saveContent))]
static class GuardSaveContent { static bool Prefix() => CoopFileGuard.Allow("File.saveContent"); }

[HarmonyPatch(typeof(sys.io.File), nameof(sys.io.File.saveBytes))]
static class GuardSaveBytes { static bool Prefix() => CoopFileGuard.Allow("File.saveBytes"); }

[HarmonyPatch(typeof(sys.io.File), nameof(sys.io.File.copy))]
static class GuardCopy { static bool Prefix() => CoopFileGuard.Allow("File.copy"); }

[HarmonyPatch(typeof(sys.FileSystem), nameof(sys.FileSystem.deleteFile))]
static class GuardDeleteFile { static bool Prefix() => CoopFileGuard.Allow("FileSystem.deleteFile"); }

[HarmonyPatch(typeof(sys.FileSystem), nameof(sys.FileSystem.deleteDirectory))]
static class GuardDeleteDirectory { static bool Prefix() => CoopFileGuard.Allow("FileSystem.deleteDirectory"); }

[HarmonyPatch(typeof(sys.FileSystem), nameof(sys.FileSystem.rename))]
static class GuardRename { static bool Prefix() => CoopFileGuard.Allow("FileSystem.rename"); }

