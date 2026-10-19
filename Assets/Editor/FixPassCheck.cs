// FixPassCheck.cs -- play-mode acceptance harness for fix_plan_oct19.md.
// Editor-only. Ships in no build and changes no gameplay code.
//
// Drives the shipping code paths: each landscape is pinned through GameState.SelectedLevelId
// and loaded the way LevelSelect loads it (a Game-Interface scene load), tiles are bought
// through TileFunctions.TogglePurchase (what a mouse click reaches), Submit goes through
// GridManager.OnSubmitClicked, and every number reported is read back from the text the
// player sees. Raw output goes to %TEMP%/fixpass_log.txt; captures go to
// Screenshots/2026-10-19-fix/ in the repo root (outside Assets/).

#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[InitializeOnLoad]
public static class FixPassCheck
{
    const string RUN = "FixPassCheck.run";
    const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly string LOG = Environment.GetEnvironmentVariable("TEMP") + "/fixpass_log.txt";
    static string ShotDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../Screenshots/2026-10-19-fix")) + "/";

    static readonly Stack<IEnumerator> Stack = new Stack<IEnumerator>();
    static double _waitUntil;
    static readonly StringBuilder Log = new StringBuilder();
    static readonly List<string> Issues = new List<string>();
    static ApiConfig _cfg;
    static bool _origBundled;
    static HideFlags _origFlags;

    static FixPassCheck() { EditorApplication.update += Tick; }

    // ---------------- entry points ----------------
    [MenuItem("Tools/FixPass/F-1 Score equals optUtil")] public static void RunF1() => Arm("F1");
    [MenuItem("Tools/FixPass/F-2 Road corridor in game")] public static void RunF2() => Arm("F2");
    [MenuItem("Tools/FixPass/F-7 Full loop levels 1-9")] public static void RunF7() => Arm("F7");

    // Full-corpus replay (edit mode). For every landscape in every level bundle, select the
    // optimalData cells minus habitat, then ask the shipping HexagonGrid.isValidCorridor whether
    // that selection connects, and GridManager.IsLockedType whether every cell can be bought.
    [MenuItem("Tools/FixPass/F-2 Full-corpus replay")]
    public static void CorpusReplay()
    {
        int total = 0, connected = 0, buyable = 0, both = 0;
        var fails = new List<string>();
        string root = Path.Combine(Application.streamingAssetsPath, "Levels");
        foreach (var file in Directory.GetFiles(root, "level-*.bundle.json").OrderBy(f => f))
        {
            var bundle = JsonUtility.FromJson<ReplayBundle>(File.ReadAllText(file));
            foreach (var e in bundle.entries)
            {
                var lj = JsonUtility.FromJson<LevelJson>(e.json);
                int w = lj.width;
                // Mirror GridManager.InitializeLogicGrid.
                var hg = new HexagonGrid(w);
                for (int y = 0; y < lj.height; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int idx = y * w + x; var hex = hg.GetHexByCoords(x, y);
                        hex.Optimal = lj.optimalData[idx];
                        hex.Utility = lj.utilities[idx];
                        hex.Type = string.IsNullOrEmpty(lj.tileTypes[idx]) ? "forest" : lj.tileTypes[idx].Trim().ToLower();
                    }
                var sel = new List<(int col, int row)>();
                bool allBuyable = true;
                for (int i = 0; i < w * lj.height; i++)
                {
                    string t = lj.tileTypes[i].Trim().ToLower();
                    if (lj.optimalData[i] != 1 || t == "habitat") continue;
                    sel.Add((i % w, i / w));
                    if (GridManager.IsLockedType(t)) allBuyable = false;
                }
                var (ok, _) = hg.isValidCorridor(sel);
                total++;
                if (ok) connected++;
                if (allBuyable) buyable++;
                if (ok && allBuyable) both++; else if (fails.Count < 10) fails.Add($"{e.id} connected={ok} allBuyable={allBuyable}");
            }
        }
        string msg = $"[FixPass] CORPUS REPLAY {both}/{total} connected and fully purchasable  (connected {connected}/{total}, every cell purchasable {buyable}/{total})";
        foreach (var f in fails) msg += "\n[FixPass]   FAIL " + f;
        File.WriteAllText(LOG, msg + "\nFINISHED\n");
        Debug.Log(msg);
    }

    [Serializable] class ReplayEntry { public string id; public string json; }
    [Serializable] class ReplayBundle { public List<ReplayEntry> entries; }

    static void Arm(string run)
    {
        SessionState.SetString(RUN, run);
        if (!Application.isPlaying) EditorApplication.EnterPlaymode();
    }

    static void W(string s) { Log.AppendLine(s); File.WriteAllText(LOG, Log.ToString()); }

    static void Tick()
    {
        string run = SessionState.GetString(RUN, "");
        if (run == "" || !Application.isPlaying) return;
        if (Stack.Count == 0)
        {
            Log.Clear(); Issues.Clear();
            Application.logMessageReceived += OnLog;
            Stack.Push(Main(run));
        }
        if (EditorApplication.timeSinceStartup < _waitUntil) return;
        try
        {
            while (true)
            {
                var top = Stack.Peek();
                if (!top.MoveNext())
                {
                    Stack.Pop();
                    if (Stack.Count == 0) { Done("complete"); return; }
                    continue;
                }
                if (top.Current is IEnumerator nested) { Stack.Push(nested); continue; }
                _waitUntil = top.Current is float f ? EditorApplication.timeSinceStartup + f : 0;
                return;
            }
        }
        catch (Exception ex) { W("EXCEPTION " + ex); Done("exception"); }
    }

    static void OnLog(string c, string st, LogType t)
    {
        if (t == LogType.Error || t == LogType.Exception || t == LogType.Warning)
            Issues.Add($"[{SceneManager.GetActiveScene().name}] {t}: {c.Split('\n')[0]}");
    }

    static void Done(string why)
    {
        SessionState.SetString(RUN, "");
        Stack.Clear();
        Application.logMessageReceived -= OnLog;
        if (_cfg != null) { _cfg.useBundledLevels = _origBundled; _cfg.hideFlags = _origFlags; _cfg = null; }
        W("---- console warnings/errors during run ----");
        foreach (var c in Issues.Distinct()) W(c);
        W("DONE " + why);
        EditorApplication.ExitPlaymode();
        EditorApplication.delayCall += () => File.AppendAllText(LOG, "FINISHED\n");
    }

    static IEnumerator Main(string run)
    {
        // Same transport WebGL uses. LoadScene unloads unreferenced assets, so the in-memory
        // flag must be pinned or the next scene reads the on-disk value again.
        _cfg = Resources.Load<ApiConfig>("ApiConfig");
        if (_cfg != null)
        {
            _origBundled = _cfg.useBundledLevels; _origFlags = _cfg.hideFlags;
            _cfg.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            _cfg.useBundledLevels = true;
        }
        Directory.CreateDirectory(ShotDir);
        W($"RUN {run}  Screen={Screen.width}x{Screen.height}");
        switch (run)
        {
            case "F1": yield return F1(); break;
            case "F2": yield return F2(); break;
            case "F7": yield return F7(); break;
        }
    }

    // ---------------- helpers ----------------
    static T Priv<T>(object o, string f) => (T)o.GetType().GetField(f, NP).GetValue(o);
    static LevelDefinition Def => Priv<LevelDefinition>(GridManager.instance, "_currentDef");
    static string TypeAt(Vector3Int p) { var d = Def; return d.tileTypes[p.y * d.width + p.x].Trim().ToLower(); }

    static IEnumerator LoadBoard(string id)
    {
        GameState.SelectedLevelId = id;
        CatalogService.TryParseLevel(id, out int lvl);
        GameState.SelectedLevel = lvl;
        SceneManager.LoadScene("Game-Interface");
        yield return 0.5f;
        double t0 = EditorApplication.timeSinceStartup;
        while (EditorApplication.timeSinceStartup - t0 < 30)
        {
            var gm = GridManager.instance;
            if (gm != null && Priv<LevelDefinition>(gm, "_currentDef") != null && !Priv<bool>(gm, "_isLoading")) break;
            yield return null;
        }
        yield return 1.0f;
        if (Def == null || Def.optUtil <= 0)
            throw new Exception($"{id} loaded the FALLBACK grid (optUtil={Def?.optUtil}); refusing to continue");
    }

    // Every optimal cell except habitat, in the order a player would walk it out from the first habitat.
    static List<Vector3Int> OptimalCorridor()
    {
        var d = Def; int w = d.width;
        var opt = new HashSet<Vector3Int>();
        for (int i = 0; i < d.optimalData.Count; i++)
            if (d.optimalData[i] == 1) opt.Add(new Vector3Int(i % w, i / w, 0));
        var hg = new HexagonGrid(w);
        var start = opt.First(p => TypeAt(p) == "habitat");
        var order = new List<Vector3Int>(); var seen = new HashSet<Vector3Int> { start }; var q = new Queue<Vector3Int>(); q.Enqueue(start);
        while (q.Count > 0)
        {
            var c = q.Dequeue();
            foreach (var (nc, nr) in hg.GetValidNeighbors(c.x, c.y))
            {
                var n = new Vector3Int(nc, nr, 0);
                if (seen.Contains(n) || !opt.Contains(n)) continue;
                seen.Add(n); q.Enqueue(n);
                if (TypeAt(n) != "habitat") order.Add(n);
            }
        }
        foreach (var p in opt) if (!order.Contains(p) && TypeAt(p) != "habitat") order.Add(p);
        return order;
    }

    static readonly MethodInfo Toggle = typeof(TileFunctions).GetMethod("TogglePurchase", NP);
    static bool Buy(Vector3Int p, List<string> refused)
    {
        var tf = UnityEngine.Object.FindObjectOfType<TileFunctions>();
        if (!GameTiles.instance.tiles.TryGetValue(p, out var wt)) { refused.Add($"({p.x},{p.y}) missing"); return false; }
        if (!wt.Purchased) Toggle.Invoke(tf, new object[] { wt });
        if (!wt.Purchased) refused.Add($"({p.x},{p.y}) {wt.Type}{(wt.Locked ? " LOCKED" : " budget")}");
        return wt.Purchased;
    }

    static string HudScore() { var tf = UnityEngine.Object.FindObjectOfType<TileFunctions>(); return (tf.GetType().GetField("scoreText", NP).GetValue(tf) as Text)?.text; }
    static string HudBudget() { var tf = UnityEngine.Object.FindObjectOfType<TileFunctions>(); return (tf.GetType().GetField("budgetText", NP).GetValue(tf) as Text)?.text; }
    static string PopupResult() => Priv<TextMeshProUGUI>(GridManager.instance, "_resultText")?.text?.Replace("\n", " | ");
    static string PopupScore() => Priv<TextMeshProUGUI>(GridManager.instance, "_scoreText")?.text?.Replace("\n", " | ");
    static int SumUtilBought() => GameTiles.instance.boughtTiles.Values.Sum(t => t.ecoVal + t.ecoVal2 + t.ecoVal3);

    public static IEnumerator Shot(string name)
    {
        yield return 0.4f;
        string path = ShotDir + name + ".png";
        if (File.Exists(path)) File.Delete(path);
        ScreenCapture.CaptureScreenshot(path, 1);
        double t0 = EditorApplication.timeSinceStartup;
        while (!File.Exists(path) && EditorApplication.timeSinceStartup - t0 < 10) yield return null;
        yield return 0.3f;
        W($"SHOT {path}  {Screen.width}x{Screen.height}");
    }

    // ---------------- F-1 ----------------
    static readonly string[] F1Ids = { "level-1_landscape_1", "level-4_landscape_3", "level-5_landscape_1", "level-7_landscape_12", "level-9_landscape_8" };

    static IEnumerator F1()
    {
        int pass = 0;
        foreach (var id in F1Ids)
        {
            yield return LoadBoard(id);
            var refused = new List<string>();
            var path = OptimalCorridor();
            foreach (var p in path) Buy(p, refused);
            yield return 0.3f;
            string hud = HudScore();
            GridManager.instance.OnSubmitClicked();
            yield return 0.3f;
            string pop = PopupScore();
            int opt = Def.optUtil;
            bool ok = hud == opt.ToString() && pop == $"{opt} pts" && refused.Count == 0;
            if (ok) pass++;
            W($"F1 {id,-22} optUtil={opt}  sidebar='{hud}'  popup='{pop}'  sumUtilBought={SumUtilBought()}  bought={path.Count - refused.Count}/{path.Count}  patchesLeft='{HudBudget()}'  {(ok ? "MATCH" : "MISMATCH")}" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
        }
        W($"F1 RESULT {pass}/{F1Ids.Length} match");
    }

    // ---------------- F-2 ----------------
    static IEnumerator F2()
    {
        const string id = "level-1_landscape_9";
        yield return LoadBoard(id);
        var road = new Vector3Int(6, 3, 0);
        W($"F2 {id}  cell (6,3) type={TypeAt(road)} optimal={Def.optimalData[3 * Def.width + 6]}");

        // Hint until one lands on road, then show the tile is buyable.
        var revealed = Priv<HashSet<(int col, int row)>>(GridManager.instance, "_revealedHints");
        int presses = 0;
        while (presses++ < 40 && !revealed.Contains((6, 3))) GridManager.instance.OnHintClicked();
        W($"F2 hint on road (6,3) after {presses} presses: {revealed.Contains((6, 3))}");
        yield return Shot("F2-hint-on-road-level1-landscape9");
        var refused = new List<string>();
        bool roadBought = Buy(road, refused);
        W($"F2 hinted road tile buyable: {roadBought}  score now '{HudScore()}' (road util {GameTiles.instance.tiles[road].ecoVal})  patches '{HudBudget()}'");

        foreach (var p in OptimalCorridor()) Buy(p, refused);
        yield return 3.5f;
        W($"F2 corridor bought  sidebar='{HudScore()}'  patches='{HudBudget()}'  sumUtilBought={SumUtilBought()}  optUtil={Def.optUtil}" +
          (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
        yield return Shot("F2-road-corridor-before-submit-level1-landscape9");
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        W($"F2 submit  result='{PopupResult()}'  score='{PopupScore()}'  patches='{HudBudget()}'");
        yield return Shot("F2-road-corridor-after-submit-level1-landscape9");
    }

    // ---------------- F-7 ----------------
    static IEnumerator F7()
    {
        // One landscape per level; the level-1 entry is a road landscape, the rest are each level's first id.
        var ids = new[] { "level-1_landscape_9", "level-2_landscape_1", "level-3_landscape_2", "level-4_landscape_1", "level-5_landscape_1",
                          "level-6_landscape_2", "level-7_landscape_1", "level-8_landscape_1", "level-9_landscape_8" };
        foreach (var id in ids)
        {
            yield return LoadBoard(id);
            var refused = new List<string>();
            var path = OptimalCorridor();
            foreach (var p in path) Buy(p, refused);
            yield return 0.3f;
            string hud = HudScore(), pat = HudBudget();
            GridManager.instance.OnSubmitClicked();
            yield return 0.3f;
            string res = PopupResult(), sc = PopupScore();
            var best = UnityEngine.Object.FindObjectsOfType<Button>(true).FirstOrDefault(b => b.name == "BestCorridorBtn");
            best?.onClick.Invoke();
            yield return 0.5f;
            W($"F7 {id,-22} {Def.width}x{Def.height} optUtil={Def.optUtil} sidebar='{hud}' patches='{pat}' popup='{res}' / '{sc}' reveal={(best != null ? "shown" : "NO BUTTON")}" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
        }
    }
}
#endif
