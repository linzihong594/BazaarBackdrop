using UnityEngine;
using UnityEngine.UI;

namespace BazaarBackdrop;

internal sealed class WorkshopArt : MaskableGraphic
{
    internal bool Play;
    internal static readonly Color Gold = new(1f, .81f, .46f);

    internal static RectTransform Rect(Transform parent, string name, float w = 0, float h = 0,
        float x = 0, float y = 0)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        rect.sizeDelta = new Vector2(w, h);
        rect.anchoredPosition = new Vector2(x, y);
        return rect;
    }

    private bool frame;

    internal static WorkshopArt Add(Transform parent, bool border = false)
    {
        var rect = Rect(parent, border ? "BBD_GiltFrame" : "BBD_GildedNib");
        rect.anchorMin = border ? Vector2.zero : new Vector2(.2f, .2f);
        rect.anchorMax = Vector2.one - rect.anchorMin;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        var art = rect.gameObject.AddComponent<WorkshopArt>();
        art.raycastTarget = false;
        art.frame = border;
        return art;
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        var rect = rectTransform.rect;
        Color32 gold = new(217,149,48,255), light = new(255,233,168,255), rim = new(95,51,21,255), gem = new(64,213,222,255);
        void Quad(Color32 tint, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            int n = vh.currentVertCount;
            foreach (var point in new[] { a, b, c, d }) vh.AddVert(point + rect.center, tint, Vector2.zero);
            vh.AddTriangle(n, n + 1, n + 2);
            vh.AddTriangle(n, n + 2, n + 3);
        }
        if (Play)
        {
            Quad(new Color32(255,233,168,155), new(-9,13), new(13,0), new(-9,-13), new(-9,-13));
            return;
        }
        if (!frame)
        {
            float k = Mathf.Min(rect.width, rect.height) / 40f;
            Vector2 P(float x, float y) => new((x - y) * k * 0.707f, (x + y) * k * 0.707f);
            Quad(gold, P(-21,0), P(-6,10), P(5,6), P(5,-6));
            Quad(light, P(-21,0), P(-6,-10), P(5,-6), P(-5,-1));
            Quad(rim, P(-21,0), P(-5,1), P(-4,0), P(-5,-1));
            Quad(rim, P(-8,0), P(-5,3), P(-2,0), P(-5,-3));
            Quad(gold, P(7,6), P(19,4), P(19,-4), P(7,-6));
            Quad(light, P(5,8), P(8,8), P(8,-8), P(5,-8));
            Quad(light, P(-6,16), P(0,18), P(6,16), P(0,14));
            Quad(light, P(0,10), P(-2,16), P(0,22), P(2,16));
            return;
        }
        foreach (int sx in new[] { -1, 1 })
        foreach (int sy in new[] { -1, 1 })
        {
            float x = rect.width / 2f, y = rect.height / 2f;
            Vector2 C(float a, float b) => new(sx * (x - a), sy * (y - b));
            foreach (int i in new[] { 0, 2, 6 })
            {
                var color = i == 0 ? rim : i == 2 ? light : gold;
                float w = i == 0 ? 3f : 1f;
                Quad(color, C(16,i), C(x,i), C(x,i+w), C(16,i+w));
                Quad(color, C(i,16), C(i,y), C(i+w,y), C(i+w,16));
            }
            Quad(gold, C(-3,14), C(14,-3), C(63,3), C(14,8));
            Quad(gold, C(14,-3), C(-3,14), C(3,63), C(8,14));
            Quad(light, C(1,10), C(10,1), C(19,10), C(10,19));
            Quad(rim, C(3,10), C(10,3), C(17,10), C(10,17));
            Quad(gem, C(5,10), C(10,5), C(15,10), C(10,15));
        }
    }
}

internal static class UiSprites
{
    private static readonly AssetLifetime Assets = new();
    private static Sprite? _rect, _border, _circle, _ring, _gradient;

    private static Sprite? _panel, _panelBorder, _shadow, _sheen, _gleam, _divider;

    internal static Sprite RoundedRect => _rect ??= Shape(64, 10, 14);
    internal static Sprite RoundedBorder => _border ??= Shape(64, 10, 14, 1.0f);
    internal static Sprite Circle => _circle ??= Shape(64, 32, 0);
    internal static Sprite CircleRing => _ring ??= Shape(64, 32, 0, 3);
    internal static Sprite PanelRect => _panel ??= Shape(64, 16, 20);
    internal static Sprite PanelBorder => _panelBorder ??= Shape(64, 16, 20, 1.0f);
    internal static Sprite DividerLine => _divider ??= Create(64, 4, new Vector4(4, 0, 4, 0), (x, _) =>
    {
        float edge = Mathf.Clamp01(Mathf.Min(x + .5f, 63.5f - x) / 2f);
        return new Color(1, 1, 1, edge);
    });
    internal static Sprite SoftShadow => _shadow ??= Create(64, 64, new Vector4(24, 24, 24, 24), (x, y) =>
    {
        float depth = Depth(x, y, 64, 24);
        return new Color(1, 1, 1, Mathf.SmoothStep(0, 1, (depth - .5f) / 23f));
    });
    internal static Sprite TopSheen => _sheen ??= Create(4, 64, Vector4.zero, (_, y) =>
        new Color(1, 1, 1, Mathf.SmoothStep(0, 1, y / 63f)));
    internal static Sprite CenterGleam => _gleam ??= Create(128, 4, Vector4.zero, (x, _) =>
        new Color(1, 1, 1, Mathf.SmoothStep(0, 1, Mathf.Min(x, 127 - x) / 63f)));
    internal static Sprite BottomGradient => _gradient ??= Create(4, 64, Vector4.zero, (_, y) =>
    {
        float t = y / 63f;
        float a = t < .4f ? Mathf.Lerp(.90f, .38f, t / .4f) : Mathf.Lerp(.38f, 0, (t - .4f) / .6f);
        return new Color32(7, 9, 14, (byte)Mathf.RoundToInt(255 * a));
    });

    // Signed distance from the outer edge, positive inside the rounded rectangle.
    private static float Depth(int x, int y, int size, float radius)
    {
        float Offset(int i) => Mathf.Abs(i + .5f - size / 2f) - (size / 2f - radius);
        float dx = Offset(x), dy = Offset(y);
        return radius - new Vector2(Mathf.Max(0, dx), Mathf.Max(0, dy)).magnitude
            - Mathf.Min(0, Mathf.Max(dx, dy));
    }

    private static Sprite Shape(int size, float radius, float slice, float outline = 0) =>
        Create(size, size, new Vector4(slice, slice, slice, slice), (x, y) =>
        {
            float depth = Depth(x, y, size, radius);
            float alpha = Mathf.Clamp01(depth + .5f);
            if (outline > 0) alpha *= Mathf.Clamp01(outline + .5f - depth);
            return new Color(1, 1, 1, alpha);
        });

    private static Sprite Create(int w, int h, Vector4 border, System.Func<int, int, Color> pixel)
    {
        var texture = Assets.Track(new Texture2D(w, h, TextureFormat.RGBA32, false));
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.filterMode = FilterMode.Bilinear;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) texture.SetPixel(x, y, pixel(x, y));
        texture.Apply(false, true);
        return Assets.Track(Sprite.Create(texture, new Rect(0, 0, w, h), new Vector2(.5f, .5f),
            100, 0, SpriteMeshType.FullRect, border));
    }

    internal static void Dispose()
    {
        Assets.ReleaseAll();
        _panel = _panelBorder = _shadow = _sheen = _gleam = _divider = null;
        _rect = _border = _circle = _ring = _gradient = null;
    }
}
