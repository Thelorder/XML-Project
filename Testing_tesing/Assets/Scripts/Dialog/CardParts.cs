using UnityEngine;
using UnityEngine.UI;

namespace Dialog
{
    // The look and the building blocks of the small Blue Moon cards: the hourglass, the controls and the
    // explanation of the rapport bar. Nothing in them catches the mouse.
    public static class CardParts
    {
        public static readonly Color CardColor = new Color32(0x17, 0x11, 0x0E, 235);
        public static readonly Color RimColor = new Color32(0xF5, 0xA7, 0x42, 72);
        public static readonly Color CreamColor = new Color32(0xF3, 0xE7, 0xD6, 255);
        public static readonly Color MutedColor = new Color32(0xB5, 0xA5, 0x93, 255);
        public static readonly Color AmberColor = new Color32(0xF5, 0xA7, 0x42, 255);

        public static RectTransform CreateCanvas(string name, Transform parent, int order)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(parent, false);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            return go.GetComponent<RectTransform>();
        }

        // A card that is as high as the texts and rows put into it, from top to bottom.
        public static RectTransform CreateCard(string name, Transform parent, float width)
        {
            Image rim = CreateImage(name, parent, RimColor);
            Image card = CreateImage("Card", rim.transform, CardColor);
            Stretch(card.rectTransform, 2f, 2f, 2f, 2f);
            card.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;

            var column = rim.gameObject.AddComponent<VerticalLayoutGroup>();
            column.padding = new RectOffset(20, 20, 16, 16);
            column.spacing = 12;
            column.childControlWidth = column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            rim.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            rim.rectTransform.sizeDelta = new Vector2(width, 0f);
            return rim.rectTransform;
        }

        // A row of a card: room for a picture, and the text next to it.
        public static Text CreateRow(Transform card, Vector2 pictureSize, out RectTransform picture)
        {
            var row = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(card, false);
            var layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 16;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;

            picture = new GameObject("Picture", typeof(RectTransform)).GetComponent<RectTransform>();
            picture.SetParent(row.transform, false);
            var size = picture.gameObject.AddComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = pictureSize.x;
            size.minHeight = size.preferredHeight = pictureSize.y;

            Text text = CreateText("Text", row.transform, 19, CreamColor);
            text.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            return text;
        }

        public static Image CreateImage(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        public static Text CreateText(string name, Transform parent, int size, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = size;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        public static void Stretch(RectTransform rect, float left, float bottom, float right, float top)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }
    }
}
