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
    static string ShotDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../Screenshots/" + (_shotSub ?? "2026-10-19-fix"))) + "/";
    static string _shotSub;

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

    // WebGL build for local verification only, written outside the repo (path from the
    // FIXPASS_WEBGL_OUT environment variable) so Build/WebGL and the itch.io archive made from
    // it are untouched. Refuses to switch platforms.
    [MenuItem("Tools/FixPass/F-7 WebGL build (outside repo)")]
    public static void BuildWebGLOutsideRepo()
    {
        string outDir = Environment.GetEnvironmentVariable("FIXPASS_WEBGL_OUT");
        if (string.IsNullOrEmpty(outDir)) outDir = Path.Combine(Path.GetTempPath(), "fixpass_webgl");
        string msg;
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
            msg = $"[FixPass] WEBGL BUILD SKIPPED: active target is {EditorUserBuildSettings.activeBuildTarget}, not WebGL";
        else
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            var report = BuildPipeline.BuildPlayer(scenes, outDir, BuildTarget.WebGL, BuildOptions.None);
            msg = $"[FixPass] WEBGL BUILD {report.summary.result} -> {outDir}  errors={report.summary.totalErrors} warnings={report.summary.totalWarnings} time={report.summary.totalTime}";
        }
        File.WriteAllText(LOG, msg + "\nFINISHED\n");
        Debug.Log(msg);
    }

    [Serializable] class ReplayEntry { public string id; public string json; }
    [Serializable] class ReplayBundle { public List<ReplayEntry> entries; }

    [MenuItem("Tools/FixPass/F-3..F-6 Visual evidence")] public static void RunVis() => Arm("VIS");
    [MenuItem("Tools/FixPass/Contrast 2026-11-19 city label options")] public static void RunContrast() => Arm("CONTRAST");

    static void Arm(string run)
    {
        SessionState.SetString(RUN, run);
        SessionState.SetInt("FixPassCheck.origSize", GetGameViewIndex());
        if (!Application.isPlaying) EditorApplication.EnterPlaymode();
    }

    // ---------------- Game view sizing (reflection; restored when the run ends) ----------------
    static Type GVS => typeof(Editor).Assembly.GetType("UnityEditor.GameViewSizes");
    static Type GV => typeof(Editor).Assembly.GetType("UnityEditor.GameView");
    const BindingFlags ANY = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static object GroupObj()
    {
        var inst = typeof(ScriptableSingleton<>).MakeGenericType(GVS).GetProperty("instance").GetValue(null);
        return GVS.GetProperty("currentGroup", ANY).GetValue(inst);
    }
    static EditorWindow GameView() => EditorWindow.GetWindow(GV, false, null, false);
    static int GetGameViewIndex() => (int)GV.GetProperty("selectedSizeIndex", ANY).GetValue(GameView());
    static void SetGameViewIndex(int i)
    {
        if (i < 0) return;
        var gv = GameView();
        GV.GetProperty("selectedSizeIndex", ANY).SetValue(gv, i);
        gv.Repaint();
    }
    static void SetFixedSize(int w, int h)
    {
        var g = GroupObj(); var gt = g.GetType();
        int total = (int)gt.GetMethod("GetTotalCount").Invoke(g, null);
        string label = $"FixPass {w}x{h}";
        for (int i = 0; i < total; i++)
        {
            var s = gt.GetMethod("GetGameViewSize").Invoke(g, new object[] { i });
            if ((string)s.GetType().GetProperty("baseText").GetValue(s) == label) { SetGameViewIndex(i); return; }
        }
        var sizeT = typeof(Editor).Assembly.GetType("UnityEditor.GameViewSize");
        var typeT = typeof(Editor).Assembly.GetType("UnityEditor.GameViewSizeType");
        var size = sizeT.GetConstructor(new[] { typeT, typeof(int), typeof(int), typeof(string) })
                        .Invoke(new object[] { Enum.ToObject(typeT, 1), w, h, label });
        gt.GetMethod("AddCustomSize").Invoke(g, new[] { size });
        SetGameViewIndex(total);
    }
    static void RemoveAddedSizes()
    {
        var g = GroupObj(); var gt = g.GetType();
        int total = (int)gt.GetMethod("GetTotalCount").Invoke(g, null);
        for (int i = total - 1; i >= 0; i--)
        {
            var s = gt.GetMethod("GetGameViewSize").Invoke(g, new object[] { i });
            if (((string)s.GetType().GetProperty("baseText").GetValue(s)).StartsWith("FixPass "))
                gt.GetMethod("RemoveCustomSize").Invoke(g, new object[] { i });
        }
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
        EditorApplication.delayCall += () =>
        {
            try { SetGameViewIndex(SessionState.GetInt("FixPassCheck.origSize", -1)); RemoveAddedSizes(); }
            catch (Exception ex) { File.AppendAllText(LOG, "GameView restore failed: " + ex.Message + "\n"); }
            File.AppendAllText(LOG, "GameView size restored\nFINISHED\n");
        };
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
        _shotSub = run == "CONTRAST" ? "2026-11-19-contrast" : run == "AUDIT" || run == "REVEAL" || run == "LOOK" ? "2026-12-02-audit" : null;
        Directory.CreateDirectory(ShotDir);
        W($"RUN {run}  Screen={Screen.width}x{Screen.height}");
        switch (run)
        {
            case "F1": yield return F1(); break;
            case "F2": yield return F2(); break;
            case "F7": yield return F7(); break;
            case "VIS": yield return Vis(); break;
            case "CONTRAST": yield return Contrast(); break;
            case "AUDIT": yield return Audit(); break;
            case "REVEAL": yield return RevealCapture(); break;
            case "LOOK": yield return Look(); break;
        }
    }

    // ---------------- 2026-11-19: city label contrast options ----------------
    // One pinned 12x12 board, 1920x1080, no scaling. Every crop is a 1:1 cut of a full capture.
    const string ContrastId = "level-9_landscape_8";

    // The cell of the given type with the most same-type cells within two steps: the middle of
    // the densest patch of that terrain.
    static Vector3Int DensestCell(string type)
    {
        var d = Def; var hg = new HexagonGrid(d.width);
        Vector3Int best = default; int bestN = -1;
        for (int i = 0; i < d.CellCount; i++)
        {
            var c = new Vector3Int(i % d.width, i / d.width, 0);
            if (TypeAt(c) != type) continue;
            var ring = new HashSet<(int col, int row)> { (c.x, c.y) };
            foreach (var n in hg.GetValidNeighbors(c.x, c.y).ToList()) { ring.Add(n); foreach (var m in hg.GetValidNeighbors(n.col, n.row)) ring.Add(m); }
            int k = ring.Count(r => TypeAt(new Vector3Int(r.col, r.row, 0)) == type);
            // Keep the crop on the board.
            var s = CellScreen(c);
            if (s.x < 260 || s.x > Screen.width - 260 || s.y < 180 || s.y > Screen.height - 180) continue;
            if (k > bestN) { bestN = k; best = c; }
        }
        W($"CONTRAST densest {type}: ({best.x},{best.y}) with {bestN} {type} cells within two steps");
        return best;
    }

    static string LabelInfo(Vector3Int c)
    {
        var tmp = Priv<Dictionary<Vector3Int, TextMeshPro>>(GridManager.instance, "_labelByCell")[c];
        var plate = tmp.transform.Find("Plate");
        string p = plate != null && plate.gameObject.activeSelf
            ? $" plate={ColorUtility.ToHtmlStringRGB(plate.GetComponent<SpriteRenderer>().color)} order={plate.GetComponent<SpriteRenderer>().sortingOrder}/{tmp.sortingOrder}"
            : " plate=none";
        return $"'{tmp.text}' fill=#{ColorUtility.ToHtmlStringRGB(tmp.color)} outline={tmp.outlineWidth:0.00}{p}";
    }

    static void ApplyStyleToNonCity(int style)
    {
        const BindingFlags NS = BindingFlags.NonPublic | BindingFlags.Static;
        var gm = GridManager.instance; var t = typeof(GridManager);
        var setPlate = t.GetMethod("SetLabelPlate", NP); var plate = t.GetMethod("PlateSprite", NP);
        foreach (var kv in Priv<Dictionary<Vector3Int, TextMeshPro>>(gm, "_labelByCell"))
        {
            if (TypeAt(kv.Key) == "city") continue;
            var tmp = kv.Value;
            switch (style)
            {
                case 4: case 5:
                    tmp.outlineWidth = 0f;
                    var color = (Color)t.GetField(style == 4 ? "PlateRoundedRectColor" : "PlateEllipseColor", NS).GetValue(null);
                    setPlate.Invoke(gm, new object[] { tmp, plate.Invoke(gm, new object[] { style == 5 }), color });
                    break;
                case 6:
                    tmp.color = (Color)t.GetField("CityCream", NS).GetValue(null);
                    tmp.outlineWidth = 0f;
                    break;
            }
        }
    }

    static IEnumerator Contrast()
    {
        SetFixedSize(1920, 1080);
        yield return 1.5f;
        W($"Screen {Screen.width}x{Screen.height}");
        yield return LoadBoard(ContrastId);
        W($"CONTRAST pinned {ContrastId} {Def.width}x{Def.height}");
        var city = DensestCell("city"); var forest = DensestCell("forest");
        var cs = CellScreen(city); var fs = CellScreen(forest);

        var styles = new[] { (0, "current"), (4, "A-rounded-rect-plate"), (5, "B-ellipse-plate"), (6, "C-cream-no-outline") };
        foreach (var (style, tag) in styles)
        {
            SetField("cityLabelStyle", style);
            CallPrivate("ApplyLabelStyles");
            yield return 0.4f;
            W($"CONTRAST {tag}: city ({city.x},{city.y}) {LabelInfo(city)}  forest ({forest.x},{forest.y}) {LabelInfo(forest)}");
            yield return Shot($"{tag}-full-board");
            Crop($"{tag}-full-board", $"{tag}-city-crop-1to1", (int)cs.x - 240, (int)cs.y - 160, 480, 320);

            // The game styles city numbers only. His mockups are on a green tile, so for the
            // forest crop the same style is put on every non-city label, through GridManager's
            // own plate code and colours.
            ApplyStyleToNonCity(style);
            yield return 0.4f;
            W($"CONTRAST {tag} on forest: ({forest.x},{forest.y}) {LabelInfo(forest)}");
            yield return Shot($"{tag}-on-forest-full-board");
            Crop($"{tag}-on-forest-full-board", $"{tag}-forest-crop-1to1", (int)fs.x - 240, (int)fs.y - 160, 480, 320);
            CallPrivate("ApplyLabelStyles");
        }

        // T-3: a hinted city tile under option C, with each hint mark style. Hints land on
        // optimal cells; press until one is a city cell, then let the HINT label clear.
        foreach (var (hstyle, htag) in new[] { (1, "goldtext"), (0, "goldasterisk") })
        {
            yield return LoadBoard(ContrastId);
            SetField("cityLabelStyle", 6);
            SetField("hintMarkStyle", hstyle);
            CallPrivate("ApplyLabelStyles");
            var revealed = Priv<HashSet<(int col, int row)>>(GridManager.instance, "_revealedHints");
            Vector3Int? hinted = null; int presses = 0;
            while (hinted == null && presses++ < 40)
            {
                GridManager.instance.OnHintClicked();
                foreach (var h in revealed) if (TypeAt(new Vector3Int(h.col, h.row, 0)) == "city") { hinted = new Vector3Int(h.col, h.row, 0); break; }
            }
            if (hinted == null) { W($"CONTRAST hint {htag}: no city hint after {presses} presses"); continue; }
            yield return 3.8f;
            var hc = hinted.Value; var hs = CellScreen(hc);
            W($"CONTRAST hint {htag}: city ({hc.x},{hc.y}) after {presses} presses, hinted cells {string.Join(" ", revealed.Select(h => $"({h.col},{h.row}){TypeAt(new Vector3Int(h.col, h.row, 0))}"))}  label {LabelInfo(hc)}");
            yield return Shot($"T3-C-hint-{htag}-full-board");
            Crop($"T3-C-hint-{htag}-full-board", $"T3-C-hint-{htag}-city-{hc.x}-{hc.y}-crop-1to1", (int)hs.x - 240, (int)hs.y - 160, 480, 320);
        }
        SetField("cityLabelStyle", 0);
        SetField("hintMarkStyle", 0);
    }

    // ---------------- F-3 .. F-6 visual evidence ----------------
    static Vector2 CellScreen(Vector3Int c)
    {
        var sp = Camera.main.WorldToScreenPoint(GameTiles.instance.Tilemap.GetCellCenterWorld(c));
        return new Vector2(sp.x, Screen.height - sp.y);
    }

    // 1:1 crop (origin top-left) of a capture.
    static void Crop(string src, string dst, int x, int y, int w, int h)
    {
        var tex = new Texture2D(2, 2);
        tex.LoadImage(File.ReadAllBytes(ShotDir + src + ".png"));
        x = Mathf.Clamp(x, 0, tex.width - 1); y = Mathf.Clamp(y, 0, tex.height - 1);
        w = Mathf.Min(w, tex.width - x); h = Mathf.Min(h, tex.height - y);
        var o = new Texture2D(w, h, TextureFormat.RGB24, false);
        o.SetPixels(tex.GetPixels(x, tex.height - y - h, w, h));
        o.Apply();
        File.WriteAllBytes(ShotDir + dst + ".png", o.EncodeToPNG());
        W($"CROP {ShotDir}{dst}.png  1:1 rect=({x},{y},{w},{h}) from {src}.png");
    }

    static void SetField(string name, object value)
    {
        var gm = GridManager.instance;
        var f = typeof(GridManager).GetField(name, NP);
        f.SetValue(gm, Enum.ToObject(f.FieldType, value));
    }
    static void CallPrivate(string name) => typeof(GridManager).GetMethod(name, NP).Invoke(GridManager.instance, null);

    static IEnumerator Vis()
    {
        SetFixedSize(1920, 1080);
        yield return 1.5f;
        W($"Screen {Screen.width}x{Screen.height}");

        // ---- F-6b: level list ----
        SceneManager.LoadScene("LevelSelect");
        yield return 2.5f;
        var lvlButtons = UnityEngine.Object.FindObjectsOfType<Button>(true).Where(b => b.name.StartsWith("Level ")).OrderBy(b => b.name.Length).ThenBy(b => b.name);
        W("F6b buttons: " + string.Join(" ", lvlButtons.Select(b => $"{b.name}={(b.gameObject.activeInHierarchy ? "shown" : "hidden")}")));
        yield return Shot("F6b-levelselect");

        // ---- F-4a / F-4d: habitat label, purchased treatment ----
        yield return LoadBoard("level-1_landscape_1");
        yield return Shot("F4a-level1-fresh-board");
        var hab = new Vector3Int(0, 0, 0); var hs = CellScreen(hab);
        Crop("F4a-level1-fresh-board", "F4a-habitat-closeup-1to1", (int)hs.x - 160, (int)hs.y - 120, 320, 240);
        var refused = new List<string>();
        var corridor = OptimalCorridor();
        for (int i = 0; i < 5; i++) Buy(corridor[i], refused);
        yield return 0.5f;
        yield return Shot("F4d-purchased-treatment-level1");

        // ---- F-5: failed submit then connected submit, same scene ----
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        W($"F5 failed submit: result='{PopupResult()}' score='{PopupScore()}' fontMax={Priv<TextMeshProUGUI>(GridManager.instance, "_scoreText").fontSizeMax} sidebar='{HudScore()}'");
        yield return Shot("F5-failed-submit-popup");
        var close = UnityEngine.Object.FindObjectsOfType<Button>(true).First(b => b.name == "CloseButton");
        var cr = (RectTransform)close.transform; var cc = new Vector3[4]; cr.GetWorldCorners(cc);
        W($"F5a close button screen rect ({cc[0].x:0},{Screen.height - cc[2].y:0})-({cc[2].x:0},{Screen.height - cc[0].y:0}) within 1920x1080: {cc[0].x >= 0 && cc[2].x <= Screen.width && cc[0].y >= 0 && cc[2].y <= Screen.height}");
        Crop("F5-failed-submit-popup", "F5a-close-button-corner-1to1", (int)cc[2].x - 300, (int)(Screen.height - cc[2].y) - 60, 400, 220);
        close.onClick.Invoke();
        yield return 0.4f;
        W($"F5 after close: popup active={Priv<GameObject>(GridManager.instance, "_submitPopup").activeSelf} sidebar='{HudScore()}'");
        yield return Shot("F5b-sidebar-after-failed-submit");
        for (int i = 5; i < corridor.Count; i++) Buy(corridor[i], refused);
        yield return 0.4f;
        W($"F5 corridor completed: sidebar='{HudScore()}'");
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        W($"F5 connected submit: result='{PopupResult()}' score='{PopupScore()}' fontMax={Priv<TextMeshProUGUI>(GridManager.instance, "_scoreText").fontSizeMax} sidebar='{HudScore()}'");
        yield return Shot("F5-connected-submit-popup");

        // ---- F-3: reveal on level-7_landscape_12 (city, farmland, forest, grassland in the corridor) ----
        yield return LoadBoard("level-7_landscape_12");
        var d = Def; var all = OptimalCorridor();
        // Miss one optimal cell of each of grassland, farmland and forest; pick wrong cells of
        // grassland, farmland and city. Wrong picks must not exceed the patches the misses free up.
        var missed = new List<Vector3Int>();
        foreach (var t in new[] { "grassland", "farmland", "forest" })
        {
            var cands = all.Where(p => TypeAt(p) == t).ToList();
            if (cands.Count > 0) missed.Add(cands[cands.Count - 1]);
        }
        var hg = new HexagonGrid(d.width);
        var wrong = new List<Vector3Int>();
        foreach (var t in new[] { "grassland", "farmland", "city" })
        {
            for (int i = 0; i < d.CellCount; i++)
            {
                var c = new Vector3Int(i % d.width, i / d.width, 0);
                if (d.optimalData[i] == 1 || TypeAt(c) != t || wrong.Contains(c)) continue;
                if (!hg.GetValidNeighbors(c.x, c.y).Any(n => all.Contains(new Vector3Int(n.col, n.row, 0)))) continue;
                wrong.Add(c); break;
            }
        }
        foreach (var p in all) if (!missed.Contains(p)) Buy(p, refused);
        foreach (var p in wrong) Buy(p, refused);
        yield return 0.4f;
        string Types(IEnumerable<Vector3Int> cs) => string.Join(",", cs.Select(TypeAt).Distinct().OrderBy(s => s));
        var overlap = all.Where(p => !missed.Contains(p)).ToList();
        W($"F3 level-7_landscape_12  overlap types=[{Types(overlap)}]  missed={string.Join(" ", missed.Select(p => $"({p.x},{p.y}){TypeAt(p)}"))}  wrong={string.Join(" ", wrong.Select(p => $"({p.x},{p.y}){TypeAt(p)}"))}" +
          (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        W($"F3 submit: result='{PopupResult()}' score='{PopupScore()}'");
        yield return Shot("F3-submit-popup-level7");
        UnityEngine.Object.FindObjectsOfType<Button>(true).First(b => b.name == "BestCorridorBtn").onClick.Invoke();
        yield return 0.8f;
        yield return Shot("F3-reveal-level7-landscape12");
        foreach (var (p, tag) in missed.Select(p => (p, "missed")).Concat(wrong.Select(p => (p, "wrong"))).Concat(overlap.Where(p => TypeAt(p) == "grassland" || TypeAt(p) == "farmland").Take(2).Select(p => (p, "overlap"))))
        {
            var s = CellScreen(p);
            Crop("F3-reveal-level7-landscape12", $"F3-{tag}-{TypeAt(p)}-{p.x}-{p.y}-1to1", (int)s.x - 90, (int)s.y - 90, 180, 180);
        }

        // ---- F-4b: city number variants on 12x12 ----
        yield return LoadBoard("level-9_landscape_8");
        var city = new Vector3Int(3, 2, 0); var cs0 = CellScreen(city);
        foreach (var (style, tag) in new[] { (0, "current"), (1, "i-larger-font"), (2, "ii-black-white-outline"), (3, "iii-heavier-black-outline") })
        {
            SetField("cityLabelStyle", style);
            CallPrivate("ApplyLabelStyles");
            yield return 0.4f;
            yield return Shot($"F4b-city-{tag}-level9");
            Crop($"F4b-city-{tag}-level9", $"F4b-city-{tag}-1to1", (int)cs0.x - 200, (int)cs0.y - 140, 400, 280);
        }
        SetField("cityLabelStyle", 0);

        // ---- F-4c: hint mark variants ----
        foreach (var (style, tag) in new[] { (0, "gold-asterisk"), (1, "gold-text") })
        {
            yield return LoadBoard("level-1_landscape_1");
            SetField("hintMarkStyle", style);
            GridManager.instance.OnHintClicked(); GridManager.instance.OnHintClicked();
            yield return 0.4f;
            var hints = Priv<HashSet<(int col, int row)>>(GridManager.instance, "_revealedHints").Select(h => new Vector3Int(h.col, h.row, 0)).ToList();
            yield return Shot($"F4c-hint-{tag}-during-label");
            yield return 3.6f;
            yield return Shot($"F4c-hint-{tag}-after-label");
            foreach (var h in hints)
            {
                var s = CellScreen(h);
                Crop($"F4c-hint-{tag}-after-label", $"F4c-hint-{tag}-{h.x}-{h.y}-1to1", (int)s.x - 120, (int)s.y - 100, 240, 200);
            }
            W($"F4c {tag}: hinted {string.Join(" ", hints.Select(h => $"({h.x},{h.y}){TypeAt(h)}"))}");
        }
        SetField("hintMarkStyle", 0);

        // ---- F-6a: aspect check ----
        foreach (var (w, h, tag) in new[] { (1440, 1080, "4x3"), (1280, 720, "1280x720"), (2560, 1080, "21x9"), (1920, 1080, "16x9") })
        {
            SetFixedSize(w, h);
            yield return 1.0f;
            foreach (var id in new[] { "level-1_landscape_1", "level-5_landscape_1", "level-9_landscape_8" })
            {
                yield return LoadBoard(id);
                yield return Shot($"F6a-{tag}-{id}");
            }
        }
        SetFixedSize(1920, 1080);
        yield return 0.5f;
    }

    // ---------------- 2026-12-02: audit of the 9/25 comments document, sell/refund, reveal capture ----------------
    [MenuItem("Tools/FixPass/Audit 2026-12-02 (A-1, A-3)")] public static void RunAudit() => Arm("AUDIT");
    [MenuItem("Tools/FixPass/Audit 2026-12-02 reveal capture (A-8)")] public static void RunReveal() => Arm("REVEAL");

    [MenuItem("Tools/FixPass/Audit 2026-12-02 HUD panels and popup (A-5, A-6)")] public static void RunLook() => Arm("LOOK");

    // A-5 / A-6: the sidebar readouts with a four-digit score, and the popup over the board.
    static IEnumerator Look()
    {
        SetFixedSize(1920, 1080);
        yield return 1.5f;
        yield return LoadBoard("level-9_landscape_8");
        var refused = new List<string>(); var path = OptimalCorridor();
        for (int i = 0; i < 6; i++) Buy(path[i], refused);
        yield return 0.3f;
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        var popup = Priv<GameObject>(GridManager.instance, "_submitPopup");
        W($"A6 scrim alpha={popup.GetComponent<Image>().color.a:0.00} board alpha={popup.transform.Find("Board").GetComponent<Image>().color.a:0.00} text card alpha={popup.transform.Find("Board/ResultsBox").GetComponent<Image>().color.a:0.00} text alpha: result={Priv<TextMeshProUGUI>(GridManager.instance, "_resultText").color.a:0.00} score={Priv<TextMeshProUGUI>(GridManager.instance, "_scoreText").color.a:0.00}");
        yield return Shot("A6-popup-not-connected-level9");
        popup.SetActive(false);
        for (int i = 6; i < path.Count; i++) Buy(path[i], refused);
        yield return 0.3f;
        foreach (var n in new[] { "Score Backing", "Budget Backing" })
        {
            var go = GameObject.Find(n);
            W(go == null ? $"A5 '{n}' MISSING" : $"A5 '{n}' rect {RectStr((RectTransform)go.transform)} colour {Hex(go.GetComponent<Image>().color)}");
        }
        W($"A5 sidebar score='{HudScore()}' patches='{HudBudget()}'");
        yield return Shot("A5-sidebar-four-digit-score-level9");
        Crop("A5-sidebar-four-digit-score-level9", "A5-sidebar-crop-1to1", 30, 250, 360, 290);
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        yield return Shot("A6-popup-connected-level9");
        Crop("A6-popup-connected-level9", "A6-popup-text-crop-1to1", 560, 430, 520, 260);
    }

    const string RevealId = "level-7_landscape_12";
    static string Hex(Color c) => "#" + ColorUtility.ToHtmlStringRGBA(c);
    static IEnumerable<Vector3Int> Cells() { var d = Def; for (int i = 0; i < d.CellCount; i++) yield return new Vector3Int(i % d.width, i / d.width, 0); }

    static void Sell(Vector3Int p)
    {
        var tf = UnityEngine.Object.FindObjectOfType<TileFunctions>();
        var wt = GameTiles.instance.tiles[p];
        if (wt.Purchased) Toggle.Invoke(tf, new object[] { wt });
    }

    static Color PixelAt(string shot, Vector2 topLeftPx)
    {
        var tex = new Texture2D(2, 2);
        tex.LoadImage(File.ReadAllBytes(ShotDir + shot + ".png"));
        return tex.GetPixel(Mathf.RoundToInt(topLeftPx.x), tex.height - 1 - Mathf.RoundToInt(topLeftPx.y));
    }

    // A pointer click delivered the way the EventSystem delivers one: raycast at the control's
    // centre, then the click goes to whatever is on top there.
    static string ClickUI(GameObject target)
    {
        var c = new Vector3[4]; ((RectTransform)target.transform).GetWorldCorners(c);
        var es = UnityEngine.EventSystems.EventSystem.current;
        var ped = new UnityEngine.EventSystems.PointerEventData(es) { position = (c[0] + c[2]) * 0.5f, button = UnityEngine.EventSystems.PointerEventData.InputButton.Left };
        var hits = new List<UnityEngine.EventSystems.RaycastResult>();
        es.RaycastAll(ped, hits);
        if (hits.Count == 0) return "no raycast hit";
        var handler = UnityEngine.EventSystems.ExecuteEvents.GetEventHandler<UnityEngine.EventSystems.IPointerClickHandler>(hits[0].gameObject);
        if (handler != null) UnityEngine.EventSystems.ExecuteEvents.Execute(handler, ped, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
        return $"pointer at ({ped.position.x:0},{Screen.height - ped.position.y:0}) top hit '{hits[0].gameObject.name}' click handler '{(handler != null ? handler.name : "none")}'";
    }

    // Screen-pixel corners (y up) of a UI rect, whichever canvas mode it sits under.
    static Vector3[] ScreenCorners(RectTransform rt)
    {
        var c = new Vector3[4]; rt.GetWorldCorners(c);
        var canvas = rt.GetComponentInParent<Canvas>();
        if (canvas != null) canvas = canvas.rootCanvas;
        if (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
            for (int i = 0; i < 4; i++) c[i] = RectTransformUtility.WorldToScreenPoint(canvas.worldCamera, c[i]);
        return c;
    }

    static string RectStr(RectTransform rt)
    {
        var c = ScreenCorners(rt);
        return $"({c[0].x:0},{Screen.height - c[2].y:0})-({c[2].x:0},{Screen.height - c[0].y:0})";
    }

    // Buys the optimal corridor on the loaded board minus one cell each of three land types, plus
    // three cells outside it, so the reveal shows all three states.
    static void RevealMix(out List<Vector3Int> overlap, out List<Vector3Int> missed, out List<Vector3Int> wrong, List<string> refused)
    {
        var d = Def; var all = OptimalCorridor();
        missed = new List<Vector3Int>();
        foreach (var t in new[] { "grassland", "farmland", "forest" })
        {
            var cands = all.Where(p => TypeAt(p) == t).ToList();
            if (cands.Count > 0) missed.Add(cands[cands.Count - 1]);
        }
        var hg = new HexagonGrid(d.width);
        wrong = new List<Vector3Int>();
        foreach (var t in new[] { "grassland", "farmland", "city" })
            for (int i = 0; i < d.CellCount; i++)
            {
                var c = new Vector3Int(i % d.width, i / d.width, 0);
                if (d.optimalData[i] == 1 || TypeAt(c) != t || wrong.Contains(c)) continue;
                if (!hg.GetValidNeighbors(c.x, c.y).Any(n => all.Contains(new Vector3Int(n.col, n.row, 0)))) continue;
                wrong.Add(c); break;
            }
        var miss = missed;
        foreach (var p in all) if (!miss.Contains(p)) Buy(p, refused);
        foreach (var p in wrong) Buy(p, refused);
        overlap = all.Where(p => !miss.Contains(p)).ToList();
    }

    // What is drawn on each cell of one reveal state: ring colour and whether the ring is the solid sprite.
    static string MarkSummary(IEnumerable<Vector3Int> cells)
    {
        var gm = GridManager.instance;
        var marks = Priv<Dictionary<Vector3Int, SpriteRenderer>>(gm, "_cellMarks");
        var solid = Priv<Sprite>(gm, "_solidRing");
        var kinds = new Dictionary<string, int>();
        foreach (var c in cells)
        {
            string k = marks.TryGetValue(c, out var sr) && sr != null ? $"{Hex(sr.color)} {(sr.sprite == solid ? "solid" : "NOT-solid")}" : "no ring";
            kinds[k] = kinds.TryGetValue(k, out int n) ? n + 1 : 1;
        }
        return string.Join(", ", kinds.Select(kv => $"{kv.Value}x {kv.Key}"));
    }

    static string LegendSummary()
    {
        var lg = Priv<GameObject>(GridManager.instance, "_revealLegend");
        if (lg == null) return "legend object: none";
        var parts = new List<string>();
        for (int i = 0; ; i++)
        {
            var sw = lg.transform.Find("Swatch" + i); var lb = lg.transform.Find("Label" + i);
            if (sw == null || lb == null) break;
            parts.Add($"[{Hex(sw.GetComponent<Image>().color)} '{lb.GetComponent<TextMeshProUGUI>().text}']");
        }
        return $"legend active={lg.activeInHierarchy} rect={RectStr((RectTransform)lg.transform)} entries {string.Join(" ", parts)}";
    }

    static IEnumerator RevealCapture()
    {
        SetFixedSize(1920, 1080);
        yield return 1.5f;
        W($"Screen {Screen.width}x{Screen.height}");
        yield return LoadBoard(RevealId);
        var refused = new List<string>();
        RevealMix(out var overlap, out var missed, out var wrong, refused);
        yield return 0.4f;
        GridManager.instance.OnSubmitClicked();
        yield return 0.5f;
        UnityEngine.Object.FindObjectsOfType<Button>(true).First(b => b.name == "BestCorridorBtn").onClick.Invoke();
        yield return 0.8f;
        var hab = Cells().Where(c => TypeAt(c) == "habitat").ToList();
        W($"REVEAL {RevealId}  both={overlap.Count} [{MarkSummary(overlap)}]  optimal-only={missed.Count} [{MarkSummary(missed)}]  player-only={wrong.Count} [{MarkSummary(wrong)}]  habitat={hab.Count} [{MarkSummary(hab)}]" +
          (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
        W("REVEAL " + LegendSummary());
        yield return Shot("A8-reveal-three-states-1to1-1920x1080");
        // One 1:1 cut that holds all three states side by side: the top-right run of the corridor.
        var pts = overlap.Concat(missed).Concat(wrong).Select(CellScreen).ToList();
        Vector2 best = default; int bestScore = -1;
        foreach (var m in missed)
            foreach (var w in wrong)
            {
                var a = CellScreen(m); var b = CellScreen(w);
                if (Vector2.Distance(a, b) > 420) continue;
                var mid = (a + b) * 0.5f;
                int n = pts.Count(p => Mathf.Abs(p.x - mid.x) < 300 && Mathf.Abs(p.y - mid.y) < 200);
                if (n > bestScore) { bestScore = n; best = mid; }
            }
        if (bestScore >= 0) Crop("A8-reveal-three-states-1to1-1920x1080", "A8-reveal-three-states-crop-1to1", (int)best.x - 320, (int)best.y - 220, 640, 440);
        var lg = Priv<GameObject>(GridManager.instance, "_revealLegend");
        if (lg != null)
        {
            var c = ScreenCorners((RectTransform)lg.transform);
            Crop("A8-reveal-three-states-1to1-1920x1080", "A8-reveal-legend-crop-1to1", (int)c[0].x - 10, (int)(Screen.height - c[2].y) - 10, (int)(c[2].x - c[0].x) + 20, (int)(c[2].y - c[0].y) + 20);
        }
    }

    static IEnumerator Audit()
    {
        SetFixedSize(1920, 1080);
        yield return 1.5f;
        W($"Screen {Screen.width}x{Screen.height}");
        var gmT = typeof(GridManager);

        // ---- 1 + 5: score equals optUtil; popup reports the best corridor's points and patches left ----
        foreach (var id in new[] { "level-1_landscape_1", "level-5_landscape_1", "level-9_landscape_8" })
        {
            yield return LoadBoard(id);
            var refused = new List<string>();
            var path = OptimalCorridor();
            foreach (var p in path) Buy(p, refused);
            yield return 0.3f;
            string hud = HudScore(), pat = HudBudget();
            GridManager.instance.OnSubmitClicked();
            yield return 0.4f;
            string pop = PopupScore();
            var you = System.Text.RegularExpressions.Regex.Match(pop ?? "", @"You</b>\s+(\d+) pts");
            var best = System.Text.RegularExpressions.Regex.Match(pop ?? "", @"Best</b>\s+(\d+) pts . (\d+) patch");
            W($"A1.1 {id} {Def.width}x{Def.height} optUtil={Def.optUtil} sidebar='{hud}' popupYou='{(you.Success ? you.Groups[1].Value : "UNPARSED")}' bought={path.Count - refused.Count}/{path.Count} patchesLeft='{pat}' {(hud == Def.optUtil.ToString() && you.Success && you.Groups[1].Value == hud && refused.Count == 0 ? "MATCH" : "MISMATCH")}" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
            W($"A1.5 {id} popup result='{PopupResult()}' text='{pop}'  bestPts='{(best.Success ? best.Groups[1].Value : "UNPARSED")}' bestPatchesLeft='{(best.Success ? best.Groups[2].Value : "UNPARSED")}'");
            if (id.StartsWith("level-5")) yield return Shot("A1-5-submit-popup-level5");
        }

        // ---- 7: close control (still on the level 9 board, popup open) ----
        {
            var popup = Priv<GameObject>(GridManager.instance, "_submitPopup");
            var close = popup.GetComponentsInChildren<Button>(true).First(b => b.name == "CloseButton");
            var board = (RectTransform)popup.transform.Find("Board");
            var img = close.GetComponent<Image>();
            var cc = new Vector3[4]; ((RectTransform)close.transform).GetWorldCorners(cc);
            bool onScreen = cc[0].x >= 0 && cc[2].x <= Screen.width && cc[0].y >= 0 && cc[2].y <= Screen.height;
            var bc = new Vector3[4]; board.GetWorldCorners(bc);
            bool inBoard = cc[0].x >= bc[0].x && cc[2].x <= bc[2].x && cc[0].y >= bc[0].y && cc[2].y <= bc[2].y;
            W($"A1.7 close rect {RectStr((RectTransform)close.transform)} board rect {RectStr(board)} onScreen={onScreen} insideBoardRect={inBoard} sprite={(img.sprite != null ? img.sprite.name : "NONE")} alpha={img.color.a} active={close.gameObject.activeInHierarchy} interactable={close.interactable}");
            yield return Shot("A1-7-popup-before-close-level9");
            Crop("A1-7-popup-before-close-level9", "A1-7-close-control-1to1", (int)cc[2].x - 300, (int)(Screen.height - cc[2].y) - 60, 400, 220);
            string click = ClickUI(close.gameObject);
            yield return 0.4f;
            W($"A1.7 {click}; popup active after click={popup.activeSelf}");
            var path = OptimalCorridor(); var last = path[path.Count - 1];
            string s0 = HudScore(), b0 = HudBudget();
            Sell(last); yield return 0.3f;
            string s1 = HudScore(), b1 = HudBudget();
            var r2 = new List<string>(); Buy(last, r2); yield return 0.3f;
            W($"A1.7 edit after close: sell ({last.x},{last.y}) score {s0}->{s1} patches {b0}->{b1}; buy it back score->{HudScore()} patches->{HudBudget()}");
            GridManager.instance.OnSubmitClicked(); yield return 0.3f;
            W($"A1.7 resubmit after edit: result='{PopupResult()}' text='{PopupScore()}'");
        }

        // ---- 2: no number on habitat ----
        yield return LoadBoard("level-1_landscape_1");
        {
            var labels = Priv<Dictionary<Vector3Int, TextMeshPro>>(GridManager.instance, "_labelByCell");
            var hab = Cells().Where(c => TypeAt(c) == "habitat").ToList();
            var tm = GameTiles.instance.Tilemap;
            float cell = Vector3.Distance(tm.GetCellCenterWorld(new Vector3Int(0, 0, 0)), tm.GetCellCenterWorld(new Vector3Int(1, 0, 0)));
            var texts = UnityEngine.Object.FindObjectsOfType<TextMeshPro>(false);
            int near = 0; var found = new List<string>();
            foreach (var h in hab)
            {
                var w = (Vector2)tm.GetCellCenterWorld(h);
                foreach (var t in texts)
                    if (Vector2.Distance((Vector2)t.transform.position, w) < cell * 0.45f && !string.IsNullOrEmpty(t.text)) { near++; found.Add($"'{t.text}' at ({h.x},{h.y})"); }
            }
            W($"A1.2 level-1_landscape_1 habitat cells {string.Join(" ", hab.Select(h => $"({h.x},{h.y})"))}; labels registered on habitat={hab.Count(h => labels.ContainsKey(h))}; world text objects within a habitat cell={near} {string.Join(",", found)}; labels on board={labels.Count} of {Def.CellCount} cells");
            yield return Shot("A1-2-fresh-board-level1");
            foreach (var h in hab) { var s = CellScreen(h); Crop("A1-2-fresh-board-level1", $"A1-2-habitat-{h.x}-{h.y}-1to1", (int)s.x - 160, (int)s.y - 120, 320, 240); }
        }

        // ---- 9: hint clears after a few seconds and leaves a mark ----
        {
            double tPress = EditorApplication.timeSinceStartup;
            GridManager.instance.OnHintClicked();
            yield return 0.3f;
            var revealed = Priv<HashSet<(int col, int row)>>(GridManager.instance, "_revealedHints").Select(h => new Vector3Int(h.col, h.row, 0)).ToList();
            var hc = revealed[0]; var tm = GameTiles.instance.Tilemap; var hs = CellScreen(hc);
            int hintLabels = UnityEngine.Object.FindObjectsOfType<TextMeshPro>(false).Count(t => t.text == "HINT");
            int marks0 = Priv<List<GameObject>>(GridManager.instance, "_hintMarks").Count(g => g != null && g.activeInHierarchy);
            W($"A1.9 t=0.3s hinted ({hc.x},{hc.y}) {TypeAt(hc)}: 'HINT' labels on screen={hintLabels} tile tint={Hex(tm.GetColor(hc))} lasting marks={marks0}");
            yield return Shot("A1-9-hint-during");
            Crop("A1-9-hint-during", "A1-9-hint-during-1to1", (int)hs.x - 120, (int)hs.y - 100, 240, 200);
            double t0 = EditorApplication.timeSinceStartup; double gone = -1;
            while (EditorApplication.timeSinceStartup - t0 < 8)
            {
                if (UnityEngine.Object.FindObjectsOfType<TextMeshPro>(false).Count(t => t.text == "HINT") == 0) { gone = EditorApplication.timeSinceStartup - tPress; break; }
                yield return null;
            }
            yield return 0.5f;
            var hm = Priv<List<GameObject>>(GridManager.instance, "_hintMarks").Where(g => g != null && g.activeInHierarchy).ToList();
            W($"A1.9 'HINT' label gone after ~{(gone < 0 ? "NEVER (8s)" : gone.ToString("0.0") + "s")} from the press (configured {Priv<float>(GridManager.instance, "hintLabelSeconds")}s); tile tint now={Hex(tm.GetColor(hc))}; lasting marks={hm.Count} {string.Join(" ", hm.Select(g => $"'{g.GetComponent<TextMeshPro>().text}' {Hex(g.GetComponent<TextMeshPro>().color)}"))}");
            yield return Shot("A1-9-hint-after");
            Crop("A1-9-hint-after", "A1-9-hint-after-1to1", (int)hs.x - 120, (int)hs.y - 100, 240, 200);
        }

        // ---- 8: a corridor built only from hinted tiles submits as connected ----
        foreach (var id in new[] { "level-1_landscape_1", "level-5_landscape_1", "level-9_landscape_8" })
        {
            yield return LoadBoard(id);
            var revealed = Priv<HashSet<(int col, int row)>>(GridManager.instance, "_revealedHints");
            var refused = new List<string>(); var bought = new List<Vector3Int>(); int presses = 0;
            while (presses < 60)
            {
                int before = revealed.Count;
                GridManager.instance.OnHintClicked(); presses++;
                if (revealed.Count == before) break;
                var nh = revealed.Select(h => new Vector3Int(h.col, h.row, 0)).First(h => !bought.Contains(h));
                bought.Add(nh); Buy(nh, refused);
            }
            yield return 0.3f;
            string hud = HudScore(), pat = HudBudget();
            GridManager.instance.OnSubmitClicked();
            yield return 0.3f;
            W($"A1.8 {id} hint presses={presses} hinted+bought={bought.Count} (optimal corridor has {OptimalCorridor().Count}) sidebar='{hud}' patches='{pat}' optUtil={Def.optUtil} -> result='{PopupResult()}' text='{PopupScore()}'" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
        }

        // ---- 6: road can be selected and bought ----
        yield return LoadBoard("level-1_landscape_9");
        {
            var road = new Vector3Int(6, 3, 0); var refused = new List<string>();
            var wt = GameTiles.instance.tiles[road];
            string s0 = HudScore(), b0 = HudBudget();
            bool ok = Buy(road, refused);
            yield return 0.3f;
            bool ring = Priv<Dictionary<Vector3Int, SpriteRenderer>>(GridManager.instance, "_cellMarks").ContainsKey(road);
            W($"A1.6 level-1_landscape_9 cell (6,3) type={TypeAt(road)} locked={wt.Locked} utility={wt.ecoVal} cost={wt.Cost}: bought={ok} score {s0}->{HudScore()} patches {b0}->{HudBudget()} selection ring drawn={ring}");
            foreach (var p in OptimalCorridor()) Buy(p, refused);
            yield return 0.3f;
            string hud = HudScore();
            yield return Shot("A1-6-road-corridor-level1-landscape9");
            var rs = CellScreen(road);
            Crop("A1-6-road-corridor-level1-landscape9", "A1-6-road-tile-1to1", (int)rs.x - 160, (int)rs.y - 120, 320, 240);
            GridManager.instance.OnSubmitClicked();
            yield return 0.3f;
            W($"A1.6 corridor through road: road cells in corridor={OptimalCorridor().Count(p => TypeAt(p) == "road")} sidebar='{hud}' optUtil={Def.optUtil} result='{PopupResult()}' text='{PopupScore()}'" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
            // A-2: what the road tile is drawn with.
            var tile = GridManager.instance.GetTypeTile("road") as UnityEngine.Tilemaps.Tile;
            foreach (var t in new[] { "road", "forest", "city", "farmland", "grassland", "habitat" })
            {
                var tt = GridManager.instance.GetTypeTile(t) as UnityEngine.Tilemaps.Tile;
                string sp = tt != null && tt.sprite != null ? $"sprite '{tt.sprite.name}' texture '{AssetDatabase.GetAssetPath(tt.sprite.texture)}' {tt.sprite.texture.width}x{tt.sprite.texture.height} tileColor={Hex(tt.color)}" : "NO SPRITE";
                W($"A2 tile '{t}': asset '{(tt != null ? AssetDatabase.GetAssetPath(tt) : "none")}' {sp}");
            }
        }

        // ---- 3 + 4: reveal legend, overlap identifiable, habitat stays blue ----
        yield return LoadBoard(RevealId);
        {
            var refused = new List<string>();
            var hab = Cells().Where(c => TypeAt(c) == "habitat").ToList();
            var tm = GameTiles.instance.Tilemap;
            yield return Shot("A1-4-before-reveal-level7");
            var before = hab.Select(h => PixelAt("A1-4-before-reveal-level7", CellScreen(h))).ToList();
            var tilesBefore = hab.Select(h => tm.GetTile(h)).ToList();
            RevealMix(out var overlap, out var missed, out var wrong, refused);
            yield return 0.4f;
            GridManager.instance.OnSubmitClicked();
            yield return 0.5f;
            W($"A1.3 {RevealId} submit: result='{PopupResult()}' text='{PopupScore()}'");
            UnityEngine.Object.FindObjectsOfType<Button>(true).First(b => b.name == "BestCorridorBtn").onClick.Invoke();
            yield return 0.8f;
            yield return Shot("A1-3-reveal-level7");
            W("A1.3 " + LegendSummary());
            W($"A1.3 rings: both={overlap.Count} [{MarkSummary(overlap)}]  optimal-only={missed.Count} [{MarkSummary(missed)}]  player-only={wrong.Count} [{MarkSummary(wrong)}]" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
            for (int i = 0; i < hab.Count; i++)
            {
                var h = hab[i]; var after = PixelAt("A1-3-reveal-level7", CellScreen(h));
                W($"A1.4 habitat ({h.x},{h.y}): tile asset unchanged={tm.GetTile(h) == tilesBefore[i]} ('{tm.GetTile(h).name}') tint={Hex(tm.GetColor(h))} ring=[{MarkSummary(new[] { h })}] centre pixel before={Hex(before[i])} after reveal={Hex(after)}");
                var s = CellScreen(h);
                Crop("A1-3-reveal-level7", $"A1-4-habitat-{h.x}-{h.y}-on-reveal-1to1", (int)s.x - 160, (int)s.y - 120, 320, 240);
            }
        }

        // ---- A-3: sell / refund ----
        foreach (var id in new[] { "level-1_landscape_1", "level-5_landscape_1", "level-9_landscape_8" })
        {
            yield return LoadBoard(id);
            var refused = new List<string>(); var path = OptimalCorridor();
            string startS = HudScore(), startB = HudBudget();
            for (int i = 0; i < 4; i++) Buy(path[i], refused);
            yield return 0.3f;
            string s0 = HudScore(), b0 = HudBudget();
            var t5 = GameTiles.instance.tiles[path[4]];
            Buy(path[4], refused); yield return 0.3f;
            string s1 = HudScore(), b1 = HudBudget();
            Sell(path[4]); yield return 0.3f;
            string s2 = HudScore(), b2 = HudBudget();
            W($"A3 {id} last-bought: before purchase score={s0} patches={b0} | after buying ({path[4].x},{path[4].y}) {t5.Type} util {t5.ecoVal} cost {t5.Cost}: score={s1} patches={b1} | after selling it: score={s2} patches={b2} -> {(s2 == s0 && b2 == b0 ? "RESTORED" : "NOT RESTORED")}");
            // Sell one from the middle of what is held (not the last bought).
            var mid = GameTiles.instance.tiles[path[1]];
            Sell(path[1]); yield return 0.3f;
            string s3 = HudScore(), b3 = HudBudget();
            Buy(path[1], refused); yield return 0.3f;
            W($"A3 {id} earlier-bought: holding 4 score={s2} patches={b2} | sell ({path[1].x},{path[1].y}) util {mid.ecoVal} cost {mid.Cost}: score={s3} patches={b3} (expect {int.Parse(s2) - mid.ecoVal}/{int.Parse(b2) + mid.Cost}) | buy back: score={HudScore()} patches={HudBudget()} -> {(HudScore() == s2 && HudBudget() == b2 && s3 == (int.Parse(s2) - mid.ecoVal).ToString() && b3 == (int.Parse(b2) + mid.Cost).ToString() ? "RESTORED" : "NOT RESTORED")}");
            // Sell after a submit that did not connect (sidebar shows 0 until the corridor changes).
            GridManager.instance.OnSubmitClicked(); yield return 0.3f;
            string sSub = HudScore();
            Priv<GameObject>(GridManager.instance, "_submitPopup").SetActive(false);
            Buy(path[4], refused); yield return 0.3f;
            string s4 = HudScore(), b4 = HudBudget();
            Sell(path[4]); yield return 0.3f;
            W($"A3 {id} after a not-connected submit: sidebar during popup={sSub} | buy 5th: score={s4} patches={b4} | sell it: score={HudScore()} patches={HudBudget()} -> {(HudScore() == s0 && HudBudget() == b0 ? "RESTORED" : "NOT RESTORED")}");
            // Sell during the reveal.
            Buy(path[4], refused); yield return 0.2f;
            GridManager.instance.OnSubmitClicked(); yield return 0.3f;
            UnityEngine.Object.FindObjectsOfType<Button>(true).First(b => b.name == "BestCorridorBtn").onClick.Invoke();
            yield return 0.5f;
            string sRev = HudScore(), bRev = HudBudget();
            Sell(path[4]); yield return 0.3f;
            W($"A3 {id} sell during reveal: sidebar while revealed score={sRev} patches={bRev} | after selling the 5th: score={HudScore()} patches={HudBudget()} -> {(HudScore() == s0 && HudBudget() == b0 ? "RESTORED" : "NOT RESTORED")}");
            // Sell everything: back to the start.
            for (int i = 0; i < 4; i++) Sell(path[i]);
            yield return 0.3f;
            W($"A3 {id} sell all: score={HudScore()} patches={HudBudget()} (level start {startS}/{startB}) internal score={GameTiles.instance.score} budget={GameTiles.instance.budget} held={GameTiles.instance.boughtTiles.Count} -> {(HudScore() == startS && HudBudget() == startB ? "RESTORED" : "NOT RESTORED")}" +
              (refused.Count > 0 ? "  REFUSED " + string.Join(", ", refused) : ""));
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
            // The popup's own line for the player: "<b>You</b>  N pts · ..." (F-3e layout).
            var m = System.Text.RegularExpressions.Regex.Match(pop ?? "", @"You</b>\s+(\d+) pts");
            string popYou = m.Success ? m.Groups[1].Value : "UNPARSED";
            int opt = Def.optUtil;
            bool ok = hud == opt.ToString() && popYou == opt.ToString() && refused.Count == 0;
            if (ok) pass++;
            W($"F1 {id,-22} optUtil={opt}  sidebar='{hud}'  popupYou='{popYou}'  sumUtilBought={SumUtilBought()}  bought={path.Count - refused.Count}/{path.Count}  patchesLeft='{HudBudget()}'  {(ok ? "MATCH" : "MISMATCH")}" +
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
