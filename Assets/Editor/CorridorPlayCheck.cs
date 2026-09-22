// CorridorPlayCheck.cs -- F-5 play-mode acceptance for the HexagonGrid corridor fix.
// Editor-only test harness. Ships in no build and changes no gameplay code.
//
// Drives the real runtime: it loads each level through GridManager.LoadLevel, buys the
// optimal corridor through TileFunctions.TogglePurchase (the same method a mouse click
// reaches via HandleTileClick), then calls GridManager.OnSubmitClicked and reads the
// popup text the player would see. Nothing about the corridor verdict is recomputed
// here -- it comes from the shipping code path.

#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;

[InitializeOnLoad]
public static class CorridorPlayCheck
{
    const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
    const string ARMED = "CorridorPlayCheck.armed";
    const string OUTFILE = "corridor_play_check.txt";
    static bool _started;
    static double _deadline;

    static T Priv<T>(object o, string f) => (T)o.GetType().GetField(f, NP).GetValue(o);

    // Pinned entry: same drive, but each level loads one named landscape (read from
    // pinned_levels.txt) instead of a random one, so the run is reproducible.
    public static void RunBatchPinned()
    {
        SessionState.SetBool("CorridorPlayCheck.pinned", true);
        RunBatch();
    }

    // Batch entry: arm, enter play mode, let Tick pick it up after the domain reload.
    public static void RunBatch()
    {
        SessionState.SetBool(ARMED, true);
        System.IO.File.WriteAllText(OUTFILE, "");
        Debug.Log("[F5] arming, entering play mode");
        EditorApplication.EnterPlaymode();
    }

    static CorridorPlayCheck()
    {
        _deadline = EditorApplication.timeSinceStartup + 900;
        EditorApplication.update += Tick;
    }

    static void Tick()
    {
        if (!SessionState.GetBool(ARMED, false)) return;
        if (EditorApplication.timeSinceStartup > _deadline) { Finish("[F5] TIMEOUT waiting for play mode", 2); return; }
        if (_started || !Application.isPlaying) return;
        var gm = GridManager.instance;
        if (gm == null) return;
        _started = true;
        gm.StartCoroutine(Drive(gm));
    }

    static void Finish(string text, int code)
    {
        SessionState.SetBool(ARMED, false);
        try { System.IO.File.WriteAllText(OUTFILE, text); } catch { }
        Debug.Log(text);
        EditorApplication.delayCall += () => EditorApplication.Exit(code);
    }

    [MenuItem("Tools/GridFix/F-5 Run Corridor Play Check")]
    public static void Run()
    {
        if (!Application.isPlaying)
        { Debug.LogError("[F5] Enter Play mode first, then run this."); return; }
        var gm = GridManager.instance;
        if (gm == null) { Debug.LogError("[F5] No GridManager in scene. Load Game-Interface."); return; }
        gm.StartCoroutine(Drive(gm));
    }

    static IEnumerator Drive(GridManager gm)
    {
        var cfg = Resources.Load<ApiConfig>("ApiConfig");
        bool restore = cfg != null && cfg.useBundledLevels;
        if (cfg != null) cfg.useBundledLevels = true;   // use the same transport WebGL uses

        var tf = UnityEngine.Object.FindObjectOfType<TileFunctions>();
        var toggle = typeof(TileFunctions).GetMethod("TogglePurchase", NP);
        var rows = new List<string>();
        int connected = 0, incomplete = 0, hintOk = 0, hintExc = 0;

        // The scene kicks off its own level load on Awake. Let that finish before the
        // first request, otherwise level 1 races it and reads the fallback definition.
        float settle = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - settle < 6f) yield return null;

        string[] pinned = null;
        if (SessionState.GetBool("CorridorPlayCheck.pinned", false) &&
            System.IO.File.Exists("pinned_levels.txt"))
            pinned = System.IO.File.ReadAllLines("pinned_levels.txt")
                        .Where(s => s.Trim().Length > 0).ToArray();

        for (int lvl = 1; lvl <= 9; lvl++)
        {
            // StartLevelById does not set _isLoading, so waiting on that flag alone races the
            // fetch. Wait for the definition object itself to be replaced instead.
            var prevDef = Priv<LevelDefinition>(gm, "_currentDef");
            string pin = (pinned != null && lvl - 1 < pinned.Length) ? pinned[lvl - 1].Trim() : null;
            if (pin != null) gm.StartLevelById(pin); else gm.LoadLevel(lvl);

            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 30f)
            {
                var cur = Priv<LevelDefinition>(gm, "_currentDef");
                if (cur != null && !ReferenceEquals(cur, prevDef) && !Priv<bool>(gm, "_isLoading")) break;
                yield return null;
            }
            for (int i = 0; i < 10; i++) yield return null;   // let ApplyToWorldTiles finish

            var def = Priv<LevelDefinition>(gm, "_currentDef");
            string id = pin ?? GameState.SelectedLevelId;
            if (def == null) { rows.Add($"L{lvl}  {id,-28} LOAD FAILED"); continue; }

            var gt = GameTiles.instance;
            int budget0 = gt.budget, score0 = gt.score;

            // ---- hints until exhausted ----
            int presses = 0; string hintNote = "ok";
            try
            {
                var revealed = Priv<HashSet<(int col, int row)>>(gm, "_revealedHints");
                int guard = def.width * def.width + 5;
                while (presses < guard)
                {
                    int before = revealed.Count;
                    gm.OnHintClicked();
                    presses++;
                    if (revealed.Count == before) break;      // exhausted -> "All hints revealed."
                }
                gm.OnHintClicked();                            // one extra press past exhaustion
                hintOk++;
            }
            catch (Exception ex) { hintExc++; hintNote = "EXCEPTION " + ex.GetType().Name; }

            // ---- build the corridor: every optimal cell that is not habitat ----
            var want = new List<Vector3Int>();
            for (int i = 0; i < def.optimalData.Count; i++)
            {
                if (def.optimalData[i] != 1) continue;
                string ty = i < def.tileTypes.Count ? (def.tileTypes[i] ?? "").Trim().ToLower() : "";
                if (ty == "habitat") continue;
                want.Add(new Vector3Int(i % def.width, i / def.width, 0));
            }
            int bought = 0; var refused = new List<string>();
            foreach (var p in want)
            {
                if (gt.tiles == null || !gt.tiles.TryGetValue(p, out var wt)) { refused.Add($"({p.x},{p.y}) missing"); continue; }
                if (wt.Purchased) { bought++; continue; }
                toggle.Invoke(tf, new object[] { wt });
                if (wt.Purchased) bought++;
                else refused.Add($"({p.x},{p.y}) {wt.Type}{(wt.Locked ? " LOCKED" : " cost>budget")}");
            }

            int budget1 = gt.budget, score1 = gt.score;

            // ---- press Submit and read what the player sees ----
            gm.OnSubmitClicked();
            yield return null;
            string result = (Priv<TextMeshProUGUI>(gm, "_scoreText")?.text ?? "").Replace("\n", " ");
            bool isConn = !result.Contains("not connected");
            if (isConn) connected++; else incomplete++;

            rows.Add($"L{lvl}  {id,-28} {(isConn ? "CONNECTED " : "INCOMPLETE")}  " +
                     $"corridor {bought}/{want.Count}  patches {budget0}->{budget1}  " +
                     $"pts {score0}->{score1}  popup \"{result.Trim()}\"  hints {presses} {hintNote}" +
                     (refused.Count > 0 ? "  REFUSED: " + string.Join(", ", refused) : ""));
        }

        if (cfg != null) cfg.useBundledLevels = restore;

        var sb = new StringBuilder();
        sb.AppendLine("[F5] ==== corridor play check ====");
        foreach (var r in rows) sb.AppendLine("[F5] " + r);
        sb.AppendLine($"[F5] connected={connected}  incomplete={incomplete}  hintsClean={hintOk}  hintExceptions={hintExc}");
        Finish(sb.ToString(), connected == 9 && hintExc == 0 ? 0 : 3);
    }
}
#endif
