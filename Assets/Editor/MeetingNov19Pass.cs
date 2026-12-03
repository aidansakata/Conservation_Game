// MeetingNov19Pass.cs -- editor-only authoring for the 11/19 meeting changes.
//
// A-5: a soft panel behind the score and patches readouts in Game-Interface, so the numbers
// read against the sign art.
// Each panel is an Image placed directly behind its value in Stage's sibling order, covering
// the value and its unit label, with stretch anchors and zero offsets like everything else
// under Stage. Colour and alpha live on the Image, so they can be tuned in the Inspector.
// Re-running the menu item re-places the panels; it never adds a second pair.

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

public static class MeetingNov19Pass
{
    const string SCENE = "Assets/Scenes/Game-Interface.unity";
    // The reveal legend's brown, much lighter: enough to lift cream digits off the wood grain.
    static readonly Color Panel = new Color(0.12f, 0.08f, 0.04f, 0.38f);
    const float PadX = 14f / 1920f, HalfValue = 72f / 1920f, HalfHeight = 34f / 1080f;

    [MenuItem("Tools/FixPass/A-5 Score and patches backing panels")]
    public static void Apply()
    {
        var scene = EditorSceneManager.OpenScene(SCENE);
        // The HUD's Stage is the one under the scene Canvas; MenuOverlay carries its own.
        var canvas = ReconBuild.Find("Canvas");
        var stage = canvas != null ? ReconBuild.FindDeep(canvas.transform, "Stage") : null;
        if (stage == null) { Debug.Log("[A-5] !! Canvas/Stage not found in " + SCENE); return; }

        // One horizontal span for both rows, so the two panels line up: wide enough for a
        // four-digit value centred where the value is, and for the longer unit label.
        float x0 = 1f, x1 = 0f;
        foreach (var (v, l) in new[] { ("Score Value", "Pts Label"), ("Budget Value", "Patches Label") })
        {
            var value = stage.Find(v) as RectTransform; var label = stage.Find(l) as RectTransform;
            if (value == null || label == null) continue;
            float cx = (value.anchorMin.x + value.anchorMax.x) * 0.5f;
            x0 = Mathf.Min(x0, cx - HalfValue, label.anchorMin.x - PadX);
            x1 = Mathf.Max(x1, cx + HalfValue, label.anchorMax.x + PadX);
        }

        bool ok = Back(stage, "Score Value", "Pts Label", "Score Backing", x0, x1)
                & Back(stage, "Budget Value", "Patches Label", "Budget Backing", x0, x1);
        if (!ok) return;

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[A-5] saved " + SCENE);
    }

    // A-4 / A-6: writes the ring colours and popup opacities onto GridManager.prefab, so the
    // values that ship are the ones on disk, visible in the Inspector, and not whatever an open
    // editor session happens to be holding from before the fields existed. Touches only these
    // six fields; cityLabelStyle and hintMarkStyle are read back and reported, never written.
    [MenuItem("Tools/FixPass/A-4 A-6 Write ring colours and popup opacity to GridManager prefab")]
    public static void WriteGridManagerValues()
    {
        const string PREFAB = "Assets/Prefabs/GridManager.prefab";
        var root = PrefabUtility.LoadPrefabContents(PREFAB);
        try
        {
            var gm = root.GetComponentInChildren<GridManager>(true);
            if (gm == null) { Debug.Log("[A-4] !! no GridManager in " + PREFAB); return; }
            var so = new SerializedObject(gm);
            string Styles() => $"cityLabelStyle={so.FindProperty("cityLabelStyle").enumNames[so.FindProperty("cityLabelStyle").enumValueIndex]} hintMarkStyle={so.FindProperty("hintMarkStyle").enumNames[so.FindProperty("hintMarkStyle").enumValueIndex]}";
            string before = Styles();
            so.FindProperty("revealPlayerColor").colorValue = new Color(1f, 1f, 1f, 1f);
            so.FindProperty("revealOptimalColor").colorValue = new Color(1f, 0.78f, 0.12f, 1f);
            so.FindProperty("revealOverlapColor").colorValue = new Color32(0x4D, 0xD0, 0xE1, 0xFF);
            so.FindProperty("popupScrimAlpha").floatValue = 0.3f;
            so.FindProperty("popupBoardAlpha").floatValue = 0.65f;
            so.FindProperty("popupTextBackingAlpha").floatValue = 0.6f;
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(root, PREFAB);
            so.Update();
            Debug.Log($"[A-4] wrote {PREFAB}: player #{ColorUtility.ToHtmlStringRGB(so.FindProperty("revealPlayerColor").colorValue)} optimal #{ColorUtility.ToHtmlStringRGB(so.FindProperty("revealOptimalColor").colorValue)} " +
                      $"overlap #{ColorUtility.ToHtmlStringRGB(so.FindProperty("revealOverlapColor").colorValue)} scrim {so.FindProperty("popupScrimAlpha").floatValue} board {so.FindProperty("popupBoardAlpha").floatValue} " +
                      $"text card {so.FindProperty("popupTextBackingAlpha").floatValue} | untouched: before [{before}] after [{Styles()}]");
        }
        finally { PrefabUtility.UnloadPrefabContents(root); }
    }

    static bool Back(Transform stage, string valueName, string labelName, string panelName, float x0, float x1)
    {
        var value = stage.Find(valueName) as RectTransform;
        var label = stage.Find(labelName) as RectTransform;
        if (value == null || label == null)
        {
            var kids = new System.Text.StringBuilder();
            foreach (Transform c in stage) kids.Append(c.name).Append(" | ");
            Debug.Log($"[A-5] !! '{valueName}' or '{labelName}' is not a direct child of {ReconBuild.HPath(stage)}; nothing changed. Children: {kids}");
            return false;
        }

        var t = stage.Find(panelName);
        var go = t != null ? t.gameObject : new GameObject(panelName, typeof(RectTransform));
        go.layer = value.gameObject.layer;
        var rt = (RectTransform)go.transform;
        rt.SetParent(stage, false);

        // The value's rect is taller than its sign, so the panel takes a fixed height about the
        // value's centre line instead, which keeps it inside the sign art.
        float cy = (value.anchorMin.y + value.anchorMax.y) * 0.5f;
        Vector2 min = new Vector2(x0, cy - HalfHeight);
        Vector2 max = new Vector2(x1, cy + HalfHeight);
        rt.anchorMin = min; rt.anchorMax = max;
        rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        rt.localScale = Vector3.one;

        var img = go.GetComponent<Image>() ?? go.AddComponent<Image>();
        img.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Background.psd");   // Unity's rounded panel
        img.type = Image.Type.Sliced;
        img.color = Panel;
        img.raycastTarget = false;

        // Directly behind the value: after the sign art, before the digits and the unit label.
        int first = Mathf.Min(value.GetSiblingIndex(), label.GetSiblingIndex());
        if (rt.GetSiblingIndex() < first) first--;
        rt.SetSiblingIndex(first);

        Debug.Log($"[A-5] '{panelName}' behind '{valueName}' + '{labelName}': ref px x {min.x * 1920f:0}..{max.x * 1920f:0}, y {(1f - max.y) * 1080f:0}..{(1f - min.y) * 1080f:0}, " +
                  $"colour #{ColorUtility.ToHtmlStringRGBA(img.color)}, sibling {rt.GetSiblingIndex()} (value {value.GetSiblingIndex()}, label {label.GetSiblingIndex()})");
        return true;
    }
}
#endif
