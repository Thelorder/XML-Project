using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dialog
{
    // Confirmation modal shown when the player presses Esc at the bar door, and when a report can be opened.
    // Built in code to match the Blue Moon palette used by LoginUI.
    public class ExitConfirmUI : MonoBehaviour
    {
        static readonly Color BackdropColor = new Color32(0x05, 0x04, 0x04, 210);
        static readonly Color CardColor = CardParts.CardColor;
        static readonly Color RimColor = CardParts.RimColor;
        static readonly Color CreamColor = CardParts.CreamColor;
        static readonly Color MutedColor = CardParts.MutedColor;
        static readonly Color DimColor = CardParts.DimColor;
        static readonly Color AmberColor = CardParts.AmberColor;
        static readonly Color AmberHover = CardParts.AmberHover;
        static readonly Color AmberPressed = CardParts.AmberPressed;
        static readonly Color EspressoColor = CardParts.EspressoInk;
        static readonly Color StayColor = CardParts.RowColor;
        static readonly Color StayHover = CardParts.RowHoverColor;
        static readonly Color StayPressed = CardParts.RowPressedColor;

        public bool IsOpen => root != null && root.gameObject.activeSelf;

        Font font;
        Font serifFont;
        RectTransform root;
        Text eyebrow, title, subtitle, stayLabel, leaveLabel, hint;
        Action onCancel;
        Action onConfirm;
        int shownFrame;

        void Awake()
        {
            font = CardParts.SansFont;
            serifFont = CardParts.SerifFont;
            BuildUI();
            root.gameObject.SetActive(false);
        }

        void Update()
        {
            if (!IsOpen || Time.frameCount <= shownFrame + 1)
                return;

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null)
                return;

            if (keyboard.escapeKey.wasPressedThisFrame)
                Cancel();
            else if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
                Confirm();
        }

        public void Show(Action confirm, Action cancel)
        {
            Ask(Lang.T("EXIT DOOR"), Lang.T("Leave the Blue Moon?"), Lang.T("Step out and return to the login menu."),
                Lang.T("Stay"), Lang.T("Exit"), Lang.T("Enter  exit      Esc  stay"), confirm, cancel);
        }

        // Any other question with two answers. no = Esc, yes = Enter.
        public void Ask(string about, string question, string details, string no, string yes, string keys, Action confirm, Action cancel)
        {
            eyebrow.text = about;
            title.text = question;
            subtitle.text = details;
            stayLabel.text = no;
            leaveLabel.text = yes;
            hint.text = keys;
            onConfirm = confirm;
            onCancel = cancel;
            shownFrame = Time.frameCount;
            root.gameObject.SetActive(true);
            EventSystem.current?.SetSelectedGameObject(null);
        }

        public void Hide()
        {
            if (root != null)
                root.gameObject.SetActive(false);
        }

        void Confirm()
        {
            Hide();
            Action action = onConfirm;
            onConfirm = null;
            onCancel = null;
            action?.Invoke();
        }

        void Cancel()
        {
            Hide();
            Action action = onCancel;
            onConfirm = null;
            onCancel = null;
            action?.Invoke();
        }

        void BuildUI()
        {
            var canvasGo = new GameObject("Exit Confirm Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30; // above chat (10) and report (20), below login (100)
            canvas.pixelPerfect = true;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            root = canvasGo.GetComponent<RectTransform>();

            // Dim backdrop that cancels on click outside the card.
            Image backdrop = CreatePanel("Backdrop", root, BackdropColor);
            Stretch(backdrop.rectTransform, 0f, 0f);
            var backdropButton = backdrop.gameObject.AddComponent<Button>();
            backdropButton.transition = Selectable.Transition.None;
            backdropButton.onClick.AddListener(Cancel);

            // Card root with feathered shadow behind rounded antique-brass rim and espresso fill.
            Image hit = CreatePanel("Card Root", root, Color.clear);
            hit.raycastTarget = true;
            Place(hit.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(560, 306));
            RectTransform card = hit.rectTransform;

            Image shadow = CardParts.CreateBacking(card, "Shadow", CardParts.ShadowSprite(), CardParts.ShadowColor, 0f);
            shadow.rectTransform.offsetMin = new Vector2(-26, -34);
            shadow.rectTransform.offsetMax = new Vector2(26, 16);
            CardParts.CreateBacking(card, "Rim", CardParts.Rounded(16), RimColor, 0f);
            CardParts.CreateBacking(card, "Fill", CardParts.Rounded(15), CardColor, 1.5f);

            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(42, 42, 36, 32);
            layout.spacing = 12;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            eyebrow = CreateText("Eyebrow", card, 16, AmberColor);
            eyebrow.fontStyle = FontStyle.Bold;
            eyebrow.alignment = TextAnchor.MiddleCenter;

            title = CreateText("Title", card, 36, CreamColor, serifFont);
            title.fontStyle = FontStyle.Bold;
            title.alignment = TextAnchor.MiddleCenter;

            subtitle = CreateText("Subtitle", card, 21, MutedColor);
            subtitle.alignment = TextAnchor.MiddleCenter;

            // Spacer
            var spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
            spacer.transform.SetParent(card, false);
            spacer.GetComponent<LayoutElement>().flexibleHeight = 1f;

            // Button row
            var row = new GameObject("Buttons", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(card, false);
            row.AddComponent<LayoutElement>().preferredHeight = 56;
            var rowLayout = row.GetComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 16;
            rowLayout.childControlWidth = rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = true;

            Button stayButton = CreateButton(row.transform, "Stay", StayColor, StayHover, StayPressed, CreamColor, out stayLabel);
            stayButton.onClick.AddListener(Cancel);

            Button leaveButton = CreateButton(row.transform, "Exit", AmberColor, AmberHover, AmberPressed, EspressoColor, out leaveLabel);
            leaveButton.onClick.AddListener(Confirm);

            hint = CreateText("Hint", card, 17, DimColor);
            hint.alignment = TextAnchor.MiddleCenter;
        }

        Button CreateButton(Transform parent, string name, Color normal, Color hover, Color pressed, Color textColor, out Text text)
        {
            Image bg = CardParts.CreateRoundedImage("Button " + name, parent, Color.white, 10, true);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            ColorBlock colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = pressed;
            colors.selectedColor = hover;
            colors.fadeDuration = 0.08f;
            button.colors = colors;

            text = CreateText("Label", bg.transform, 22, textColor);
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0f, 0f);
            return button;
        }

        Image CreatePanel(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            return image;
        }

        Text CreateText(string name, Transform parent, int size, Color color, Font face = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = face != null ? face : font;
            text.fontSize = size;
            text.color = color;
            text.lineSpacing = 1.12f;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        static void Place(RectTransform rect, Vector2 anchor, Vector2 pivot, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = pivot;
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = size;
        }

        static void Stretch(RectTransform rect, float padX, float padY)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(padX, padY);
            rect.offsetMax = new Vector2(-padX, -padY);
        }
    }
}
