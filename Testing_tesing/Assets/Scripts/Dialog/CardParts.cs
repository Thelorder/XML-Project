using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Dialog
{
    // Shared Blue Moon bar theme, crisp OS TrueType fonts, procedural 9-sliced shapes, and building blocks
    // used across HUD cards and modal windows. Keeps small card elements non-interactive unless requested.
    public static class CardParts
    {
        // Shared Blue Moon palette (deep espresso wood, warm brass/amber trim, crisp ivory ink).
        public static readonly Color CardColor = new Color32(0x15, 0x0F, 0x0C, 245);
        public static readonly Color RimColor = new Color32(0xF5, 0xA7, 0x42, 86);
        public static readonly Color WellColor = new Color32(0x0C, 0x08, 0x06, 244);
        public static readonly Color RowColor = new Color32(0x21, 0x17, 0x12, 242);
        public static readonly Color RowHoverColor = new Color32(0x31, 0x23, 0x1A, 255);
        public static readonly Color RowPressedColor = new Color32(0x19, 0x12, 0x0E, 255);
        public static readonly Color SubtleEdgeColor = new Color32(0x3D, 0x31, 0x29, 245);

        public static readonly Color CreamColor = new Color32(0xFA, 0xF3, 0xE8, 255);
        public static readonly Color MutedColor = new Color32(0xCF, 0xC1, 0xB0, 255);
        public static readonly Color DimColor = new Color32(0xA8, 0x9A, 0x8A, 255);
        public static readonly Color PlaceholderColor = new Color32(0x96, 0x87, 0x79, 255);

        public static readonly Color AmberColor = new Color32(0xF5, 0xA7, 0x42, 255);
        public static readonly Color AmberHover = new Color32(0xFF, 0xBE, 0x62, 255);
        public static readonly Color AmberPressed = new Color32(0xD9, 0x89, 0x2A, 255);
        public static readonly Color EspressoInk = new Color32(0x1E, 0x12, 0x07, 255);

        public static readonly Color BackdropColor = new Color32(0x0A, 0x07, 0x06, 246);
        public static readonly Color ShadowColor = new Color(0f, 0f, 0f, 0.62f);
        public static readonly Color DividerLineColor = new Color32(0xF5, 0xA7, 0x42, 72);
        public static readonly Color DividerDiamondColor = new Color32(0xF5, 0xA7, 0x42, 180);
        public static readonly Color ScrollHandleColor = new Color32(0xF5, 0xA7, 0x42, 105);

        public const string WarmGoldHex = "FFCA6A";
        public const string MutedHex = "CFC1B0";
        public const string DimHex = "A89A8A";

        static Font cachedSans;
        static Font cachedSerif;
        static readonly Dictionary<int, Sprite> roundedCache = new Dictionary<int, Sprite>();
        static Sprite shadowSprite;
        static Sprite glowSprite;

        public static Font SansFont
        {
            get
            {
                if (cachedSans != null)
                    return cachedSans;
                Font fallback = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                string[] installed = Font.GetOSInstalledFontNames();
                foreach (string name in new[] { "Segoe UI", "Calibri", "Verdana", "Arial" })
                {
                    if (Array.IndexOf(installed, name) >= 0)
                    {
                        cachedSans = Font.CreateDynamicFontFromOSFont(name, 36);
                        return cachedSans;
                    }
                }
                cachedSans = fallback;
                return cachedSans;
            }
        }

        public static Font SerifFont
        {
            get
            {
                if (cachedSerif != null)
                    return cachedSerif;
                string[] installed = Font.GetOSInstalledFontNames();
                foreach (string name in new[] { "Georgia", "Palatino Linotype", "Book Antiqua", "Cambria", "Times New Roman" })
                {
                    if (Array.IndexOf(installed, name) >= 0)
                    {
                        cachedSerif = Font.CreateDynamicFontFromOSFont(name, 48);
                        return cachedSerif;
                    }
                }
                cachedSerif = SansFont;
                return cachedSerif;
            }
        }

        public static RectTransform CreateCanvas(string name, Transform parent, int order)
        {
            var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler));
            go.transform.SetParent(parent, false);
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            canvas.pixelPerfect = true;
            var scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            return go.GetComponent<RectTransform>();
        }

        // A card that is as high as the texts and rows put into it, from top to bottom.
        // Root image carries the rim color so callers (like TechniqueCard) can pulse/glow it directly.
        public static RectTransform CreateCard(string name, Transform parent, float width)
        {
            Image rim = CreateRoundedImage(name, parent, RimColor, 14, false);
            Image card = CreateRoundedImage("Card", rim.transform, CardColor, 13, false);
            Stretch(card.rectTransform, 1.5f, 1.5f, 1.5f, 1.5f);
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

            Text text = CreateText("Text", row.transform, 20, CreamColor);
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

        public static Image CreateRoundedImage(string name, Transform parent, Color color, int radius, bool raycastTarget = false)
        {
            Image image = CreateImage(name, parent, color);
            image.sprite = Rounded(radius);
            image.type = Image.Type.Sliced;
            image.raycastTarget = raycastTarget;
            return image;
        }

        public static Image CreateBacking(Transform parent, string name, Sprite sprite, Color color, float inset)
        {
            Image image = CreateImage(name, parent, color);
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.raycastTarget = false;
            image.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Stretch(image.rectTransform, inset, inset, inset, inset);
            return image;
        }

        public static Text CreateText(string name, Transform parent, int size, Color color, Font face = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = face != null ? face : SansFont;
            text.fontSize = size;
            text.color = color;
            text.lineSpacing = 1.12f;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        public static Button CreatePrimaryButton(Transform parent, string label, int fontSize = 21, int radius = 10)
        {
            Image bg = CreateRoundedImage("Button " + label, parent, Color.white, radius, true);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.transition = Selectable.Transition.ColorTint;
            button.colors = new ColorBlock
            {
                normalColor = AmberColor,
                highlightedColor = AmberHover,
                pressedColor = AmberPressed,
                selectedColor = AmberColor,
                disabledColor = SubtleEdgeColor,
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            Text text = CreateText("Label", bg.transform, fontSize, EspressoInk);
            text.text = label;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0f, 0f, 0f, 0f);
            return button;
        }

        // White-based ColorTint so external callers (like VoiceInput) can recolor Image.color directly
        // without multiplying it dark against RowColor.
        public static Button CreateSecondaryButton(Transform parent, string label, int fontSize = 19, int radius = 10)
        {
            Image bg = CreateRoundedImage("Button " + label, parent, RowColor, radius, true);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.transition = Selectable.Transition.ColorTint;
            button.colors = new ColorBlock
            {
                normalColor = Color.white,
                highlightedColor = new Color(1.25f, 1.18f, 1.12f, 1f),
                pressedColor = new Color(0.82f, 0.78f, 0.74f, 1f),
                selectedColor = Color.white,
                disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.7f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            Text text = CreateText("Label", bg.transform, fontSize, CreamColor);
            text.text = label;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0f, 0f, 0f, 0f);
            return button;
        }

        public static void CreateDivider(Transform parent)
        {
            var holder = new GameObject("Divider", typeof(RectTransform), typeof(LayoutElement));
            holder.transform.SetParent(parent, false);
            holder.GetComponent<LayoutElement>().preferredHeight = 8f;

            Image line = CreateImage("Line", holder.transform, DividerLineColor);
            RectTransform lineRect = line.rectTransform;
            lineRect.anchorMin = new Vector2(0f, 0.5f);
            lineRect.anchorMax = new Vector2(1f, 0.5f);
            lineRect.offsetMin = new Vector2(0f, -0.5f);
            lineRect.offsetMax = new Vector2(0f, 0.5f);

            Image diamond = CreateImage("Diamond", holder.transform, DividerDiamondColor);
            RectTransform dRect = diamond.rectTransform;
            dRect.anchorMin = dRect.anchorMax = new Vector2(0.5f, 0.5f);
            dRect.sizeDelta = new Vector2(5f, 5f);
            dRect.localRotation = Quaternion.Euler(0f, 0f, 45f);
        }

        public static Scrollbar CreateScrollbar(Transform parent)
        {
            var go = new GameObject("Scrollbar", typeof(RectTransform), typeof(Scrollbar));
            go.transform.SetParent(parent, false);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(1f, 0f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.offsetMin = new Vector2(-8f, 6f);
            rect.offsetMax = new Vector2(-3f, -6f);

            var area = new GameObject("Sliding Area", typeof(RectTransform));
            area.transform.SetParent(go.transform, false);
            Stretch(area.GetComponent<RectTransform>(), 0f, 0f, 0f, 0f);

            Image handle = CreateRoundedImage("Handle", area.transform, ScrollHandleColor, 3, true);
            Stretch(handle.rectTransform, 0f, 0f, 0f, 0f);

            var sb = go.GetComponent<Scrollbar>();
            sb.direction = Scrollbar.Direction.BottomToTop;
            sb.handleRect = handle.rectTransform;
            sb.targetGraphic = handle;
            return sb;
        }

        public static Color WithAlpha(Color c, float a)
        {
            c.a = a;
            return c;
        }

        public static void Stretch(RectTransform rect, float left, float bottom, float right, float top)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        // ---------- Procedural sprites (no external assets needed) ----------

        public static Sprite Rounded(int radius)
        {
            if (roundedCache.TryGetValue(radius, out Sprite cached))
                return cached;
            int size = radius * 2 + 2;
            var tex = NewTexture(size, size);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(radius - (x + 0.5f), 0f, (x + 0.5f) - (size - radius));
                    float dy = Mathf.Max(radius - (y + 0.5f), 0f, (y + 0.5f) - (size - radius));
                    float a = Mathf.Clamp01(radius - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            }
            tex.Apply();
            var s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                                  SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            roundedCache[radius] = s;
            return s;
        }

        public static Sprite ShadowSprite()
        {
            if (shadowSprite != null)
                return shadowSprite;
            const int radius = 16, feather = 28, edge = radius + feather, size = edge * 2 + 2;
            var tex = NewTexture(size, size);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(edge - (x + 0.5f), 0f, (x + 0.5f) - (size - edge));
                    float dy = Mathf.Max(edge - (y + 0.5f), 0f, (y + 0.5f) - (size - edge));
                    float d = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float a = 1f - Mathf.Clamp01(d / feather);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a * a));
                }
            }
            tex.Apply();
            shadowSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                                         SpriteMeshType.FullRect, new Vector4(edge, edge, edge, edge));
            return shadowSprite;
        }

        public static Sprite GlowSprite()
        {
            if (glowSprite != null)
                return glowSprite;
            const int size = 128;
            var tex = NewTexture(size, size);
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = new Vector2((x + 0.5f - half) / half, (y + 0.5f - half) / half).magnitude;
                    float a = 1f - Mathf.Clamp01(d);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a * a * a));
                }
            }
            tex.Apply();
            glowSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
            return glowSprite;
        }

        static Texture2D NewTexture(int w, int h) =>
            new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
    }
}
