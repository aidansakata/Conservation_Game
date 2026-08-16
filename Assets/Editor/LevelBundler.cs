// LevelBundler.cs -- pass 6.
// Editor-only. Collapses the 1975 loose landscape files under
// infra/api/storage/levels/ into nine per-level bundles in StreamingAssets,
// because itch.io rejects an upload with more than 1000 files in the zip.
//
// Bundle format is deliberately JsonUtility-compatible (a list, never a
// dictionary) and stores each landscape as an ESCAPED STRING, not as a parsed
// object. That is the whole point: LevelJsonLoader can hand callers back the
// exact byte sequence the loose file used to return, so nothing downstream of
// the loader sees any difference at all.
//
//   { "entries": [ { "id": "level-1_landscape_1", "json": "{\n  \"width\"..." } ] }

#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class LevelBundler
{
    const string SOURCE_REL = "infra/api/storage/levels";
    const string DEST_REL = "Assets/StreamingAssets/Levels";

    [Serializable] public class Entry { public string id; public string json; }
    [Serializable] public class Bundle { public List<Entry> entries = new List<Entry>(); }

    static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName.Replace('\\', '/');
    static string SourceDir => ProjectRoot + "/" + SOURCE_REL;
    static string DestDir => ProjectRoot + "/" + DEST_REL;

    // UTF-8 with no BOM. The source files carry no BOM and the extracted string
    // has to be byte-identical to them, so the bundle must not introduce one.
    static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

    // "level-3_landscape_47" -> 3. Returns false for catalog.json or anything
    // that does not follow the composite-id shape.
    static bool TryParseLevel(string baseName, out int level, out int landscape)
    {
        level = 0; landscape = 0;
        if (!baseName.StartsWith("level-")) return false;
        int us = baseName.IndexOf('_');
        if (us < 0) return false;
        if (!int.TryParse(baseName.Substring(6, us - 6), out level)) return false;
        int last = baseName.LastIndexOf('_');
        int.TryParse(baseName.Substring(last + 1), out landscape);
        return true;
    }

    [MenuItem("Tools/Levels/P6-1 Build Level Bundles")]
    public static void BuildBundles()
    {
        var log = new StringBuilder();

        if (!Directory.Exists(SourceDir)) { Debug.Log("[P6-1] !! source missing: " + SourceDir); return; }
        Directory.CreateDirectory(DestDir);

        var sources = Directory.GetFiles(SourceDir, "*.json", SearchOption.TopDirectoryOnly);
        var byLevel = new SortedDictionary<int, List<string>>();
        int skipped = 0;

        foreach (var path in sources)
        {
            string baseName = Path.GetFileNameWithoutExtension(path);
            if (!TryParseLevel(baseName, out int level, out int _)) { skipped++; continue; }
            if (!byLevel.TryGetValue(level, out var list)) byLevel[level] = list = new List<string>();
            list.Add(path);
        }

        log.AppendLine("[P6-1] source dir      = " + SourceDir);
        log.AppendLine("[P6-1] dest dir        = " + DestDir);
        log.AppendLine("[P6-1] source *.json   = " + sources.Length + "   (skipped non-landscape: " + skipped + ")");

        int totalEntries = 0;
        foreach (var kv in byLevel)
        {
            // Sort numerically by landscape index so regenerating produces an
            // identical file rather than a filesystem-order shuffle.
            var ordered = kv.Value
                .OrderBy(p => { TryParseLevel(Path.GetFileNameWithoutExtension(p), out int _, out int n); return n; })
                .ThenBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.Ordinal)
                .ToList();

            var bundle = new Bundle();
            foreach (var p in ordered)
                bundle.entries.Add(new Entry
                {
                    id = Path.GetFileNameWithoutExtension(p),
                    json = File.ReadAllText(p, Utf8NoBom)
                });

            string outPath = DestDir + "/level-" + kv.Key + ".bundle.json";
            File.WriteAllText(outPath, JsonUtility.ToJson(bundle), Utf8NoBom);
            totalEntries += bundle.entries.Count;

            log.AppendLine(string.Format("[P6-1] level-{0,-2} entries={1,4}   {2,9:N0} bytes   {3}",
                kv.Key, bundle.entries.Count, new FileInfo(outPath).Length, Path.GetFileName(outPath)));
        }

        log.AppendLine("[P6-1] bundles written = " + byLevel.Count + "   entries total = " + totalEntries);
        AssetDatabase.Refresh();
        Debug.Log(log.ToString());
    }

    [MenuItem("Tools/Levels/P6-2 Verify Level Bundles")]
    public static void VerifyMenu() => Debug.Log(Verify(out bool _));

    // Round-trips every bundle: parse it back with the SAME JsonUtility the
    // runtime uses, then compare each extracted string byte-for-byte against the
    // source file it came from. Anything less than byte-identical is a failure.
    public static string Verify(out bool ok)
    {
        var log = new StringBuilder();
        ok = true;

        var sources = Directory.GetFiles(SourceDir, "*.json", SearchOption.TopDirectoryOnly)
            .Where(p => TryParseLevel(Path.GetFileNameWithoutExtension(p), out int _, out int _))
            .ToDictionary(p => Path.GetFileNameWithoutExtension(p), p => p, StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        int checkedCount = 0, mismatched = 0, unknown = 0, dupes = 0;
        var failures = new List<string>();

        var bundles = Directory.GetFiles(DestDir, "*.bundle.json", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();

        foreach (var bpath in bundles)
        {
            var bundle = JsonUtility.FromJson<Bundle>(File.ReadAllText(bpath, Utf8NoBom));
            if (bundle == null || bundle.entries == null)
            { ok = false; failures.Add("unparseable bundle: " + Path.GetFileName(bpath)); continue; }

            int localBad = 0;
            foreach (var e in bundle.entries)
            {
                checkedCount++;
                if (!seen.Add(e.id)) { dupes++; failures.Add("duplicate id: " + e.id); }
                if (!sources.TryGetValue(e.id, out string src))
                { unknown++; failures.Add("id has no source file: " + e.id); continue; }

                byte[] a = File.ReadAllBytes(src);
                byte[] b = Utf8NoBom.GetBytes(e.json);
                bool same = a.Length == b.Length;
                if (same) for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) { same = false; break; }
                if (!same) { mismatched++; localBad++; if (failures.Count < 40) failures.Add("NOT byte-identical: " + e.id + " (src " + a.Length + "B vs extracted " + b.Length + "B)"); }
            }
            log.AppendLine(string.Format("[P6-2] {0,-22} entries={1,4}   byte-identical={2,4}   mismatched={3}",
                Path.GetFileName(bpath), bundle.entries.Count, bundle.entries.Count - localBad, localBad));
        }

        var missing = sources.Keys.Where(k => !seen.Contains(k)).ToList();

        log.AppendLine("[P6-2] source landscapes = " + sources.Count);
        log.AppendLine("[P6-2] entries checked   = " + checkedCount);
        log.AppendLine("[P6-2] byte-identical    = " + (checkedCount - mismatched));
        log.AppendLine("[P6-2] mismatched        = " + mismatched);
        log.AppendLine("[P6-2] duplicate ids     = " + dupes);
        log.AppendLine("[P6-2] unknown ids       = " + unknown);
        log.AppendLine("[P6-2] source files absent from every bundle = " + missing.Count
                       + (missing.Count > 0 ? "   e.g. " + string.Join(", ", missing.Take(10)) : ""));

        if (mismatched > 0 || dupes > 0 || unknown > 0 || missing.Count > 0 || checkedCount != sources.Count) ok = false;
        foreach (var f in failures.Take(40)) log.AppendLine("[P6-2] FAIL " + f);
        log.AppendLine("[P6-2] RESULT = " + (ok ? "PASS -- every landscape round-trips byte-identically" : "FAIL"));
        return log.ToString();
    }

    // Removes the loose landscape files (and their .meta) from StreamingAssets.
    // Refuses to run unless verification passes first, and never touches
    // catalog.json, which stays a single file.
    [MenuItem("Tools/Levels/P6-3 Delete Loose Level Files")]
    public static void DeleteLoose()
    {
        string report = Verify(out bool ok);
        if (!ok) { Debug.Log(report + "\n[P6-3] ABORTED -- verification did not pass, nothing deleted."); return; }

        var doomed = Directory.GetFiles(DestDir, "level-*.json", SearchOption.TopDirectoryOnly)
            .Where(p => !p.EndsWith(".bundle.json", StringComparison.Ordinal))
            .Where(p => TryParseLevel(Path.GetFileNameWithoutExtension(p), out int _, out int _))
            .Select(p => "Assets/StreamingAssets/Levels/" + Path.GetFileName(p))
            .ToArray();

        var failed = new List<string>();
        AssetDatabase.DeleteAssets(doomed, failed);
        AssetDatabase.Refresh();

        var remainJson = Directory.GetFiles(DestDir, "*.json").Select(Path.GetFileName).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        var remainMeta = Directory.GetFiles(DestDir, "*.meta").Select(Path.GetFileName).OrderBy(s => s, StringComparer.Ordinal).ToArray();

        var log = new StringBuilder();
        log.AppendLine(report);
        log.AppendLine("[P6-3] deleted        = " + doomed.Length + "   failed = " + failed.Count);
        foreach (var f in failed.Take(20)) log.AppendLine("[P6-3] FAILED " + f);
        log.AppendLine("[P6-3] remaining json = " + remainJson.Length + "   [" + string.Join(", ", remainJson) + "]");
        log.AppendLine("[P6-3] remaining meta = " + remainMeta.Length);
        Debug.Log(log.ToString());
    }
}
#endif
