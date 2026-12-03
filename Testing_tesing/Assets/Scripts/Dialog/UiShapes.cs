using UnityEngine;
using UnityEngine.UI;

namespace Dialog
{
    // Lines and dots for the report charts, built from plain uGUI Images (thin rotated
    // rectangles). Custom mesh Graphics stayed blank in this project, while Images always
    // draw, so the charts use only Images.
    //
    // Coordinates are in the parent's local space, measured from the anchor point given
    // (e.g. the centre for the radar, the bottom-left corner for the line chart).
    public static class UiShapes
    {
        public static Image Line(Transform parent, Vector2 anchor, Vector2 a, Vector2 b, float width, Color color)
        {
            Vector2 d = b - a;
            Image image = Create("Line", parent, anchor, color);
            RectTransform rect = image.rectTransform;
            rect.anchoredPosition = (a + b) * 0.5f;
            rect.sizeDelta = new Vector2(d.magnitude + width * 0.5f, width);
            rect.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg);
            return image;
        }

        public static Image Dot(Transform parent, Vector2 anchor, Vector2 position, float size, Color color)
        {
            Image image = Create("Dot", parent, anchor, color);
            image.rectTransform.anchoredPosition = position;
            image.rectTransform.sizeDelta = new Vector2(size, size);
            return image;
        }

        // A rectangle stretched between anchors (fractions of the parent), e.g. a coloured band.
        public static Image Band(Transform parent, Vector2 anchorMin, Vector2 anchorMax, Color color)
        {
            Image image = Create("Band", parent, anchorMin, color);
            RectTransform rect = image.rectTransform;
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return image;
        }

        static Image Create(string name, Transform parent, Vector2 anchor, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            RectTransform rect = image.rectTransform;
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = new Vector2(0.5f, 0.5f);
            return image;
        }
    }
}
