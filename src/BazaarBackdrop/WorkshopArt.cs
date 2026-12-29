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

    internal static void Icon(Transform parent, bool play = false)
    {
        var art = Rect(parent, play ? "Play" : "WorkshopArt", 40, 40).gameObject.AddComponent<WorkshopArt>();
        art.raycastTarget = false;
        art.Play = play;
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        void Face(Vector2 a, Vector2 b, Vector2 c, Color tint)
        {
            int i = vh.currentVertCount;
            vh.AddVert(a, tint, Vector2.zero);
            vh.AddVert(b, tint, Vector2.zero);
            vh.AddVert(c, tint, Vector2.zero);
            vh.AddTriangle(i, i + 1, i + 2);
        }
        if (Play)
        {
            Face(new(-9, 13), new(13, 0), new(-9, -13), Gold);
            return;
        }
        var shadow = new Color(.78f, .46f, .16f);
        var light = new Color(1, .95f, .74f);
        Face(new(-15, -14), new(-10, 5), new(-3, -1), light);
        Face(new(-14, -15), new(1, 3), new(5, -10), shadow);
        Face(new(-10, 5), new(-1, 11), new(-3, -1), Gold);
        Face(new(-3, -1), new(-1, 11), new(11, -1), light);
        Face(new(1, 3), new(11, -1), new(5, -10), Gold);
        Face(new(0, 13), new(4, 17), new(13, 0), Gold);
        Face(new(4, 17), new(17, 4), new(13, 0), shadow);
        var ink = new Color(.15f, .09f, .07f);
        Face(new(-14, -14), new(-4, -2), new(-2, -4), ink);
        Face(new(-5, -3), new(-3, 0), new(0, -3), ink);
        Face(new(-5, -3), new(0, -3), new(-3, -5), ink);
    }
}
