using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.UI;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using System.Text.RegularExpressions; // Required for manual parsing

public class GridManager : MonoBehaviour
{
    public static GridManager instance; // Singleton for easy access

    public enum Difficulty { Easy = 0, Medium = 1, Hard = 2 }

    [Header("Tilemap Setup")]
    [Tooltip("Assign your hex Tilemap here (Grid layout: Hexagonal).")]
    [SerializeField] private Tilemap tilemap;
    [SerializeField] private List<TileTypeEntry> tileTypeEntries;
    private Dictionary<string, TileBase> _tileTypeMap;

    [Header("LevelDefinitions (nested serializable objects)")]
    [SerializeField] private LevelDefinition level1Easy8x8;   // width=8,  height=8
    [SerializeField] private LevelDefinition level2Med10x10;  // width=10, height=10
    [SerializeField] private LevelDefinition level3Hard12x12; // width=12, height=12
    [SerializeField] private LevelDefinition level4;          // optional
    [SerializeField] private LevelDefinition level5;          // optional

    [Header("Value Overlay (optional)")]
    [SerializeField] private bool showCellValues = true;
    [SerializeField] private TextMeshPro valueLabelPrefab;      // world-space TMP (3D) prefab
    [SerializeField] private Transform labelsParent;            // empty parent for labels (optional)
    [SerializeField] private float costLabelFontSize = 2.0f;    // cost label size (tune in Inspector)
    [SerializeField] private float hintLabelFontSize = 2.4f;    // hint label size (tune in Inspector)
    [SerializeField] private TileBase goldTile;                 // optimal-corridor highlight tile (assign in Inspector)
    [SerializeField] private TextMeshProUGUI levelLabel;        // scene "Level Label"; written in LoadComplete

    [Header("Grid Size Presets")]
    [Tooltip("Per grid-size (width x height) transform for the Grid root. Keyed by loaded dimensions, NOT level number. The camera stays fixed; the grid is hand-placed per size.")]
    [SerializeField] private List<GridSizePreset> gridSizePresets = new List<GridSizePreset>
    {
        new GridSizePreset { width = 8,  height = 8,  gridScale = new Vector3(6f, 6f, 6f),       gridPosition = new Vector3(25.7f, 9.3f, -5f) },
        new GridSizePreset { width = 10, height = 10, gridScale = new Vector3(4.8f, 4.8f, 4.8f), gridPosition = new Vector3(25f, 9f, -5f) },
        new GridSizePreset { width = 12, height = 12, gridScale = new Vector3(4f, 4f, 4f),       gridPosition = new Vector3(25f, 9f, -5f) },
    };

    private readonly List<TextMeshPro> spawnedLabels = new();
    private GameTiles tilesManager;
    private LevelDefinition def;
    private int currentLevelNumber;
    private bool _isLoading;

    // --- LOGIC ENGINE ---
    private HexagonGrid logicGrid;
    private HashSet<(int col, int row)> _revealedHints = new HashSet<(int col, int row)>();

    [Header("Submit Popup")]
    [SerializeField] private Sprite popupBoardSprite;
    [SerializeField] private Sprite popupLogoSprite;
    [SerializeField] private Sprite popupPawlSprite;
    [SerializeField] private Sprite popupPlayAgainSprite;
    [SerializeField] private Sprite popupBestCorridorSprite;
    [SerializeField] private Sprite popupHallOfFameSprite;
    [SerializeField] private Sprite popupCloseSprite;
    [SerializeField] private Sprite popupButterflySprite;
    [SerializeField] private Canvas popupCanvas;
    [SerializeField] private TextMeshProUGUI budgetWarningText;

    private GameObject _submitPopup;
    private TextMeshProUGUI _resultText;
    private TextMeshProUGUI _scoreText;
    private int _currentOptUtil = 1;
    private LevelDefinition _currentDef;
    private Coroutine _budgetWarningCoroutine;

    void Awake()
    {
        instance = this;
        tilesManager = GameTiles.instance ?? FindObjectOfType<GameTiles>();
        if (tilesManager != null && tilesManager.Tilemap == null && tilemap != null)
            tilesManager.Tilemap = tilemap;

        _tileTypeMap = new Dictionary<string, TileBase>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var entry in tileTypeEntries)
            if (entry != null && !string.IsNullOrEmpty(entry.typeName) && entry.tile != null)
                _tileTypeMap[entry.typeName.Trim().ToLower()] = entry.tile;
    }

    void Start()
    {
        if (popupCanvas == null)
        {
            var popupCanvasGO = new GameObject("PopupCanvas");
            var pc = popupCanvasGO.AddComponent<Canvas>();
            pc.renderMode = RenderMode.ScreenSpaceOverlay;
            pc.sortingOrder = 100;
            popupCanvasGO.AddComponent<CanvasScaler>();
            popupCanvasGO.AddComponent<GraphicRaycaster>();
            popupCanvas = pc;
        }

        CreateSubmitPopup();

        string baseUrl = GetBaseUrl();

        // Path A: a concrete composite id (level-<N>_landscape_<n>) was selected.
        // Fetch it directly.
        if (!string.IsNullOrEmpty(GameState.SelectedLevelId)
            && CatalogService.TryParseLevel(GameState.SelectedLevelId, out int parsedLevel))
        {
            _isLoading = true;
            currentLevelNumber = parsedLevel;
            GameState.SelectedLevel = parsedLevel;
            StartCoroutine(FetchAndProcess(baseUrl, GameState.SelectedLevelId, parsedLevel));
            return;
        }

        // Path B: route the numeric level through the catalog (load-once,
        // clamp to the catalog's level range, pick a random landscape for it).
        StartCoroutine(LoadLevelFlow(GameState.SelectedLevel, baseUrl));
    }

    // Routes a numeric level request through the catalog flow (Path B).
    public void LoadLevel(int levelNumber)
    {
        StartCoroutine(LoadLevelFlow(levelNumber, GetBaseUrl()));
    }

    // Path B: ensure catalog -> clamp to [MinLevel, MaxLevel] -> pick a random
    // landscape for the level -> write composite id to GameState -> fetch it.
    private IEnumerator LoadLevelFlow(int requestedLevel, string baseUrl)
    {
        _isLoading = true;

        bool ready = false;
        yield return CatalogService.EnsureLoaded(baseUrl,
            () => ready = true,
            (err) => Debug.LogWarning(
                $"[LevelLoad] FALLBACK: catalog load failed ({err}). Using local fallback grid for level {requestedLevel}."));

        if (!ready)
        {
            currentLevelNumber = Mathf.Max(1, requestedLevel);
            GameState.SelectedLevel = currentLevelNumber;
            _isLoading = false;
            LoadLevelFallback(currentLevelNumber);
            yield break;
        }

        int level = Mathf.Clamp(requestedLevel, CatalogService.MinLevel, CatalogService.MaxLevel);
        currentLevelNumber = level;
        GameState.SelectedLevel = level;

        string id = CatalogService.PickRandomLandscapeId(level);
        if (string.IsNullOrEmpty(id))
        {
            Debug.LogWarning($"[LevelLoad] FALLBACK: no catalog landscapes for level {level}. Using local fallback grid.");
            _isLoading = false;
            LoadLevelFallback(level);
            yield break;
        }

        GameState.SelectedLevelId = id;
        yield return FetchAndProcess(baseUrl, id, level);
    }

    // Fetches a composite id and processes it, with explicit fallback logging
    // so a fallback grid can never masquerade as a real load.
    private IEnumerator FetchAndProcess(string baseUrl, string id, int levelForFallback)
    {
        yield return LevelJsonLoader.LoadLevelJsonById(baseUrl, id,
            (json) =>
            {
                try { ProcessLoadedJson(json, id); }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"[LevelLoad] FALLBACK: parse failed for id '{id}': {ex.Message}. Using local fallback grid for level {levelForFallback}.");
                    LoadLevelFallback(levelForFallback);
                }
            },
            (err) =>
            {
                Debug.LogWarning($"[LevelLoad] FALLBACK: fetch failed for id '{id}' ({err}). Using local fallback grid for level {levelForFallback}.");
                LoadLevelFallback(levelForFallback);
            });

        _isLoading = false;
    }

    private static string GetBaseUrl()
    {
        var cfg = Resources.Load<ApiConfig>("ApiConfig");
        return (cfg != null && !string.IsNullOrEmpty(cfg.baseApiUrl))
            ? cfg.baseApiUrl.Trim().TrimEnd('/')
            : "http://127.0.0.1:4000";
    }

    private void ProcessLoadedJson(string json, string loadedId)
    {
        var lj = JsonUtility.FromJson<LevelJson>(json);
        var d = LevelDefinitionMapper.FromJson(lj);

        if (d.ecoData1 == null || d.ecoData1.Count == 0 || (d.ecoData1.Count > 0 && d.ecoData1[1] == 0))
        {
            Debug.LogWarning("EcoData1 appears empty/zero. Attempting Manual Parse...");
            d.ecoData1 = ManualParseList(json, "\"utilities\"");
            Debug.Log($"Manual Parse Result: {d.ecoData1.Count} items found. Index 1 value: {(d.ecoData1.Count > 1 ? d.ecoData1[1] : -1)}");
        }

        PrepareDefinition(d, currentLevelNumber);
        Debug.Log($"[LevelLoad] OK {loadedId} (w={d.width},h={d.height})");
        LoadComplete(d, currentLevelNumber);
    }

    private List<int> ManualParseList(string json, string fieldName)
    {
        List<int> result = new List<int>();
        int startIdx = json.IndexOf(fieldName);
        if (startIdx == -1) return result;

        int arrayStart = json.IndexOf('[', startIdx);
        int arrayEnd = json.IndexOf(']', arrayStart);
        if (arrayStart == -1 || arrayEnd == -1) return result;

        string content = json.Substring(arrayStart + 1, arrayEnd - arrayStart - 1);
        string[] parts = content.Split(',');

        foreach (var p in parts)
        {
            if (int.TryParse(p.Trim(), out int val))
                result.Add(val);
        }
        return result;
    }

    private void LoadLevelFallback(int levelNumber)
    {
        LevelDefinition candidate = null;
        try { candidate = GridLayouts.GetLayout(levelNumber); }
        catch { }

        if (candidate == null)
        {
            candidate = levelNumber switch
            {
                1 => level1Easy8x8,
                2 => level2Med10x10,
                3 => level3Hard12x12,
                4 => level4,
                5 => level5,
                _ => null
            };
        }

        if (candidate == null)
        {
            Debug.LogError($"GridManager: No LevelDefinition available for level {levelNumber}");
            return;
        }

        PrepareDefinition(candidate, levelNumber);
        LoadComplete(candidate, levelNumber);
        Debug.Log($"[GridManager] Painted {candidate.width}x{candidate.height} (level {levelNumber}).");
    }

    public void ReloadCurrent()
    {
        _revealedHints.Clear();

        // Replay the exact same landscape when we have its composite id (so Play
        // Again / reset stays on the same board); otherwise route through the
        // catalog for a fresh pick.
        if (!string.IsNullOrEmpty(GameState.SelectedLevelId)
            && CatalogService.TryParseLevel(GameState.SelectedLevelId, out _))
        {
            _isLoading = true;
            StartCoroutine(FetchAndProcess(GetBaseUrl(), GameState.SelectedLevelId, currentLevelNumber));
            return;
        }

        LoadLevel(currentLevelNumber);
    }

    public void ResetCurrentLevel()
    {
        if (_currentDef == null || tilesManager == null) return;

        // Restore the full board terrain from level data (re-locks flags via each tile asset)
        // before the tint-clear loop below re-unlocks and whites them out.
        PaintTiles(_currentDef);

        foreach (var tile in tilesManager.tiles.Values)
        {
            if (tile.Purchased)
            {
                tile.Purchased = false;
                tile.TilemapMember.SetTileFlags(tile.LocalPlace, TileFlags.None);
                tile.TilemapMember.SetColor(tile.LocalPlace, Color.white);
            }
            else
            {
                tile.TilemapMember.SetTileFlags(tile.LocalPlace, TileFlags.None);
                tile.TilemapMember.SetColor(tile.LocalPlace, Color.white);
            }
        }

        tilesManager.score = 0;
        tilesManager.budget = _currentDef.budget;
        tilesManager.boughtTiles.Clear();
        _revealedHints.Clear();

        if (_submitPopup != null)
            _submitPopup.SetActive(false);

        Debug.Log("[GridManager] Level reset. Landscape unchanged.");
    }

    // Catalog flow clamps to the real [MinLevel, MaxLevel] range, so no 1..5 clamp here.
    public void NextLevel() => LoadLevel(currentLevelNumber + 1);

    public void StartLevelById(string levelId)
    {
        if (_isLoading) return;
        _isLoading = true;

        var cfg = Resources.Load<ApiConfig>("ApiConfig");
        string baseUrl = (cfg != null) ? cfg.baseApiUrl : "http://localhost:4000/levels/";

        StartCoroutine(LevelJsonLoader.LoadLevelJsonById(baseUrl, levelId, (json) =>
        {
            try { ProcessLoadedJson(json, levelId); }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"JSON parse failed for level id {levelId}: {ex.Message}. Falling back.");
                _isLoading = false;
                LoadLevelFallback(GameState.SelectedLevel);
            }
        }, (err) =>
        {
            Debug.LogWarning($"JSON load failed ({levelId}): {err}; falling back");
            _isLoading = false;
            LoadLevelFallback(GameState.SelectedLevel);
        }));
    }

    private void LoadComplete(LevelDefinition d, int levelNumber)
    {
        def = d;
        _currentDef = d;
        _currentOptUtil = d.optUtil > 0 ? d.optUtil : 1;

        if (levelLabel != null) levelLabel.text = $"Level {levelNumber:00}";

        int ecoCount = (def.ecoData1 != null) ? def.ecoData1.Count : 0;
        Debug.Log($"[LoadComplete] Level Data Loaded. EcoData1 Count: {ecoCount}, Budget (Tile Limit): {d.budget}");

        if (ecoCount == 0) Debug.LogError("CRITICAL: EcoData1 is EMPTY. Tiles will have 0 Value.");

        ApplyGridPresetForSize(def.width, def.height);
        PaintTiles(def);
        ApplyToWorldTiles(def);
        if (showCellValues && valueLabelPrefab != null) SpawnValueLabels(def);
        else ClearValueLabels();

        InitializeLogicGrid(def);
        _isLoading = false;
    }

    private void InitializeLogicGrid(LevelDefinition d)
    {
        logicGrid = new HexagonGrid(d.width);

        for (int y = 0; y < d.height; y++)
        {
            for (int x = 0; x < d.width; x++)
            {
                int jsonRow = y;
                int idx = jsonRow * d.width + x;

                if (idx < 0 || idx >= d.CellCount) continue;

                var hex = logicGrid.GetHexByCoords(x, y);

                if (hex != null)
                {
                    hex.Optimal = (idx < d.optimalData.Count) ? d.optimalData[idx] : 0;
                    hex.Utility = (idx < d.ecoData1.Count) ? d.ecoData1[idx] : 0;

                    string tileTypeStr = (idx < d.tileTypes.Count) ? d.tileTypes[idx] : "";
                    hex.Type = (!string.IsNullOrEmpty(tileTypeStr)) ? tileTypeStr.Trim().ToLower() : "forest";
                }
            }
        }
        Debug.Log("Logic Grid Initialized.");
    }

    public void OnHintClicked()
    {
        if (logicGrid == null || tilesManager == null) return;

        List<(int col, int row)> purchased = new List<(int, int)>();
        foreach (var kv in tilesManager.boughtTiles)
        {
            purchased.Add((kv.Key.x, kv.Key.y));
        }

        try
        {
            var hintTuple = logicGrid.GetHint(purchased, _revealedHints);
            if (hintTuple.col == -1 && hintTuple.row == -1)
            {
                Debug.Log("All hints revealed.");
                return;
            }
            _revealedHints.Add((hintTuple.col, hintTuple.row));
            Vector3Int hintPos = new Vector3Int(hintTuple.col, hintTuple.row, 0);

            if (tilesManager.tiles.TryGetValue(hintPos, out WorldTile tile))
            {
                // UNLOCK FLAGS: Required to allow color changes via script
                tile.TilemapMember.SetTileFlags(tile.LocalPlace, TileFlags.None);

                // HIGHLIGHT: Set to Yellow
                tile.TilemapMember.SetColor(tile.LocalPlace, new Color(0f, 0f, 0.5f));

                if (valueLabelPrefab != null)
                {
                    var label = Instantiate(valueLabelPrefab, labelsParent ? labelsParent : tilemap.transform.parent);
                    label.transform.position = tile.TilemapMember.GetCellCenterWorld(tile.LocalPlace) + new Vector3(0, 0, -1);
                    label.text = "HINT";
                    label.color = Color.yellow;
                    label.fontSize = hintLabelFontSize;
                    Destroy(label.gameObject, 3f);
                }
                Debug.Log($"Hint highlighted at: {hintPos}");
            }
        }
        catch (System.Exception e)
        {
            Debug.Log("No hint available (or grid error): " + e.Message);
        }
    }

    public void OnSubmitClicked()
    {
        if (_submitPopup == null)
        {
            Debug.LogError("[GridManager] _submitPopup is null. Was CreateSubmitPopup() called?");
            return;
        }

        if (logicGrid == null || tilesManager == null) return;

        List<(int col, int row)> purchased = new List<(int, int)>();
        foreach (var kv in tilesManager.boughtTiles)
        {
            purchased.Add((kv.Key.x, kv.Key.y));
        }

        var (isConnected, visited) = logicGrid.isValidCorridor(purchased);

        float rawScore = tilesManager != null ? tilesManager.score : 0f;
        float pct = Mathf.Round((rawScore / _currentOptUtil) * 100f);

        Debug.Log($"[Submit] isConnected={isConnected}, rawScore={rawScore}, optUtil={_currentOptUtil}, optimalDataCount={(_currentDef?.optimalData != null ? _currentDef.optimalData.Count : -1)}");
        if (_submitPopup != null) _submitPopup.SetActive(true);

        if (isConnected)
        {
            if (_resultText != null)
                _resultText.text = "Your corridor was tested by Pawl";
            if (_scoreText != null)
                _scoreText.text = $"{(int)rawScore} pts";
        }
        else
        {
            if (_resultText != null)
                _resultText.text = "Your corridor was tested by Pawl";
            if (_scoreText != null)
            {
                _scoreText.text = "Path not connected.\nConnect both habitats to score.";
                _scoreText.fontSize = 22;
            }
        }
    }

    private void PrepareDefinition(LevelDefinition d, int levelNumber)
    {
        if (d.width <= 0 || d.height <= 0)
        {
            if (levelNumber == 1) { d.width = 8; d.height = 8; }
            if (levelNumber == 2) { d.width = 10; d.height = 10; }
            if (levelNumber == 3) { d.width = 12; d.height = 12; }
        }

        d.EnsureSize(d.width, d.height, defaultTileType: "forest", defaultCost: 1);

        bool looksEmpty = d.tileTypes == null || d.tileTypes.Count == 0 || d.tileTypes.Count != d.width * d.height;

        if (looksEmpty)
        {
            switch (levelNumber)
            {
                case 1: d.Fill((x, y, w, h) => ((x + y) % 2 == 0) ? "habitat" : "forest"); break;
                case 2: d.Fill((x, y, w, h) => (x == w / 2) ? "forest" : "habitat"); break;
                case 3: d.Fill((x, y, w, h) => (x == y || x == (w - 1 - y)) ? "grassland" : "habitat"); break;
                default: d.Fill((x, y, w, h) => "forest"); break;
            }
        }
    }

    private void PaintTiles(LevelDefinition d)
    {
        int total = d.width * d.height;
        if (total <= 0) { tilemap.ClearAllTiles(); return; }

        var tileArray = new TileBase[total];

        for (int y = 0; y < d.height; y++)
            for (int x = 0; x < d.width; x++)
            {
                int jsonRow = y;
                int idx = jsonRow * d.width + x;
                string tileTypeStr = (idx >= 0 && idx < d.tileTypes.Count) ? d.tileTypes[idx] : null;
                int visualIdx = y * d.width + x;

                string tileKey = (tileTypeStr != null) ? tileTypeStr.Trim().ToLower() : "forest";
                TileBase visualTile = _tileTypeMap.TryGetValue(tileKey, out var t) ? t : null;

                tileArray[visualIdx] = visualTile;
            }

        tilemap.ClearAllTiles();
        tilemap.SetTilesBlock(new BoundsInt(0, 0, 0, d.width, d.height, 1), tileArray);
        tilemap.RefreshAllTiles();
        tilemap.CompressBounds();
    }

    private void ApplyToWorldTiles(LevelDefinition d)
    {
        if (tilesManager == null)
            tilesManager = GameTiles.instance ?? FindObjectOfType<GameTiles>();
        if (tilesManager == null) return;

        if (tilesManager.Tilemap == null && tilemap != null)
            tilesManager.Tilemap = tilemap;

        tilesManager.RebuildFromTilemap(tilemap ?? tilesManager.Tilemap);

        tilesManager.budget = d.budget;
        tilesManager.score = 0;
        tilesManager.boughtTiles.Clear();

        foreach (var kv in tilesManager.tiles)
        {
            var wTile = kv.Value;
            int idx = wTile.LocalPlace.y * d.width + wTile.LocalPlace.x;

            if (idx < 0 || idx >= d.CellCount) continue;

            wTile.Cost = (d.costData != null && idx < d.costData.Count) ? d.costData[idx] : 1;
            wTile.ecoVal = (d.ecoData1 != null && idx < d.ecoData1.Count) ? d.ecoData1[idx] : 0;
            wTile.ecoVal2 = (d.ecoData2 != null && idx < d.ecoData2.Count) ? d.ecoData2[idx] : 0;
            wTile.ecoVal3 = (d.ecoData3 != null && idx < d.ecoData3.Count) ? d.ecoData3[idx] : 0;

            if (d.lockedData != null && idx < d.lockedData.Count && d.lockedData[idx] > 0)
            {
                wTile.Purchased = wTile.Locked = true;
                tilesManager.boughtTiles[wTile.LocalPlace] = wTile;
                tilesManager.score += wTile.ecoVal + wTile.ecoVal2 + wTile.ecoVal3;
            }

            string tileTypeStr = (d.tileTypes != null && idx < d.tileTypes.Count)
                ? d.tileTypes[idx].Trim().ToLower()
                : "forest";
            wTile.Type = tileTypeStr;
            wTile.Locked = IsLockedType(tileTypeStr);
        }
    }

    // Only habitat is locked: the two habitat terminals belong to the model, not the player.
    // Road is purchasable -- the optimal corridor crosses road on some landscapes.
    public static bool IsLockedType(string tileType) => tileType == "habitat";

    // Repaints one cell back to its original terrain tile from level data (via _tileTypeMap, the same
    // source PaintTiles uses). Unlocks the cell's color flags so subsequent SetColor tints apply.
    public void RestoreTileVisual(WorldTile tile)
    {
        if (tile == null || string.IsNullOrEmpty(tile.Type)) return;
        if (_tileTypeMap != null && _tileTypeMap.TryGetValue(tile.Type, out var t) && t != null)
        {
            tile.TilemapMember.SetTile(tile.LocalPlace, t);
            tile.TilemapMember.SetTileFlags(tile.LocalPlace, TileFlags.None);
        }
    }

    // Public accessor so callers (e.g. TileFunctions) can resolve a tile by type without exposing _tileTypeMap.
    public TileBase GetTypeTile(string type)
    {
        if (_tileTypeMap != null && !string.IsNullOrEmpty(type) && _tileTypeMap.TryGetValue(type, out var t)) return t;
        return null;
    }

    private void SpawnValueLabels(LevelDefinition d)
    {
        ClearValueLabels();
        for (int y = 0; y < d.height; y++)
            for (int x = 0; x < d.width; x++)
            {
                int idx = y * d.width + x;
                if (idx < 0 || idx >= d.CellCount) continue;
                int val = (d.ecoData1 != null && idx < d.ecoData1.Count) ? d.ecoData1[idx] : 0;
                var cell = new Vector3Int(x, y, 0);
                var world = tilemap.GetCellCenterWorld(cell);
                var label = Instantiate(valueLabelPrefab, labelsParent ? labelsParent : tilemap.transform.parent);
                label.transform.position = world;
                label.text = val.ToString();
                label.alignment = TextAlignmentOptions.Center;
                var tmp = label.GetComponent<TextMeshPro>();
                if (tmp != null)
                {
                    tmp.fontSize = costLabelFontSize;
                    tmp.color = Color.white;
                    tmp.fontStyle = FontStyles.Bold;
                    tmp.outlineWidth = 0.3f;
                    tmp.outlineColor = Color.black;
                }
                spawnedLabels.Add(label);
            }
    }

    private void ClearValueLabels()
    {
        for (int i = spawnedLabels.Count - 1; i >= 0; i--)
            if (spawnedLabels[i]) Destroy(spawnedLabels[i].gameObject);
        spawnedLabels.Clear();
    }

    // Hand-places the Grid root per loaded SIZE (width x height), NOT level number.
    // The camera is fixed (never moved in code); each grid size is positioned/scaled so it
    // falls within the authored camera view. Unmatched sizes are left untouched (no guessing).
    private void ApplyGridPresetForSize(int width, int height)
    {
        if (tilemap == null) return;

        // The Grid component sits on the parent of the Tilemap; that parent is the root we move/scale.
        Transform gridRoot = tilemap.transform.parent;
        if (gridRoot == null)
        {
            Debug.LogWarning($"[GridPreset] Tilemap has no parent Grid root; cannot place {width}x{height}.");
            return;
        }

        foreach (var preset in gridSizePresets)
        {
            if (preset != null && preset.width == width && preset.height == height)
            {
                gridRoot.localScale = preset.gridScale;
                gridRoot.localPosition = preset.gridPosition;
                Debug.Log($"[GridPreset] Applied {width}x{height}: scale={preset.gridScale}, pos={preset.gridPosition}.");
                return;
            }
        }

        Debug.LogWarning($"[GridPreset] No preset for size {width}x{height}; leaving Grid transform unchanged.");
    }

    private void CreateSubmitPopup()
    {
        if (popupCanvas == null)
        {
            Debug.LogError("[GridManager] popupCanvas not assigned in Inspector. Submit popup will not work.");
            return;
        }

        // Root overlay — full screen dark tint
        _submitPopup = new GameObject("SubmitPopup_Overlay");
        _submitPopup.transform.SetParent(popupCanvas.transform, false);
        var overlayRect = _submitPopup.AddComponent<RectTransform>();
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        overlayRect.offsetMin = Vector2.zero;
        overlayRect.offsetMax = Vector2.zero;
        var overlayImg = _submitPopup.AddComponent<Image>();
        overlayImg.color = new Color(0f, 0f, 0f, 0.55f);

        // Board panel — slightly lower to give logo room above top edge
        var boardGO = new GameObject("Board");
        boardGO.transform.SetParent(_submitPopup.transform, false);
        var boardRect = boardGO.AddComponent<RectTransform>();
        boardRect.anchorMin = new Vector2(0.5f, 0.5f);
        boardRect.anchorMax = new Vector2(0.5f, 0.5f);
        boardRect.pivot = new Vector2(0.5f, 0.5f);
        boardRect.sizeDelta = new Vector2(1080.7f, 530.1f);
        boardRect.anchoredPosition = new Vector2(0f, 42.6f);
        var boardImg = boardGO.AddComponent<Image>();
        boardImg.sprite = popupBoardSprite;
        boardImg.type = Image.Type.Simple;
        boardImg.preserveAspect = true;

        // Logo — overlaps top edge of board, shifted right toward center
        var logoGO = new GameObject("Logo");
        logoGO.transform.SetParent(boardGO.transform, false);
        var logoRect = logoGO.AddComponent<RectTransform>();
        logoRect.anchorMin = new Vector2(0.5f, 0.5f);
        logoRect.anchorMax = new Vector2(0.5f, 0.5f);
        logoRect.pivot = new Vector2(0.5f, 1f);
        logoRect.sizeDelta = new Vector2(380f, 191.54f);
        logoRect.anchoredPosition = new Vector2(-2.8f, 260.76f);
        var logoImg = logoGO.AddComponent<Image>();
        logoImg.sprite = popupLogoSprite;
        logoImg.preserveAspect = true;

        // Pawl running character — right side
        var pawlGO = new GameObject("Pawl");
        pawlGO.transform.SetParent(boardGO.transform, false);
        var pawlRect = pawlGO.AddComponent<RectTransform>();
        pawlRect.anchorMin = new Vector2(0.5f, 0.5f);
        pawlRect.anchorMax = new Vector2(0.5f, 0.5f);
        pawlRect.pivot = new Vector2(0.5f, 0.5f);
        pawlRect.sizeDelta = new Vector2(280.6f, 281.2f);
        pawlRect.anchoredPosition = new Vector2(169.1f, -65.5f);
        var pawlImg = pawlGO.AddComponent<Image>();
        pawlImg.sprite = popupPawlSprite;
        pawlImg.preserveAspect = true;

        // Butterfly decoration
        var butterflyGO = new GameObject("Butterfly");
        butterflyGO.transform.SetParent(boardGO.transform, false);
        var bfRect = butterflyGO.AddComponent<RectTransform>();
        bfRect.anchorMin = new Vector2(0.5f, 1f);
        bfRect.anchorMax = new Vector2(0.5f, 1f);
        bfRect.pivot = new Vector2(0.5f, 0.5f);
        bfRect.sizeDelta = new Vector2(70f, 57.9f);
        bfRect.anchoredPosition = new Vector2(277.5f, 108.449982f);
        var bfImg = butterflyGO.AddComponent<Image>();
        bfImg.sprite = popupButterflySprite;
        bfImg.preserveAspect = true;

        // Close button — outside top-right corner of board
        var closeGO = new GameObject("CloseButton");
        closeGO.transform.SetParent(boardGO.transform, false);
        var closeRect = closeGO.AddComponent<RectTransform>();
        closeRect.anchorMin = new Vector2(1f, 1f);
        closeRect.anchorMax = new Vector2(1f, 1f);
        closeRect.pivot = new Vector2(0.5f, 0.5f);
        closeRect.sizeDelta = new Vector2(55f, 55f);
        closeRect.anchoredPosition = new Vector2(494.049988f, 225.849991f);
        var closeImg = closeGO.AddComponent<Image>();
        closeImg.sprite = popupCloseSprite;
        closeImg.preserveAspect = true;
        var closeBtn = closeGO.AddComponent<Button>();
        closeBtn.targetGraphic = closeImg;
        closeBtn.onClick.AddListener(() => _submitPopup.SetActive(false));

        // Results box — tan card matching Javier's design
        var resultsBoxGO = new GameObject("ResultsBox");
        resultsBoxGO.transform.SetParent(boardGO.transform, false);
        var rbRect = resultsBoxGO.AddComponent<RectTransform>();
        rbRect.anchorMin = new Vector2(0.5f, 0.5f);
        rbRect.anchorMax = new Vector2(0.5f, 0.5f);
        rbRect.pivot = new Vector2(0.5f, 0.5f);
        rbRect.sizeDelta = new Vector2(310f, 280f);
        rbRect.anchoredPosition = new Vector2(-172.020004f, -76.809998f);
        var rbImg = resultsBoxGO.AddComponent<Image>();
        rbImg.color = new Color(0.98f, 0.93f, 0.78f, 1f);
        rbImg.enabled = false;

        // Results label — parented to ResultsBox
        var resultsLabelGO = new GameObject("ResultsLabel");
        resultsLabelGO.transform.SetParent(resultsBoxGO.transform, false);
        var rlRect = resultsLabelGO.AddComponent<RectTransform>();
        rlRect.anchorMin = new Vector2(0.5f, 0.5f);
        rlRect.anchorMax = new Vector2(0.5f, 0.5f);
        rlRect.pivot = new Vector2(0.5f, 0.5f);
        rlRect.sizeDelta = new Vector2(280f, 50f);
        rlRect.anchoredPosition = new Vector2(0f, 100f);
        var rlTmp = resultsLabelGO.AddComponent<TextMeshProUGUI>();
        rlTmp.text = "Results";
        rlTmp.fontSize = 32;
        rlTmp.fontStyle = FontStyles.Bold;
        rlTmp.color = new Color(0.25f, 0.12f, 0.05f, 1f);
        rlTmp.alignment = TextAlignmentOptions.Center;

        // Result text — parented to ResultsBox, stored for runtime update
        var resultGO = new GameObject("ResultText");
        resultGO.transform.SetParent(resultsBoxGO.transform, false);
        var rtRect = resultGO.AddComponent<RectTransform>();
        rtRect.anchorMin = new Vector2(0.5f, 0.5f);
        rtRect.anchorMax = new Vector2(0.5f, 0.5f);
        rtRect.pivot = new Vector2(0.5f, 0.5f);
        rtRect.sizeDelta = new Vector2(260f, 70f);
        rtRect.anchoredPosition = new Vector2(0f, 30f);
        _resultText = resultGO.AddComponent<TextMeshProUGUI>();
        _resultText.text = "";
        _resultText.fontSize = 25;
        _resultText.color = new Color(0.25f, 0.12f, 0.05f, 1f);
        _resultText.alignment = TextAlignmentOptions.Center;

        // Score text — parented to ResultsBox, stored for runtime update
        var scoreGO = new GameObject("ScoreText");
        scoreGO.transform.SetParent(resultsBoxGO.transform, false);
        var stRect = scoreGO.AddComponent<RectTransform>();
        stRect.anchorMin = new Vector2(0.5f, 0.5f);
        stRect.anchorMax = new Vector2(0.5f, 0.5f);
        stRect.pivot = new Vector2(0.5f, 0.5f);
        stRect.sizeDelta = new Vector2(260f, 90f);
        stRect.anchoredPosition = new Vector2(0f, -44.9f);
        _scoreText = scoreGO.AddComponent<TextMeshProUGUI>();
        _scoreText.text = "";
        _scoreText.fontSize = 28;
        _scoreText.fontStyle = FontStyles.Bold;
        _scoreText.color = new Color(0.25f, 0.12f, 0.05f, 1f);
        _scoreText.alignment = TextAlignmentOptions.Center;

        // Three buttons at bottom using Javier sprites
        CreatePopupButton(boardGO.transform, "BestCorridorBtn", popupBestCorridorSprite,
            new Vector2(-252.5f, -251.6f), new Vector2(232.5f, 62.2f), OnShowBestCorridorClicked);

        CreatePopupButton(boardGO.transform, "PlayAgainBtn", popupPlayAgainSprite,
            new Vector2(5f, -249f), new Vector2(236.1f, 102.2f), OnPlayAgainClicked);

        CreatePopupButton(boardGO.transform, "HallOfFameBtn", popupHallOfFameSprite,
            new Vector2(254.6f, -247.7f), new Vector2(232.5f, 62.2f), OnHallOfFameClicked);

        _submitPopup.SetActive(false);
    }

    private void CreatePopupButton(Transform parent, string name, Sprite sprite,
        Vector2 anchoredPos, Vector2 size, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rect = go.AddComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = size;
        rect.anchoredPosition = anchoredPos;
        var img = go.AddComponent<Image>();
        img.sprite = sprite;
        img.preserveAspect = true;
        img.type = Image.Type.Simple;
        img.SetNativeSize();
        rect.sizeDelta = size;
        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(onClick);
    }

    private void OnPlayAgainClicked()
    {
        if (_submitPopup != null) _submitPopup.SetActive(false);
        ReloadCurrent();
    }

    private void OnShowBestCorridorClicked()
    {
        if (_submitPopup != null) _submitPopup.SetActive(false);
        if (_currentDef == null || tilesManager == null) return;

        // Restore all terrain first, so purchased-blue tiles don't multiply the highlight tints.
        PaintTiles(_currentDef);

        int correct = 0, wrong = 0, missed = 0;
        foreach (var kv in tilesManager.tiles)
        {
            var tile = kv.Value;
            Debug.Log($"[BestCorridor tile] pos=({tile.LocalPlace.x},{tile.LocalPlace.y}) Purchased={tile.Purchased}");
            int idx = tile.LocalPlace.y * _currentDef.width + tile.LocalPlace.x;
            bool isOptimal = _currentDef.optimalData != null
                             && idx >= 0 && idx < _currentDef.optimalData.Count
                             && _currentDef.optimalData[idx] == 1;
            bool isSelected = tile.Purchased;

            if (isOptimal || isSelected)
            {
                tile.TilemapMember.SetTileFlags(tile.LocalPlace, TileFlags.None);

                if (isOptimal && isSelected)
                {
                    tile.TilemapMember.SetColor(tile.LocalPlace, new Color(0.6f, 0f, 1f, 1f));
                    Debug.Log($"[Purple] tile at LocalPlace=({tile.LocalPlace.x},{tile.LocalPlace.y}) Purchased={tile.Purchased} isOptimal={isOptimal}");
                    correct++;
                }
                else if (isOptimal && !isSelected)
                {
                    if (goldTile != null) tile.TilemapMember.SetTile(tile.LocalPlace, goldTile);
                    missed++;
                }
                else
                {
                    tile.TilemapMember.SetColor(tile.LocalPlace, new Color(1f, 0f, 0.15f, 1f));
                    wrong++;
                }
            }
            else
            {
                tile.TilemapMember.SetTileFlags(tile.LocalPlace, TileFlags.None);
                tile.TilemapMember.SetColor(tile.LocalPlace, Color.white);
            }
        }
        Debug.Log($"[BestCorridor] Correct: {correct}, Wrong: {wrong}, Missed: {missed}");
    }

    private void OnHallOfFameClicked()
    {
        if (_submitPopup != null) _submitPopup.SetActive(false);
        Debug.Log("Hall of Fame clicked — not yet implemented.");
    }

    private void OnResultsClicked()
    {
        if (_submitPopup != null) _submitPopup.SetActive(false);
        Debug.Log("Results clicked — not yet implemented.");
    }

    public void ShowBudgetWarning()
    {
        if (budgetWarningText == null) return;
        budgetWarningText.text = "Not enough patches remaining!";
        budgetWarningText.gameObject.SetActive(true);
        if (_budgetWarningCoroutine != null) StopCoroutine(_budgetWarningCoroutine);
        _budgetWarningCoroutine = StartCoroutine(HideBudgetWarning());
    }

    private IEnumerator HideBudgetWarning()
    {
        yield return new WaitForSeconds(2f);
        if (budgetWarningText != null)
            budgetWarningText.gameObject.SetActive(false);
    }
}

[System.Serializable]
public class TileTypeEntry
{
    public string typeName;
    public TileBase tile;
}

// Per grid-size transform for the Grid root. Matched by loaded width x height
// (NOT level number). The camera is fixed; each size is hand-placed in the Inspector.
[System.Serializable]
public class GridSizePreset
{
    public int width;
    public int height;
    public Vector3 gridScale;
    public Vector3 gridPosition;
}