// LevelTransportCheck.cs -- pass 6.
// Editor-only harness that drives the REAL LevelJsonLoader coroutine (not a copy
// of it) through both transports and checks the string it hands back against the
// source file on disk. Coroutines need a driver outside play mode, so it pumps
// the enumerator off EditorApplication.update, the same way EditorCoroutines does.

#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

public static class LevelTransportCheck
{
    static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
    static string SourceDir => Directory.GetParent(Application.dataPath).FullName.Replace('\\', '/')
                               + "/infra/api/storage/levels";

    // ---- minimal coroutine pump ------------------------------------------------
    static readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
    static AsyncOperation _pending;
    static Action _onDone;
    static EditorApplication.CallbackFunction _tick;

    static void Run(IEnumerator routine, Action onDone)
    {
        _stack.Clear(); _stack.Push(routine); _pending = null; _onDone = onDone;
        _tick = () =>
        {
            if (_pending != null) { if (!_pending.isDone) return; _pending = null; }
            if (_stack.Count == 0) { EditorApplication.update -= _tick; _onDone?.Invoke(); return; }

            var top = _stack.Peek();
            bool moved;
            try { moved = top.MoveNext(); }
            catch (Exception ex) { EditorApplication.update -= _tick; Debug.Log("[P6] pump threw: " + ex); return; }

            if (!moved) { _stack.Pop(); if (_stack.Count == 0) { EditorApplication.update -= _tick; _onDone?.Invoke(); } return; }

            var c = top.Current;
            if (c is IEnumerator nested) _stack.Push(nested);
            else if (c is AsyncOperation op && !op.isDone) _pending = op;
        };
        EditorApplication.update += _tick;
    }

    // ---- the checks ------------------------------------------------------------
    static ApiConfig Cfg() => Resources.Load<ApiConfig>("ApiConfig");

    static void SetFlag(bool bundled)
    {
        var cfg = Cfg();
        cfg.useBundledLevels = bundled;
        EditorUtility.SetDirty(cfg);
        AssetDatabase.SaveAssets();
    }

    // Three ids per level: first, middle, last, so a cached bundle is exercised
    // as well as a cold one.
    static List<string> Ids()
    {
        var ids = new List<string>();
        for (int lvl = 1; lvl <= 9; lvl++)
        {
            var forLevel = Directory.GetFiles(SourceDir, "level-" + lvl + "_landscape_*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .OrderBy(n => int.Parse(n.Substring(n.LastIndexOf('_') + 1)))
                .ToList();
            if (forLevel.Count == 0) continue;
            ids.Add(forLevel[0]);
            ids.Add(forLevel[forLevel.Count / 2]);
            ids.Add(forLevel[forLevel.Count - 1]);
        }
        return ids;
    }

    static IEnumerator CheckAll(string tag, string baseUrl, StringBuilder log, Action<bool> done)
    {
        var ids = Ids();
        int okCount = 0, bad = 0;
        foreach (var id in ids)
        {
            string got = null, err = null;
            var sw = Stopwatch.StartNew();
            yield return LevelJsonLoader.LoadLevelJsonById(baseUrl, id, s => got = s, e => err = e);
            sw.Stop();

            if (err != null || got == null) { bad++; log.AppendLine($"[{tag}] FAIL {id}: {err ?? "null json"}"); continue; }

            byte[] a = File.ReadAllBytes(SourceDir + "/" + id + ".json");
            byte[] b = Utf8NoBom.GetBytes(got);
            bool same = a.Length == b.Length;
            if (same) for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) { same = false; break; }
            if (!same) { bad++; log.AppendLine($"[{tag}] FAIL {id}: returned json differs from source ({a.Length}B vs {b.Length}B)"); continue; }

            okCount++;
            log.AppendLine($"[{tag}] ok  {id,-26} {b.Length,6}B  {sw.ElapsedMilliseconds,5} ms");
        }
        log.AppendLine($"[{tag}] identical-to-source = {okCount}/{ids.Count}   failures = {bad}");
        done(bad == 0 && okCount == ids.Count);
    }

    [MenuItem("Tools/Levels/P6-4 Check BUNDLED path")]
    public static void CheckBundled()
    {
        SetFlag(true);
        var log = new StringBuilder("[P6-4] useBundledLevels = true (API ignored)\n");
        bool pass = false;
        Run(CheckAll("P6-4", Cfg().baseApiUrl, log, p => pass = p),
            () => Debug.Log(log.ToString() + "[P6-4] RESULT = " + (pass ? "PASS" : "FAIL")));
    }

    [MenuItem("Tools/Levels/P6-5 Check API path")]
    public static void CheckApi()
    {
        SetFlag(false);
        var log = new StringBuilder("[P6-5] useBundledLevels = false -> " + Cfg().baseApiUrl + "/levels/<id>.json\n");
        bool pass = false;
        Run(CheckAll("P6-5", Cfg().baseApiUrl, log, p => pass = p),
            () => Debug.Log(log.ToString() + "[P6-5] RESULT = " + (pass ? "PASS" : "FAIL")));
    }

    // The failure the loader has to report cleanly rather than swallow.
    [MenuItem("Tools/Levels/P6-6 Check missing-id error")]
    public static void CheckMissing()
    {
        SetFlag(true);
        var log = new StringBuilder();
        Run(Missing(log), () => Debug.Log(log.ToString()));
    }

    static IEnumerator Missing(StringBuilder log)
    {
        foreach (var id in new[] { "level-3_landscape_99999", "level-42_landscape_1", "not-a-level-id" })
        {
            string got = null, err = null;
            yield return LevelJsonLoader.LoadLevelJsonById(Cfg().baseApiUrl, id, s => got = s, e => err = e);
            log.AppendLine($"[P6-6] {id,-26} onSuccess={(got == null ? "(not called)" : "CALLED -- WRONG")}  onError=\"{err}\"");
        }
    }

    [MenuItem("Tools/Levels/P6-7 Set useBundledLevels FALSE")]
    public static void FlagOff() { SetFlag(false); Debug.Log("[P6-7] useBundledLevels = false (committed default)"); }
}
#endif
