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
        _shotSub = run == "CONTRAST" ? "2026-11-19-contrast" : null;
        Directory.CreateDirectory(ShotDir);
        W($"RUN {run}  Screen={Screen.width}x{Screen.height}");
        switch (run)
        {
            case "F1": yield return F1(); break;
            case "F2": yield return F2(); break;
            case "F7": yield return F7(); break;
            case "VIS": yield return Vis(); break;
            case "CONTRAST": yield return Contrast(); break;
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
