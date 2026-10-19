using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.UI;
using UnityEngine.EventSystems;

public class TileFunctions : MonoBehaviour
{
    public Tilemap Tilemap;

    [Header("Global UI References")]
    [SerializeField] private Text scoreText;
    [SerializeField] private Text budgetText;

    [Header("Global Buttons")]
    [SerializeField] private Button resetButton;
    [SerializeField] private Button submitButton;
    [SerializeField] private Button hintButton;

    void Start()
    {
        if (resetButton != null) resetButton.onClick.AddListener(ResetClick);

        if (submitButton != null)
        {
            submitButton.onClick.AddListener(() => {
                if (GridManager.instance != null)
                    GridManager.instance.OnSubmitClicked();
            });
        }

        if (hintButton != null)
        {
            hintButton.onClick.AddListener(() => {
                if (GridManager.instance != null)
                    GridManager.instance.OnHintClicked();
            });
        }

        if (Tilemap == null)
        {
            var gt = GameTiles.instance ?? FindObjectOfType<GameTiles>();
            if (gt != null && gt.Tilemap != null)
            {
                Tilemap = gt.Tilemap;
            }
            else
            {
                var tm = FindObjectOfType<Tilemap>();
                if (tm != null) Tilemap = tm;
            }
        }
    }

    void Update()
    {
        if (GameTiles.instance == null) return;

        // GridManager owns what the sidebar shows (0 after a submit that did not connect).
        int shown = GridManager.instance != null ? GridManager.instance.DisplayedScore : GameTiles.instance.score;
        if (scoreText != null) scoreText.text = shown.ToString();
        if (budgetText != null) budgetText.text = GameTiles.instance.budget.ToString();

        if (Tilemap == null) return;

        if (Input.GetMouseButtonDown(0) && !EventSystem.current.IsPointerOverGameObject())
        {
            HandleTileClick();
        }
    }

    private void HandleTileClick()
    {
        Vector3 mouseWorldPos = Camera.main.ScreenToWorldPoint(Input.mousePosition);
        Vector3Int cellPos = Tilemap.WorldToCell(mouseWorldPos);
        cellPos.z = 0;

        if (GameTiles.instance.tiles != null && GameTiles.instance.tiles.TryGetValue(cellPos, out WorldTile tile))
        {
            TogglePurchase(tile);
        }
    }

    private void TogglePurchase(WorldTile tile)
    {
        if (tile.Locked) return;

        // CASE 1: BUY
        if (!tile.Purchased)
        {
            if (tile.Cost <= GameTiles.instance.budget)
            {
                tile.Purchased = true;

                // Math: the score is the plain sum of utilities over purchased cells (no adjacency
                // bonus), so it is in the same units as the level's optUtil.
                int tileValue = tile.ecoVal + tile.ecoVal2 + tile.ecoVal3;

                GameTiles.instance.score += tileValue;
                tile.lastTotal = tileValue;

                GameTiles.instance.budget -= tile.Cost;

                GameTiles.instance.boughtTiles[tile.LocalPlace] = tile;

                Debug.Log($"Bought {tile.LocalPlace}. Score +{tileValue}. Budget remaining: {GameTiles.instance.budget}");

                // Visuals: keep the terrain and mark the cell as purchased.
                if (GridManager.instance != null)
                {
                    GridManager.instance.OnCorridorChanged();
                    GridManager.instance.SetPurchasedVisual(tile, true);
                }
            }
            else
            {
                Debug.Log("Not enough budget to purchase tile!");
                var gm = FindObjectOfType<GridManager>();
                if (gm != null) gm.ShowBudgetWarning();
            }
        }
        // CASE 2: SELL
        else
        {
            tile.Purchased = false;

            // Math
            GameTiles.instance.score -= tile.lastTotal;
            GameTiles.instance.budget += tile.Cost;

            GameTiles.instance.boughtTiles.Remove(tile.LocalPlace);

            Debug.Log($"Sold {tile.LocalPlace}. Score -{tile.lastTotal}. Budget restored.");

            // Visuals: restore the original terrain tile, unmarked.
            if (GridManager.instance != null)
            {
                GridManager.instance.OnCorridorChanged();
                GridManager.instance.SetPurchasedVisual(tile, false);
            }
        }
    }

    private void ResetClick()
    {
        var gm = GameObject.FindObjectOfType<GridManager>();
        if (gm != null) gm.ResetCurrentLevel();
    }

    private List<Vector3Int> GetNeighborPositions(Vector3Int center)
    {
        bool evenRow = center.y % 2 == 0;
        if (evenRow)
        {
            return new List<Vector3Int>
            {
                new Vector3Int(center.x + 1, center.y - 1, 0),
                new Vector3Int(center.x + 1, center.y + 0, 0),
                new Vector3Int(center.x + 0, center.y + 1, 0),
                new Vector3Int(center.x - 1, center.y + 0, 0),
                new Vector3Int(center.x - 1, center.y - 1, 0),
                new Vector3Int(center.x + 0, center.y - 1, 0),
            };
        }
        else
        {
            return new List<Vector3Int>
            {
                new Vector3Int(center.x + 1, center.y + 0, 0),
                new Vector3Int(center.x + 1, center.y + 1, 0),
                new Vector3Int(center.x + 0, center.y + 1, 0),
                new Vector3Int(center.x - 1, center.y + 1, 0),
                new Vector3Int(center.x - 1, center.y + 0, 0),
                new Vector3Int(center.x + 0, center.y - 1, 0),
            };
        }
    }
}