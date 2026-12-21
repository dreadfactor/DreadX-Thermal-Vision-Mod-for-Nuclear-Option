using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ThermalCamera;

internal sealed class MfdFeed
{
    private static readonly FieldInfo TargetDisplay = AccessTools.Field(typeof(TacScreen), "targetCamDisplay");
    private static readonly FieldInfo LandingDisplay = AccessTools.Field(typeof(TacScreen), "landingCamDisplay");
    private static readonly FieldInfo StockScreen = AccessTools.Field(typeof(Cockpit), "tacScreen");
    private GameObject overlay, landing, floating;
    private RawImage image;
    private AspectRatioFitter fit;
    private MfdMarks marks;
    private CanvasGroup stockGroup;
    private bool addedGroup;
    private float stockAlpha;

    internal bool Visible => overlay && (!landing || !landing.activeInHierarchy);

    internal bool Active => overlay;
    internal Vector2 Size => image ? ((RectTransform)overlay.transform).rect.size : Vector2.zero;

    internal bool Attach(Aircraft aircraft, int number, out int available)
    {
        Close();
        available = 0;
        if (!aircraft) return false;
        if (!aircraft.cockpit) return number == 1 && FloatPanel();
        var cockpit = aircraft.cockpit;
        var cockpitUi = cockpit.GetComponentInChildren<Cockpit>(true);
        if (!cockpitUi)
            cockpitUi = aircraft.GetComponentInChildren<Cockpit>(true);
        var stock = cockpitUi ? StockScreen?.GetValue(cockpitUi) as TacScreen : null;
        TacScreen screen = null;
        RectTransform target = null;
        var count = 0;
        var displays = new HashSet<RectTransform>();

        void Include(TacScreen candidate)
        {
            if (!candidate || TargetDisplay?.GetValue(candidate) is not GameObject display || !display ||
                display.transform is not RectTransform panel || !panel.parent || !displays.Add(panel))
                return;
            if (++count != number)
                return;
            screen = candidate;
            target = panel;
        }

        Include(stock);
        foreach (var candidate in cockpit.GetComponentsInChildren<TacScreen>(true))
            Include(candidate);
        foreach (var candidate in aircraft.GetComponentsInChildren<TacScreen>(true))
            Include(candidate);
        available = count;
        if (!screen)
        {
            foreach (var candidate in Object.FindObjectsByType<TacScreen>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (AccessTools.Field(typeof(TacScreen), "aircraft")?.GetValue(candidate) as Aircraft == aircraft)
                    Include(candidate);
            available = count;
            if (!screen) return count == 0 && number == 1 && FloatPanel();
        }

        stockGroup = target.GetComponent<CanvasGroup>();
        addedGroup = !stockGroup;
        if (addedGroup)
            stockGroup = target.gameObject.AddComponent<CanvasGroup>();
        stockAlpha = stockGroup.alpha;
        stockGroup.alpha = 0f;

        overlay = new GameObject("Thermal Target MFD", typeof(RectTransform), typeof(Image));
        var panel = (RectTransform)overlay.transform;
        panel.SetParent(target.parent, false);
        panel.SetAsLastSibling();
        panel.anchorMin = target.anchorMin;
        panel.anchorMax = target.anchorMax;
        panel.pivot = target.pivot;
        panel.offsetMin = target.offsetMin;
        panel.offsetMax = target.offsetMax;
        panel.localRotation = target.localRotation;
        panel.localScale = target.localScale;
        var background = overlay.GetComponent<Image>();
        background.color = Color.black;
        background.raycastTarget = false;

        landing = LandingDisplay?.GetValue(screen) as GameObject;
        return CreateFeed(panel);
    }

    private bool FloatPanel()
    {
        floating = new GameObject("Thermal MFD Canvas", typeof(RectTransform), typeof(Canvas));
        var canvas = floating.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 100;
        overlay = new GameObject("Thermal MFD", typeof(RectTransform), typeof(Image));
        var panel = (RectTransform)overlay.transform;
        panel.SetParent(floating.transform, false);
        panel.anchorMin = new Vector2(.71f,.04f);
        panel.anchorMax = new Vector2(.98f,.31f);
        panel.offsetMin = panel.offsetMax = Vector2.zero;
        var background = overlay.GetComponent<Image>();
        background.color = Color.black;
        background.raycastTarget = false;
        return CreateFeed(panel);
    }

    private bool CreateFeed(RectTransform panel)
    {
        var picture = new GameObject("Feed", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
        picture.transform.SetParent(panel, false);
        image = picture.GetComponent<RawImage>();
        image.raycastTarget = false;
        fit = picture.GetComponent<AspectRatioFitter>();
        fit.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        marks = AddLayer(picture.transform, "Thermal HUD");
        return true;
    }

    private static MfdMarks AddLayer(Transform parent, string name)
    {
        var layer = new GameObject(name, typeof(RectTransform), typeof(MfdMarks));
        var rect = (RectTransform)layer.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        var graphic = layer.GetComponent<MfdMarks>();
        graphic.raycastTarget = false;
        return graphic;
    }

    internal void Update(RenderTexture feed, Hud hud, System.Action<MfdMarks> draw, bool refresh, float aspect)
    {
        if (!overlay)
            return;
        var show = Visible;
        if (overlay.activeSelf != show)
            overlay.SetActive(show);
        if (!show || !feed)
            return;
        if (image.texture != feed)
            image.texture = feed;
        if (!Mathf.Approximately(fit.aspectRatio, aspect)) fit.aspectRatio = aspect;
        if (refresh)
            marks.Refresh(hud.PanelFont, draw);
    }

    internal void Close()
    {
        if (overlay)
        {
            overlay.SetActive(false);
            Object.Destroy(overlay);
        }
        if (stockGroup)
        {
            stockGroup.alpha = stockAlpha;
            if (addedGroup)
                Object.Destroy(stockGroup);
        }
        if (floating) Object.Destroy(floating);
        floating = null;
        stockGroup = null;
        overlay = landing = null;
        image = null;
        fit = null;
        marks = null;
    }
}

internal sealed class MfdMarks : MaskableGraphic
{
    private SpleenFont font;
    private System.Action<MfdMarks> draw;
    private VertexHelper vertices;
    private Rect frame;
    public override Texture mainTexture => font?.Texture ?? base.mainTexture;

    internal void Refresh(SpleenFont atlas, System.Action<MfdMarks> render)
    {
        if (font != atlas)
        {
            font = atlas;
            SetMaterialDirty();
        }
        draw = render;
        SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        frame = rectTransform.rect;
        vertices = mesh;
        if (font != null)
            draw?.Invoke(this);
        vertices = null;
    }

    internal void Glyph(Rect rect, Rect uv) => Add(rect, Color.white, Matrix4x4.identity, uv);

    internal void Symbol(Rect rect, Rect uv, Color color, Matrix4x4 transform) => Add(rect, color, transform, uv);

    internal void Quad(Rect rect, Color color, Matrix4x4 transform)
    {
        if (rect.width > 0f && rect.height > 0f)
            Add(rect, color, transform, new Rect(font.WhiteUv, Vector2.zero));
    }

    private void Add(Rect rect, Color32 color, Matrix4x4 transform, Rect uv)
    {
        var index = vertices.currentVertCount;
        Vertex(rect.xMin, rect.yMin, uv.xMin, uv.yMax);
        Vertex(rect.xMax, rect.yMin, uv.xMax, uv.yMax);
        Vertex(rect.xMax, rect.yMax, uv.xMax, uv.yMin);
        Vertex(rect.xMin, rect.yMax, uv.xMin, uv.yMin);
        vertices.AddTriangle(index, index + 1, index + 2);
        vertices.AddTriangle(index, index + 2, index + 3);

        void Vertex(float x, float y, float u, float v)
        {
            var point = transform.MultiplyPoint3x4(new Vector3(x, y));
            vertices.AddVert(new Vector3(frame.xMin + point.x * frame.width / Hud.PanelSize.x,
                frame.yMax - point.y * frame.height / Hud.PanelSize.y), color, new Vector2(u, v));
        }
    }
}
