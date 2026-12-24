using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dialog
{
    // Confirmation modal shown when the player presses Esc at the bar door.
    // Built in code to match the Blue Moon palette used by LoginUI.
    public class ExitConfirmUI : MonoBehaviour
    {
        static readonly Color BackdropColor = new Color32(0x05, 0x08, 0x16, 190);
        static readonly Color CardColor = new Color32(0x17, 0x11, 0x0E, 248);
        static readonly Color RimColor = new Color32(0xF5, 0xA7, 0x42, 72);
        static readonly Color CreamColor = new Color32(0xF3, 0xE7, 0xD6, 255);
        static readonly Color MutedColor = new Color32(0xB5, 0xA5, 0x93, 255);
        static readonly Color DimColor = new Color32(0x86, 0x77, 0x69, 255);
        static readonly Color AmberColor = new Color32(0xF5, 0xA7, 0x42, 255);
        static readonly Color AmberHover = new Color32(0xFF, 0xBE, 0x62, 255);
        static readonly Color AmberPressed = new Color32(0xD9, 0x89, 0x2A, 255);
        static readonly Color EspressoColor = new Color32(0x1E, 0x12, 0x07, 255);
        static readonly Color StayColor = new Color32(0x28, 0x20, 0x1B, 255);
        static readonly Color StayHover = new Color32(0x36, 0x2B, 0x24, 255);
        static readonly Color StayPressed = new Color32(0x1E, 0x18, 0x14, 255);

        public bool IsOpen => root != null && root.gameObject.activeSelf;

        Font font;
        RectTransform root;
        Action onCancel;
        Action onConfirm;
        int shownFrame;

        void Awake()
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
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

            // Outer rim frame + dark card.
            Image rim = CreatePanel("Rim", root, RimColor);
            Place(rim.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(544, 294));

            Image card = CreatePanel("Card", rim.transform, CardColor);
            Stretch(card.rectTransform, 2f, 2f);
            // Swallow clicks on the card so they don't hit the backdrop button.
            card.raycastTarget = true;

            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(42, 42, 36, 32);
            layout.spacing = 14;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Text eyebrow = CreateText("Eyebrow", card.transform, 14, AmberColor);
            FixedText.Set(eyebrow, "EXIT DOOR");
            eyebrow.fontStyle = FontStyle.Bold;
            eyebrow.alignment = TextAnchor.MiddleCenter;

            Text title = CreateText("Title", card.transform, 34, CreamColor);
            FixedText.Set(title, "Leave the Blue Moon?");
            title.fontStyle = FontStyle.Bold;
            title.alignment = TextAnchor.MiddleCenter;

            Text subtitle = CreateText("Subtitle", card.transform, 20, MutedColor);
            FixedText.Set(subtitle, "Step out and return to the login menu.");
            subtitle.alignment = TextAnchor.MiddleCenter;

            // Spacer
            var spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
            spacer.transform.SetParent(card.transform, false);
            spacer.GetComponent<LayoutElement>().flexibleHeight = 1f;

            // Button row
            var row = new GameObject("Buttons", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(card.transform, false);
            row.AddComponent<LayoutElement>().preferredHeight = 56;
            var rowLayout = row.GetComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 16;
            rowLayout.childControlWidth = rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = true;

            Button stayButton = CreateButton(row.transform, "Stay", StayColor, StayHover, StayPressed, CreamColor);
            stayButton.onClick.AddListener(Cancel);

            Button leaveButton = CreateButton(row.transform, "Exit", AmberColor, AmberHover, AmberPressed, EspressoColor);
            leaveButton.onClick.AddListener(Confirm);

            Text hint = CreateText("Hint", card.transform, 15, DimColor);
            FixedText.Set(hint, "Enter  exit      Esc  stay");
            hint.alignment = TextAnchor.MiddleCenter;
        }

        Button CreateButton(Transform parent, string label, Color normal, Color hover, Color pressed, Color textColor)
        {
            Image bg = CreatePanel("Button " + label, parent, Color.white);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            ColorBlock colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = hover;
            colors.pressedColor = pressed;
            colors.selectedColor = hover;
            colors.fadeDuration = 0.08f;
            button.colors = colors;

            Text text = CreateText("Label", bg.transform, 21, textColor);
            FixedText.Set(text, label);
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

        Text CreateText(string name, Transform parent, int size, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.color = color;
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
