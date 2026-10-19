using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class LevelSelectController : MonoBehaviour
{
    [Tooltip("Optional: default numeric level if string id not provided")]
    public int defaultNumericLevel = 1;

    [Tooltip("Optional: default level id if buttons don’t pass one")]
    public string defaultLevelId = null;

    // Hide level buttons the catalog has no landscapes for. Without this, a button past the
    // catalog's last level is clamped by GridManager and silently loads the last level's board.
    IEnumerator Start()
    {
        var cfg = Resources.Load<ApiConfig>("ApiConfig");
        string baseUrl = (cfg != null && !string.IsNullOrEmpty(cfg.baseApiUrl))
            ? cfg.baseApiUrl.Trim().TrimEnd('/')
            : "http://127.0.0.1:4000";

        bool ready = false;
        yield return CatalogService.EnsureLoaded(baseUrl, () => ready = true,
            err => Debug.LogWarning($"[LevelSelect] Catalog unavailable ({err}); level buttons left as authored."));
        if (!ready) yield break;

        foreach (var b in FindObjectsOfType<Button>(true))
        {
            if (!b.name.StartsWith("Level ") || !int.TryParse(b.name.Substring(6), out int n)) continue;
            if (n > CatalogService.MaxLevel)
            {
                b.gameObject.SetActive(false);
                Debug.Log($"[LevelSelect] Hid '{b.name}': catalog holds levels {CatalogService.MinLevel}-{CatalogService.MaxLevel}.");
            }
        }
    }

    // --- USE THIS FUNCTION FOR YOUR LEVEL 1 BUTTON ---
    public void SelectLevel(int n)
    {
        // 1. Set the numeric level (Triggers the new Random Variation logic in GridManager)
        GameState.SelectedLevel = n;

        // 2. CRITICAL: Clear the String ID. 
        // This forces GridManager.Start() to skip the broken "Path A" and use "Path B".
        GameState.SelectedLevelId = null;

        // 3. Load the Game Scene
        SceneManager.LoadScene("Game-Interface");
    }

    // Keep this for legacy support (or other levels), but don't use it for Level 1
    public void OnLevelButton(string levelId)
    {
        GameState.SelectedLevelId = string.IsNullOrEmpty(levelId) ? defaultLevelId : levelId;
        SceneManager.LoadScene("Game-Interface");
    }

    public void OnLevelButtonPressed(int levelNumber)
    {
        GameState.SelectedLevel = levelNumber;
        SceneManager.LoadScene("LevelTemplate");
    }

    public void StartSelectedLevel()
    {
        GameState.SelectedLevelId = null;
        SceneManager.LoadScene("Game-Interface");
    }

    public void BackToMenu() => SceneManager.LoadScene("MainMenu");
    public void BackToLevelSelect() => SceneManager.LoadScene("LevelSelect");
}