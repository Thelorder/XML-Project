using UnityEngine;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Small card in the top right corner. While the coach reads a finished conversation, the sand runs out
    // with the estimated time and the player can walk around. Afterwards it says how to open the report.
    public class HourglassUI : MonoBehaviour
    {
        static readonly Color GlassColor = new Color32(0xF3, 0xE7, 0xD6, 34);

        // Size of one half of the glass, and of the wooden plates above and below.
        const float HalfWidth = 44f, HalfHeight = 34f, Plate = 5f;
        const int Grains = 3;

        RectTransform root;
        Text title;
        Text status;
        Image sandAbove;
        Image sandBelow;
        readonly Image[] grains = new Image[Grains];

        WaitEstimate estimate; // null = the report is ready

        void Awake()
        {
            BuildUI();
            Hide();
        }

        void Update()
        {
            if (estimate == null || !root.gameObject.activeSelf)
                return;
            status.text = WaitEstimate.Describe(estimate.Left);
            SetSand(estimate.Progress);
            for (int i = 0; i < Grains; i++)
            {
                float fall = Mathf.Repeat(Time.unscaledTime * 1.4f + i / (float)Grains, 1f);
                grains[i].rectTransform.anchoredPosition = new Vector2(0f, -fall * HalfHeight);
                // They land on the sand that is there already.
                grains[i].enabled = 1f - fall > sandBelow.fillAmount;
            }
        }

        public void ShowWaiting(string character, WaitEstimate wait)
        {
            estimate = wait;
            title.text = Lang.F($"Analysing the conversation with {character}");
            status.color = MutedColor;
            root.gameObject.SetActive(true);
            Update();
        }

        public void ShowReady()
        {
            estimate = null;
            title.text = Lang.T("Your report is ready");
            status.text = Lang.T("[R]  Open the report");
            status.color = AmberColor;
            SetSand(1f);
            foreach (Image grain in grains)
                grain.enabled = false;
            root.gameObject.SetActive(true);
        }

        public void Hide()
        {
            estimate = null;
            root.gameObject.SetActive(false);
        }

        // The glass is wide at both ends, so near the neck the sand sinks fast, and below it rises slowly at first.
        void SetSand(float progress)
        {
            sandAbove.fillAmount = Mathf.Pow(1f - progress, 0.6f) * 0.85f;
            sandBelow.fillAmount = (1f - Mathf.Pow(1f - progress, 0.6f)) * 0.85f;
        }

        // ---------- UI construction ----------

        void BuildUI()
        {
            root = CreateCanvas("Hourglass Canvas", transform, 5); // below every window

            Image rim = CreateRoundedImage("Rim", root, RimColor, 14, false);
            RectTransform rect = rim.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-24f, -24f);
            rect.sizeDelta = new Vector2(430f, 112f);
            Image card = CreateRoundedImage("Card", rect, CardColor, 13, false);
            Stretch(card.rectTransform, 1.5f, 1.5f, 1.5f, 1.5f);

            var glass = new GameObject("Hourglass", typeof(RectTransform)).GetComponent<RectTransform>();
            glass.SetParent(card.transform, false);
            glass.anchorMin = glass.anchorMax = new Vector2(0f, 0.5f);
            glass.anchoredPosition = new Vector2(52f, 0f);
            BuildGlass(glass);

            title = CreateText("Title", card.transform, 22, CreamColor);
            title.fontStyle = FontStyle.Bold;
            title.alignment = TextAnchor.LowerLeft;
            Stretch(title.rectTransform, 104f, 48f, 16f, 10f);
            status = CreateText("Status", card.transform, 20, MutedColor);
            status.alignment = TextAnchor.UpperLeft;
            Stretch(status.rectTransform, 104f, 10f, 16f, 66f);
        }

        void BuildGlass(RectTransform glass)
        {
            Sprite above = HalfGlass(true), below = HalfGlass(false);
            Half("Glass Above", glass, above, GlassColor, 1f);
            Half("Glass Below", glass, below, GlassColor, -1f);
            sandAbove = Half("Sand Above", glass, above, AmberColor, 1f);
            sandBelow = Half("Sand Below", glass, below, AmberColor, -1f);
            foreach (Image sand in new[] { sandAbove, sandBelow })
            {
                sand.type = Image.Type.Filled;
                sand.fillMethod = Image.FillMethod.Vertical;
                sand.fillOrigin = (int)Image.OriginVertical.Bottom;
            }
            for (int i = 0; i < Grains; i++)
            {
                grains[i] = CreateImage("Grain", glass, AmberColor);
                grains[i].rectTransform.sizeDelta = new Vector2(3f, 5f);
            }
            foreach (float side in new[] { 1f, -1f })
            {
                Image plate = CreateImage("Plate", glass, AmberColor);
                plate.rectTransform.sizeDelta = new Vector2(HalfWidth + 8f, Plate);
                plate.rectTransform.anchoredPosition = new Vector2(0f, side * (HalfHeight + Plate * 0.5f));
            }
        }

        static Image Half(string name, Transform parent, Sprite sprite, Color color, float side)
        {
            Image image = CreateImage(name, parent, color);
            image.sprite = sprite;
            image.rectTransform.sizeDelta = new Vector2(HalfWidth, HalfHeight);
            image.rectTransform.anchoredPosition = new Vector2(0f, side * HalfHeight * 0.5f);
            return image;
        }

        // One bulb, white, with soft edges; the neck is at the bottom of the upper one.
        static Sprite HalfGlass(bool upper)
        {
            const int width = 132, height = 102;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < height; y++)
            {
                float fromNeck = (upper ? y : height - 1 - y) / (float)(height - 1);
                float half = width * 0.5f * (0.06f + 0.9f * Mathf.Pow(Mathf.Sin(fromNeck * Mathf.PI * 0.5f), 1.3f));
                for (int x = 0; x < width; x++)
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(half - Mathf.Abs(x + 0.5f - width * 0.5f))));
            }
            texture.Apply();
            return Sprite.Create(texture, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f));
        }
    }
}
