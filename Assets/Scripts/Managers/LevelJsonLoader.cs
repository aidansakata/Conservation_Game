using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

public static class LevelJsonLoader
{
    // ---- bundled-level transport -------------------------------------------------
    // itch.io caps a zip at 1000 files, and the loose catalog was 1976. The 1975
    // landscapes now ship as nine per-level bundles, each entry holding the original
    // file's JSON as an escaped string. Callers still receive that exact string, so
    // the bundle is invisible above this class.
    [System.Serializable] private class BundleEntry { public string id; public string json; }
    [System.Serializable] private class LevelBundle { public List<BundleEntry> entries; }

    // level number -> (landscape id -> that landscape's original JSON). A level's
    // bundle is downloaded once per session; every later id from the same level is
    // answered from here with no network call at all.
    private static readonly Dictionary<int, Dictionary<string, string>> _bundles =
        new Dictionary<int, Dictionary<string, string>>();

    // Guards against two coroutines requesting the same not-yet-cached level and
    // both starting a download.
    private static readonly HashSet<int> _bundlesInFlight = new HashSet<int>();

    // Entry: returns a coroutine for WebGL/Android, or immediate string for file platforms.
    public static IEnumerator LoadLevelJson(int levelNumber, System.Action<string> onLoaded, System.Action<string> onError)
    {
        string fileName = $"level-{levelNumber}.json";

#if UNITY_WEBGL && !UNITY_EDITOR
    // Served statically by Next.js under /levels/
    string root = Application.absoluteURL;
    if (string.IsNullOrEmpty(root)) root = "/";
    if (!root.EndsWith("/")) root += "/";
    string url = root + "levels/" + fileName;

        using (var req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) onError?.Invoke(req.error);
            else onLoaded?.Invoke(req.downloadHandler.text);
        }
#else
        string path = Path.Combine(Application.streamingAssetsPath, "Levels", fileName);

#if UNITY_ANDROID && !UNITY_EDITOR
        using (var req = UnityWebRequest.Get(path))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) onError?.Invoke(req.error);
            else onLoaded?.Invoke(req.downloadHandler.text);
        }
#else
        try
        {
            string json = File.ReadAllText(path);
            onLoaded?.Invoke(json);
        }
        catch (System.Exception ex)
        {
            onError?.Invoke(ex.Message);
        }
        yield break;
#endif
#endif
    }

    public static IEnumerator LoadLevelJsonById(string levelId, System.Action<string> onSuccess, System.Action<string> onError)
    {
        string fileName = levelId + ".json";

#if UNITY_WEBGL && !UNITY_EDITOR
        string root = Application.absoluteURL;
        if (string.IsNullOrEmpty(root)) root = "/";
        if (!root.EndsWith("/")) root += "/";
        string url = root + "levels/" + fileName;

        using (var req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) onError?.Invoke(req.error);
            else onSuccess?.Invoke(req.downloadHandler.text);
        }
#else
        string path = Path.Combine(Application.streamingAssetsPath, "Levels", fileName);
        try
        {
            string json = File.ReadAllText(path);
            onSuccess?.Invoke(json);
        }
        catch (System.Exception ex)
        {
            onError?.Invoke(ex.Message);
        }
        yield break;
#endif
    }

    // Resolves the directory that level JSON is fetched from, and is the only difference
    // between the API path and the bundled path. Both return a root that the callers below
    // suffix with "/<id>.json" or "/catalog.json", so the final URL shape is identical.
    //
    //   API      -> http://127.0.0.1:4000/levels
    //   bundled  -> <streamingAssetsPath>/Levels
    //
    // The bundled folder is "Levels" with a capital L, matching Assets/StreamingAssets/Levels
    // on disk character for character. Windows does not care; the server hosting the build does.
    private static string ResolveLevelsRoot(string baseApiUrl)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // A hosted build cannot reach the owner's localhost API, so this path is unconditional.
        // streamingAssetsPath is a URL here, not a filesystem path -- it must be fetched, not read.
        return Application.streamingAssetsPath + "/Levels";
#else
        var cfg = Resources.Load<ApiConfig>("ApiConfig");
        if (cfg != null && cfg.useBundledLevels)
        {
            // Editor/standalone: streamingAssetsPath IS a filesystem path, so give
            // UnityWebRequest an explicit file:// scheme rather than a bare drive letter.
            string p = Application.streamingAssetsPath + "/Levels";
            return p.Contains("://") ? p : "file://" + p;
        }
        // Preserves the original guard: an empty baseApiUrl still reports "Empty baseApiUrl".
        if (string.IsNullOrEmpty(baseApiUrl)) return null;
        return baseApiUrl.TrimEnd('/') + "/levels";
#endif
    }

    // True when levels come from inside the build rather than the API. Same two
    // conditions ResolveLevelsRoot branches on, kept next to it deliberately.
    private static bool UseBundles()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        return true;
#else
        var cfg = Resources.Load<ApiConfig>("ApiConfig");
        return cfg != null && cfg.useBundledLevels;
#endif
    }

    // "level-3_landscape_47" -> 3.
    private static bool TryParseLevelNumber(string levelId, out int levelNumber)
    {
        levelNumber = 0;
        if (string.IsNullOrEmpty(levelId) || !levelId.StartsWith("level-")) return false;
        int us = levelId.IndexOf('_');
        if (us < 0) return false;
        return int.TryParse(levelId.Substring(6, us - 6), out levelNumber);
    }

    // Bundled path: fetch level-<n>.bundle.json once, cache its entries, then serve
    // this and every later id from that level out of memory.
    private static IEnumerator LoadFromBundle(string root, string levelId, System.Action<string> onSuccess, System.Action<string> onError)
    {
        if (!TryParseLevelNumber(levelId, out int levelNumber))
        {
            onError?.Invoke("Cannot read a level number from id '" + levelId + "' (expected level-<n>_landscape_<m>)");
            yield break;
        }

        // Another coroutine is already downloading this bundle -- wait for it
        // instead of issuing a second request.
        while (_bundlesInFlight.Contains(levelNumber) && !_bundles.ContainsKey(levelNumber))
            yield return null;

        Dictionary<string, string> entries;
        if (!_bundles.TryGetValue(levelNumber, out entries))
        {
            string bundleUrl = root + "/level-" + levelNumber + ".bundle.json";
            _bundlesInFlight.Add(levelNumber);

            using (var req = UnityWebRequest.Get(bundleUrl))
            {
                yield return req.SendWebRequest();

                if (req.result != UnityWebRequest.Result.Success)
                {
                    _bundlesInFlight.Remove(levelNumber);
                    onError?.Invoke(req.error + " (" + bundleUrl + ")");
                    yield break;
                }

                LevelBundle bundle = null;
                string parseError = null;
                try { bundle = JsonUtility.FromJson<LevelBundle>(req.downloadHandler.text); }
                catch (System.Exception ex) { parseError = ex.Message; }

                if (bundle == null || bundle.entries == null)
                {
                    _bundlesInFlight.Remove(levelNumber);
                    onError?.Invoke("Malformed level bundle (" + bundleUrl + ")"
                                    + (parseError != null ? ": " + parseError : ""));
                    yield break;
                }

                entries = new Dictionary<string, string>(bundle.entries.Count);
                foreach (var e in bundle.entries)
                    if (e != null && !string.IsNullOrEmpty(e.id)) entries[e.id] = e.json;

                _bundles[levelNumber] = entries;
                _bundlesInFlight.Remove(levelNumber);
            }
        }

        string json;
        if (entries.TryGetValue(levelId, out json)) onSuccess?.Invoke(json);
        else onError?.Invoke("Id '" + levelId + "' is not in level-" + levelNumber
                             + ".bundle.json (" + entries.Count + " entries)");
    }

    // Overload for Editor and/or Standalone: accepts a base API URL and level id.
    public static IEnumerator LoadLevelJsonById(string baseApiUrl, string levelId, System.Action<string> onSuccess, System.Action<string> onError)
    {
        if (string.IsNullOrEmpty(levelId)) { onError?.Invoke("Empty levelId"); yield break; }

        string root = ResolveLevelsRoot(baseApiUrl);
        if (string.IsNullOrEmpty(root)) { onError?.Invoke("Empty baseApiUrl"); yield break; }

        if (UseBundles())
        {
            yield return LoadFromBundle(root, levelId, onSuccess, onError);
            yield break;
        }

        string url = root + "/" + levelId + ".json";

        using (var req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) onError?.Invoke(req.error + " (" + url + ")");
            else onSuccess?.Invoke(req.downloadHandler.text);
        }
    }

    // Overload mirroring LoadLevelJsonById(baseApiUrl, ...): fetches the catalog
    // from {root}/catalog.json. Used by CatalogService.
    public static IEnumerator LoadCatalog(string baseApiUrl, System.Action<string> onSuccess, System.Action<string> onError)
    {
        string root = ResolveLevelsRoot(baseApiUrl);
        if (string.IsNullOrEmpty(root)) { onError?.Invoke("Empty baseApiUrl"); yield break; }

        string url = root + "/catalog.json";

        using (var req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) onError?.Invoke(req.error + " (" + url + ")");
            else onSuccess?.Invoke(req.downloadHandler.text);
        }
    }

    public static IEnumerator LoadCatalog(System.Action<string> onSuccess, System.Action<string> onError)
    {
        string fileName = "catalog.json";
#if UNITY_WEBGL && !UNITY_EDITOR
        string root = Application.absoluteURL;
        if (string.IsNullOrEmpty(root)) root = "/";
        if (!root.EndsWith("/")) root += "/";
        string url = root + "levels/" + fileName;

        using (var req = UnityWebRequest.Get(url))
        {
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success) onError?.Invoke(req.error);
            else onSuccess?.Invoke(req.downloadHandler.text);
        }
#else
        string path = Path.Combine(Application.streamingAssetsPath, "Levels", fileName);
        try
        {
            string json = File.ReadAllText(path);
            onSuccess?.Invoke(json);
        }
        catch (System.Exception ex)
        {
            onError?.Invoke(ex.Message);
        }
        yield break;
#endif
    }
}
