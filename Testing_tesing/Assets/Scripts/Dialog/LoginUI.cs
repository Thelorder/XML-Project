using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace Dialog
{
    // Full-screen login shown at game start, styled as the entrance of the Blue Moon bar:
    // the live bar scene glows dimly behind a night-time wash, a blue neon sign hums on the
    // left and a warm, lamp-lit card on the right takes the sign-in. Gameplay components
    // are disabled until the player signs in.
    [DefaultExecutionOrder(-50)] // after ChatUI (-100), which creates the EventSystem
    public class LoginUI : MonoBehaviour
    {
        public static event Action LoggedIn;

        // Gameplay scripts to freeze while the login is open (matched by class name,
        // so it works whatever namespace they are in).
        static readonly string[] GameplayTypes = { "PlayerMovement", "MouseLook", "PlayerInteractor" };

        // The bar's two light sources, cold neon and warm lamps, over dark wood.
        static readonly Color NightTop = new Color32(0x05, 0x08, 0x16, 225);
        static readonly Color NightBottom = new Color32(0x17, 0x0C, 0x06, 238);
        static readonly Color Neon = new Color32(0x5C, 0xC8, 0xFF, 255);
        static readonly Color NeonCore = new Color32(0xE4, 0xF6, 0xFF, 255);
        static readonly Color NeonHaze = new Color32(0x1E, 0x6B, 0xFF, 255);
        static readonly Color Amber = new Color32(0xF5, 0xA7, 0x42, 255);
        static readonly Color AmberHover = new Color32(0xFF, 0xBE, 0x62, 255);
        static readonly Color AmberPressed = new Color32(0xD9, 0x89, 0x2A, 255);
        static readonly Color Espresso = new Color32(0x1E, 0x12, 0x07, 255);
        static readonly Color Cream = new Color32(0xF3, 0xE7, 0xD6, 255);
        static readonly Color Muted = new Color32(0xB5, 0xA5, 0x93, 255);
        static readonly Color Dim = new Color32(0x86, 0x77, 0x69, 255);
        static readonly Color PlaceholderInk = new Color32(0x6E, 0x61, 0x56, 255);
        static readonly Color CardFill = new Color32(0x17, 0x11, 0x0E, 246);
        static readonly Color CardRim = new Color32(0xF5, 0xA7, 0x42, 64);
        static readonly Color FieldFill = new Color32(0x0E, 0x0A, 0x08, 255);
        static readonly Color FieldEdge = new Color32(0x3D, 0x31, 0x29, 255);
        static readonly Color SecondaryFill = new Color32(0x28, 0x20, 0x1B, 255);
        static readonly Color SecondaryHover = new Color32(0x38, 0x2C, 0x24, 255);
        static readonly Color SecondaryPressed = new Color32(0x1E, 0x18, 0x14, 255);
        static readonly Color Danger = new Color32(0xFF, 0x7A, 0x6B, 255);

        Font sans, serif;
        GameObject canvasGo;
        CanvasGroup fade, neonSign, neonTube;
        Image neonGlow, lampGlow;
        Text eyebrowText, titleText, subtitleText, errorText, switchPrompt, switchLink;
        InputField userField, passField, confirmField;
        Text buttonLabel;
        Button submitButton;
        Toggle rememberToggle;
        bool registerMode, leaving;
        float shownAt, nextFlicker, flickerUntil;
        int shownFrame;
        readonly List<Behaviour> frozen = new List<Behaviour>();
        readonly List<(InputField field, Image edge)> fieldEdges = new List<(InputField, Image)>();
        static readonly Dictionary<int, Sprite> roundedCache = new Dictionary<int, Sprite>();
        static Sprite glowSprite, vignetteSprite, crescentSprite, shadowSprite, sideShadeSprite;

        void Awake()
        {
            sans = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            serif = LoadSerif(sans);
            if (FindAnyObjectByType<EventSystem>() == null)
                new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));

            foreach (MonoBehaviour mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (mb != null && mb != this && Array.IndexOf(GameplayTypes, mb.GetType().Name) >= 0)
                {
                    mb.enabled = false;
                    frozen.Add(mb);
                }

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            BuildUI();
            SetMode(false);
            userField.text = PlayerPrefs.GetString("Dialog.LastUser", "");
            shownAt = Time.unscaledTime;
            shownFrame = Time.frameCount;
            nextFlicker = shownAt + 4f;
        }

        void Start() { Focus(userField.text.Length > 0 ? passField : userField); }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            AnimateLights(Time.unscaledTime);

            if (leaving)
            {
                fade.alpha = Mathf.MoveTowards(fade.alpha, 0f, dt * 2.2f);
                if (fade.alpha <= 0f) Complete();
                return;
            }
            if (fade.alpha < 1f) fade.alpha = Mathf.MoveTowards(fade.alpha, 1f, dt * 2.5f);

            foreach (var (field, edge) in fieldEdges)
                edge.color = Color.Lerp(edge.color, field.isFocused ? Amber : FieldEdge, dt * 14f);

            Keyboard kb = Keyboard.current;
            if (kb == null || Time.frameCount <= shownFrame + 1) return;
            if (kb.tabKey.wasPressedThisFrame)
            {
                InputField[] order = registerMode
                    ? new[] { userField, passField, confirmField }
                    : new[] { userField, passField };
                int i = Array.IndexOf(order, EventSystem.current.currentSelectedGameObject?.GetComponent<InputField>());
                Focus(order[(i + 1) % order.Length]);
            }
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame)
                Submit();
        }

        // The neon sign stutters on when the screen opens, then hums, with an occasional
        // flicker; the lamp above the card breathes slowly.
        void AnimateLights(float t)
        {
            float since = t - shownAt;
            float neon;
            if (since < 0.45f) neon = 0.06f;
            else if (since < 1.15f) neon = Mathf.PerlinNoise(t * 26f, 0.3f) > 0.48f ? 1f : 0.18f;
            else
            {
                if (t >= nextFlicker)
                {
                    flickerUntil = t + UnityEngine.Random.Range(0.08f, 0.25f);
                    nextFlicker = t + UnityEngine.Random.Range(5f, 11f);
                }
                bool flicker = t < flickerUntil && Mathf.PerlinNoise(t * 45f, 2.1f) > 0.45f;
                neon = flicker ? 0.45f : 0.93f + 0.07f * Mathf.Sin(t * 2.3f);
            }
            neonSign.alpha = neonTube.alpha = neon;
            neonGlow.color = WithAlpha(NeonHaze, 0.26f * neon);
            lampGlow.color = WithAlpha(Amber, 0.15f + 0.025f * Mathf.Sin(t * 0.8f));
        }

        // ---------- Logic ----------

        void SetMode(bool register)
        {
            registerMode = register;
            eyebrowText.text = Spaced(register ? "New in town" : "Guest list");
            titleText.text = Lang.T(register ? "Create an account" : "Welcome back");
            subtitleText.text = Lang.T(register ? "Choose a name and a password to get started."
                                                : "Sign in to pick up where you left off.");
            buttonLabel.text = Spaced(register ? "Create account" : "Step inside");
            switchPrompt.text = Lang.T(register ? "Already have an account?" : "First time at the Blue Moon?");
            switchLink.text = Lang.T(register ? "Sign in" : "Register here");
            confirmField.transform.parent.gameObject.SetActive(register);
            rememberToggle.transform.parent.gameObject.SetActive(!register);
            errorText.text = "";
            passField.text = confirmField.text = "";
        }

        void Submit()
        {
            if (leaving) return;
            string error;
            if (registerMode)
            {
                if (passField.text != confirmField.text) { ShowError("Passwords do not match."); return; }
                if (!AuthService.TryRegister(userField.text, passField.text, out error)) { ShowError(error); return; }
            }
            else if (!AuthService.TryLogin(userField.text, passField.text, out error))
            {
                ShowError(error);
                passField.text = "";
                Focus(passField);
                return;
            }

            if (registerMode || rememberToggle.isOn)
                PlayerPrefs.SetString("Dialog.LastUser", AuthService.CurrentUserName);
            else
                PlayerPrefs.DeleteKey("Dialog.LastUser");

            Finish();
        }

        // Fade the entrance away to reveal the bar, then hand control back to the player.
        void Finish()
        {
            leaving = true;
            fade.interactable = false;
            fade.blocksRaycasts = false;
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        void Complete()
        {
            foreach (Behaviour b in frozen) if (b != null) b.enabled = true;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            LoggedIn?.Invoke();
            Destroy(canvasGo);
            Destroy(this);
        }

        void QuitApp()
        {
            if (leaving) return;
            Debug.Log("[Dialog] Quitting application from the login menu.");
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        void ShowError(string msg) { errorText.text = Lang.T(msg); }

        // English <-> Bulgarian. Every text on this screen changes, so it is simply built again.
        void SwitchLanguage()
        {
            if (leaving) return;
            if (Lang.IsBulgarian)
                LanguageChoice.UseEnglish();
            else if (!LanguageChoice.UseBulgarian())
            {
                errorText.text = $"Bulgarian needs a Google Translate key. Save it in this file and click again:\n{GoogleTranslator.KeyPath}";
                return;
            }
            string user = userField.text;
            Destroy(canvasGo);
            fieldEdges.Clear();
            BuildUI();
            fade.alpha = 1f;
            SetMode(registerMode);
            userField.text = user;
        }

        void Focus(InputField f)
        {
            EventSystem.current.SetSelectedGameObject(f.gameObject);
            f.ActivateInputField();
        }

        // ---------- UI construction ----------

        void BuildUI()
        {
            canvasGo = new GameObject("Login Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(CanvasGroup));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            fade = canvasGo.GetComponent<CanvasGroup>();
            fade.alpha = 0f;
            var root = (RectTransform)canvasGo.transform;

            // The bar stays faintly visible behind a night-time wash, darker at the edges.
            Image night = Panel("Night", root, Color.white);
            night.sprite = GradientSprite(NightTop, NightBottom);
            Stretch(night.rectTransform, 0, 0);
            Image vignette = Panel("Vignette", root, new Color(0f, 0f, 0f, 0.8f));
            vignette.sprite = VignetteSprite();
            vignette.raycastTarget = false;
            Stretch(vignette.rectTransform, 0, 0);
            Image shade = Panel("Sign Shade", root, Color.white);
            shade.sprite = SideShadeSprite();
            shade.raycastTarget = false;
            Stretch(shade.rectTransform, 0, 0);

            // Pools of light: blue haze around the neon sign, amber from a lamp above the card.
            neonGlow = Glow("Neon Glow", root, new Vector2(0.25f, 0.66f), new Vector2(1250, 820));
            lampGlow = Glow("Lamp Glow", root, new Vector2(0.73f, 0.9f), new Vector2(1250, 1050));

            BuildSign(root);
            BuildCard(root);

            Text footer = Label(root, "Your account and conversations are stored only on this computer.", 16, Dim, FontStyle.Normal);
            footer.alignment = TextAnchor.LowerCenter;
            var fr = footer.rectTransform;
            fr.anchorMin = new Vector2(0f, 0f); fr.anchorMax = new Vector2(1f, 0f);
            fr.pivot = new Vector2(0.5f, 0f);
            fr.anchoredPosition = new Vector2(0f, 28f);
            fr.sizeDelta = new Vector2(0f, 24f);

            if (LanguageChoice.HasBulgarian) BuildLanguageSwitch(root);
        }

        // Top right: the other language, in its own words.
        void BuildLanguageSwitch(RectTransform parent)
        {
            Text link = Label(parent, "", 20, Color.white, FontStyle.Bold);
            link.text = Lang.IsBulgarian ? "English" : "Български";
            link.alignment = TextAnchor.UpperRight;
            link.raycastTarget = true;
            var r = link.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(1f, 1f);
            r.anchoredPosition = new Vector2(-48f, -36f);
            r.sizeDelta = new Vector2(160f, 32f);
            LinkButton(link).onClick.AddListener(SwitchLanguage);
        }

        void BuildSign(RectTransform parent)
        {
            var box = new GameObject("Sign", typeof(RectTransform), typeof(VerticalLayoutGroup));
            var rect = (RectTransform)box.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = new Vector2(0.07f, 0.1f);
            rect.anchorMax = new Vector2(0.47f, 0.9f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var v = box.GetComponent<VerticalLayoutGroup>();
            v.childAlignment = TextAnchor.MiddleLeft;
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;

            // Neon sign: crescent moon and the bar's name in glowing tube lettering.
            var sign = new GameObject("Neon", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(CanvasGroup));
            sign.transform.SetParent(box.transform, false);
            var h = sign.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 26; h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            sign.AddComponent<LayoutElement>().preferredHeight = 150;
            neonSign = sign.GetComponent<CanvasGroup>();
            neonSign.interactable = false; neonSign.blocksRaycasts = false;

            Image moon = Panel("Moon", sign.transform, NeonCore);
            moon.sprite = CrescentSprite();
            moon.raycastTarget = false;
            var moonSize = moon.gameObject.AddComponent<LayoutElement>();
            moonSize.preferredWidth = moonSize.preferredHeight = 118;
            NeonOutline(moon);

            Text name = Label(sign.transform, "Blue Moon", 108, NeonCore, FontStyle.Italic, serif);
            name.horizontalOverflow = HorizontalWrapMode.Overflow;
            NeonOutline(name);

            // Neon underline tube, part of the sign so it flickers with it.
            Spacer(box.transform, 12);
            var tubeRow = new GameObject("Tube Row", typeof(RectTransform), typeof(LayoutElement), typeof(CanvasGroup));
            tubeRow.transform.SetParent(box.transform, false);
            tubeRow.GetComponent<LayoutElement>().preferredHeight = 8;
            Image tube = Panel("Tube", tubeRow.transform, Neon);
            tube.sprite = Rounded(2); tube.type = Image.Type.Sliced; tube.raycastTarget = false;
            var tr = tube.rectTransform;
            tr.anchorMin = tr.anchorMax = tr.pivot = new Vector2(0f, 0.5f);
            tr.sizeDelta = new Vector2(moonSize.preferredWidth + h.spacing + name.preferredWidth, 3);
            NeonOutline(tube);
            neonTube = tubeRow.GetComponent<CanvasGroup>();

            Spacer(box.transform, 26);
            Label(box.transform, Spaced("Empathic Communication Simulator"), 19, Amber, FontStyle.Bold);
            Spacer(box.transform, 40);
            Label(box.transform, "Pull up a stool. Practice the conversations that matter, then find out how well you really listened.",
                  34, Cream, FontStyle.Normal, serif).lineSpacing = 1.1f;

            Spacer(box.transform, 48);
            Label(box.transform, Spaced("On tonight"), 15, Dim, FontStyle.Bold);
            Spacer(box.transform, 12);
            MenuItem(box.transform, "Regulars with their own stories, moods and secrets");
            MenuItem(box.transform, "Live rapport feedback while you talk");
            MenuItem(box.transform, "A personal report after every conversation");
            MenuItem(box.transform, "Runs fully offline, on your own machine");
        }


        void MenuItem(Transform parent, string text)
        {
            var row = new GameObject("Item", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            var h = row.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 16; h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            row.AddComponent<LayoutElement>().preferredHeight = 38;

            Image dot = Panel("Dot", row.transform, Amber);
            dot.sprite = Rounded(4); dot.raycastTarget = false;
            var size = dot.gameObject.AddComponent<LayoutElement>();
            size.preferredWidth = size.preferredHeight = 8;
            size.flexibleWidth = 0;
            Text t = Label(row.transform, text, 22, Muted, FontStyle.Normal);
            t.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
        }

        void BuildCard(RectTransform parent)
        {
            var card = new GameObject("Card", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var rect = (RectTransform)card.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.73f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(560, 0);
            var v = card.GetComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(52, 52, 50, 44);
            v.spacing = 8;
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            card.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // Backing layers, outside the layout: soft shadow, amber rim, dark wood fill.
            Image shadow = Backing(card.transform, "Shadow", ShadowSprite(), new Color(0f, 0f, 0f, 0.65f), 0);
            shadow.rectTransform.offsetMin = new Vector2(-40, -56);
            shadow.rectTransform.offsetMax = new Vector2(40, 24);
            Backing(card.transform, "Rim", Rounded(20), CardRim, 0);
            Backing(card.transform, "Fill", Rounded(19), CardFill, 1.5f);

            eyebrowText = Label(card.transform, "", 15, Amber, FontStyle.Bold);
            Spacer(card.transform, 2);
            titleText = Label(card.transform, "", 50, Cream, FontStyle.Normal, serif);
            Spacer(card.transform, 2);
            subtitleText = Label(card.transform, "", 20, Muted, FontStyle.Normal);
            Spacer(card.transform, 20);

            userField = LabeledField(card.transform, "Username", "your.pseudonym", false);
            passField = LabeledField(card.transform, "Password", "••••••••", true);
            confirmField = LabeledField(card.transform, "Confirm password", "••••••••", true);

            rememberToggle = BuildRemember(card.transform);

            errorText = Label(card.transform, "", 18, Danger, FontStyle.Normal);
            Spacer(card.transform, 6);

            submitButton = BuildButton(card.transform, out buttonLabel);
            submitButton.onClick.AddListener(Submit);
            Spacer(card.transform, 10);
            BuildSwitchRow(card.transform);
            Spacer(card.transform, 12);
            BuildExitButton(card.transform);
        }

        InputField LabeledField(Transform parent, string label, string placeholder, bool password)
        {
            var group = new GameObject(label + " Group", typeof(RectTransform), typeof(VerticalLayoutGroup));
            group.transform.SetParent(parent, false);
            var v = group.GetComponent<VerticalLayoutGroup>();
            v.spacing = 8; v.padding = new RectOffset(0, 0, 6, 6);
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            Label(group.transform, Spaced(label), 13, Muted, FontStyle.Bold);

            // Outer image = edge, inner image = dark fill, so the edge can light up on focus.
            Image edge = Panel("Edge", group.transform, FieldEdge);
            edge.sprite = Rounded(10); edge.type = Image.Type.Sliced;
            edge.gameObject.AddComponent<LayoutElement>().preferredHeight = 56;
            Image fill = Panel("Fill", edge.transform, FieldFill);
            fill.sprite = Rounded(9); fill.type = Image.Type.Sliced;
            Stretch(fill.rectTransform, 1.5f, 1.5f);

            var field = edge.gameObject.AddComponent<InputField>();
            field.targetGraphic = fill;
            field.transition = Selectable.Transition.None;
            Text ph = Label(fill.transform, placeholder, 21, PlaceholderInk, FontStyle.Italic);
            Stretch(ph.rectTransform, 18, 8); ph.alignment = TextAnchor.MiddleLeft;
            Text tx = Label(fill.transform, "", 21, Cream, FontStyle.Normal);
            Stretch(tx.rectTransform, 18, 8); tx.alignment = TextAnchor.MiddleLeft;
            tx.supportRichText = false;
            field.textComponent = tx;
            field.placeholder = ph;
            field.customCaretColor = true;
            field.caretColor = Amber;
            field.caretWidth = 2;
            field.selectionColor = WithAlpha(Amber, 0.35f);
            field.asteriskChar = '•';
            field.characterLimit = 64;
            field.contentType = password ? InputField.ContentType.Password : InputField.ContentType.Standard;
            field.inputType = password ? InputField.InputType.Password : InputField.InputType.Standard;
            field.lineType = InputField.LineType.SingleLine;
            fieldEdges.Add((field, edge));
            return field;
        }

        Toggle BuildRemember(Transform parent)
        {
            var row = new GameObject("Remember Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            var h = row.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 12; h.padding = new RectOffset(0, 0, 4, 4);
            h.childAlignment = TextAnchor.MiddleLeft;
            h.childControlWidth = h.childControlHeight = false;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            row.AddComponent<LayoutElement>().preferredHeight = 34;

            Image box = Panel("Box", row.transform, FieldEdge);
            box.sprite = Rounded(6); box.type = Image.Type.Sliced;
            ((RectTransform)box.transform).sizeDelta = new Vector2(24, 24);
            Image inner = Panel("Inner", box.transform, FieldFill);
            inner.sprite = Rounded(5); inner.type = Image.Type.Sliced;
            Stretch(inner.rectTransform, 1.5f, 1.5f);
            Image check = Panel("Check", inner.transform, Amber);
            check.sprite = Rounded(3); check.type = Image.Type.Sliced;
            Stretch(check.rectTransform, 4, 4);

            var toggle = box.gameObject.AddComponent<Toggle>();
            toggle.targetGraphic = inner;
            toggle.graphic = check;
            toggle.transition = Selectable.Transition.None;
            toggle.isOn = PlayerPrefs.HasKey("Dialog.LastUser");

            Text t = Label(row.transform, "Remember my username", 18, Muted, FontStyle.Normal);
            ((RectTransform)t.transform).sizeDelta = new Vector2(300, 26);
            return toggle;
        }

        Button BuildButton(Transform parent, out Text label)
        {
            Image bg = Panel("Submit", parent, Color.white);
            bg.sprite = Rounded(12); bg.type = Image.Type.Sliced;
            bg.gameObject.AddComponent<LayoutElement>().preferredHeight = 60;
            var b = bg.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            b.transition = Selectable.Transition.ColorTint;
            b.colors = new ColorBlock
            {
                normalColor = Amber,
                highlightedColor = AmberHover,
                pressedColor = AmberPressed,
                selectedColor = Amber,
                disabledColor = FieldEdge,
                colorMultiplier = 1f,
                fadeDuration = 0.1f
            };
            label = Label(bg.transform, "", 19, Espresso, FontStyle.Bold);
            label.alignment = TextAnchor.MiddleCenter;
            Stretch(label.rectTransform, 0, 0);
            return b;
        }

        void BuildExitButton(Transform parent)
        {
            Image edge = Panel("Exit Edge", parent, FieldEdge);
            edge.sprite = Rounded(12); edge.type = Image.Type.Sliced;
            edge.gameObject.AddComponent<LayoutElement>().preferredHeight = 48;

            Image bg = Panel("Exit", edge.transform, Color.white);
            bg.sprite = Rounded(11); bg.type = Image.Type.Sliced;
            Stretch(bg.rectTransform, 1.5f, 1.5f);

            var b = bg.gameObject.AddComponent<Button>();
            b.targetGraphic = bg;
            b.transition = Selectable.Transition.ColorTint;
            b.colors = new ColorBlock
            {
                normalColor = SecondaryFill,
                highlightedColor = SecondaryHover,
                pressedColor = SecondaryPressed,
                selectedColor = SecondaryHover,
                disabledColor = FieldFill,
                colorMultiplier = 1f,
                fadeDuration = 0.1f
            };
            b.onClick.AddListener(QuitApp);

            Text label = Label(bg.transform, Spaced("Exit"), 16, Muted, FontStyle.Bold);
            label.alignment = TextAnchor.MiddleCenter;
            Stretch(label.rectTransform, 0, 0);
        }

        void BuildSwitchRow(Transform parent)
        {
            var row = new GameObject("Switch Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            var h = row.GetComponent<HorizontalLayoutGroup>();
            h.spacing = 8; h.childAlignment = TextAnchor.MiddleCenter;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            row.AddComponent<LayoutElement>().preferredHeight = 34;

            switchPrompt = Label(row.transform, "", 18, Muted, FontStyle.Normal);
            switchPrompt.horizontalOverflow = HorizontalWrapMode.Overflow;
            // White text so the button's colour block sets the exact neon colours.
            switchLink = Label(row.transform, "", 18, Color.white, FontStyle.Bold);
            switchLink.horizontalOverflow = HorizontalWrapMode.Overflow;
            switchLink.raycastTarget = true;
            LinkButton(switchLink).onClick.AddListener(() => SetMode(!registerMode));
        }

        static Button LinkButton(Text link)
        {
            var btn = link.gameObject.AddComponent<Button>();
            btn.targetGraphic = link;
            btn.colors = new ColorBlock
            {
                normalColor = Neon,
                highlightedColor = NeonCore,
                pressedColor = NeonHaze,
                selectedColor = Neon,
                disabledColor = Dim,
                colorMultiplier = 1f,
                fadeDuration = 0.1f
            };
            return btn;
        }

        // ---------- Helpers ----------

        Text Label(Transform parent, string text, int size, Color color, FontStyle style, Font face = null)
        {
            var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = face != null ? face : sans; t.text = Lang.T(text); t.fontSize = size; t.color = color; t.fontStyle = style;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        static Image Panel(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = color;
            return img;
        }

        // A layer stretched behind a layout container's content, ignored by the layout.
        static Image Backing(Transform parent, string name, Sprite sprite, Color color, float inset)
        {
            Image img = Panel(name, parent, color);
            img.sprite = sprite; img.type = Image.Type.Sliced; img.raycastTarget = false;
            img.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Stretch(img.rectTransform, inset, inset);
            return img;
        }

        static Image Glow(string name, Transform parent, Vector2 anchor, Vector2 size)
        {
            Image img = Panel(name, parent, Color.clear);
            img.sprite = GlowSprite(); img.raycastTarget = false;
            var r = img.rectTransform;
            r.anchorMin = r.anchorMax = anchor;
            r.sizeDelta = size;
            return img;
        }

        // Two stacked outlines, a wide hazy one and a tight bright one, read as a neon tube.
        static void NeonOutline(Graphic g)
        {
            var haze = g.gameObject.AddComponent<Outline>();
            haze.effectColor = WithAlpha(NeonHaze, 0.14f);
            haze.effectDistance = new Vector2(4f, 4f);
            var tube = g.gameObject.AddComponent<Outline>();
            tube.effectColor = WithAlpha(Neon, 0.55f);
            tube.effectDistance = new Vector2(1.2f, 1.2f);
        }

        // Letter-spaced capitals, e.g. "Step inside" -> "S T E P   I N S I D E".
        static string Spaced(string s) => string.Join(" ", Lang.T(s).ToUpperInvariant().ToCharArray());

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }

        // A classic serif for the sign and headings, if the system has one.
        static Font LoadSerif(Font fallback)
        {
            string[] installed = Font.GetOSInstalledFontNames();
            foreach (string name in new[] { "Georgia", "Palatino Linotype", "Book Antiqua", "Cambria", "Times New Roman" })
                if (Array.IndexOf(installed, name) >= 0)
                    return Font.CreateDynamicFontFromOSFont(name, 48);
            return fallback;
        }

        static void Spacer(Transform parent, float height)
        {
            var go = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().preferredHeight = height;
        }

        static void Stretch(RectTransform r, float px, float py)
        {
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(px, py); r.offsetMax = new Vector2(-px, -py);
        }

        // ---------- Generated sprites (no assets needed) ----------

        // 9-sliceable rounded rectangle.
        static Sprite Rounded(int radius)
        {
            if (roundedCache.TryGetValue(radius, out Sprite cached)) return cached;
            int size = radius * 2 + 2;
            var tex = NewTexture(size, size);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(radius - (x + 0.5f), 0f, (x + 0.5f) - (size - radius));
                    float dy = Mathf.Max(radius - (y + 0.5f), 0f, (y + 0.5f) - (size - radius));
                    float a = Mathf.Clamp01(radius - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a));
                }
            tex.Apply();
            var s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                                  SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            roundedCache[radius] = s;
            return s;
        }

        // 9-sliceable rounded rectangle with a wide feathered edge, for drop shadows.
        static Sprite ShadowSprite()
        {
            if (shadowSprite != null) return shadowSprite;
            const int radius = 20, feather = 40, edge = radius + feather, size = edge * 2 + 2;
            var tex = NewTexture(size, size);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(edge - (x + 0.5f), 0f, (x + 0.5f) - (size - edge));
                    float dy = Mathf.Max(edge - (y + 0.5f), 0f, (y + 0.5f) - (size - edge));
                    float d = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float a = 1f - Mathf.Clamp01(d / feather);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a * a));
                }
            tex.Apply();
            shadowSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                                         SpriteMeshType.FullRect, new Vector4(edge, edge, edge, edge));
            return shadowSprite;
        }

        // Soft radial light falloff.
        static Sprite GlowSprite()
        {
            if (glowSprite != null) return glowSprite;
            glowSprite = RadialSprite(128, d => { float a = 1f - Mathf.Clamp01(d); return a * a * a; });
            return glowSprite;
        }

        // Transparent centre, darkening towards the corners.
        static Sprite VignetteSprite()
        {
            if (vignetteSprite != null) return vignetteSprite;
            vignetteSprite = RadialSprite(128, d => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1.45f, d)));
            return vignetteSprite;
        }

        // Darkens the left side behind the sign's text and fades out before the card.
        static Sprite SideShadeSprite()
        {
            if (sideShadeSprite != null) return sideShadeSprite;
            var tex = NewTexture(128, 1);
            for (int x = 0; x < 128; x++)
            {
                float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.2f, 0.62f, x / 127f));
                tex.SetPixel(x, 0, new Color(0f, 0f, 0f, 0.5f * a));
            }
            tex.Apply();
            sideShadeSprite = Sprite.Create(tex, new Rect(0, 0, 128, 1), new Vector2(0.5f, 0.5f));
            return sideShadeSprite;
        }

        // Crescent moon: a disc with an offset disc cut away, lit side facing left.
        static Sprite CrescentSprite()
        {
            if (crescentSprite != null) return crescentSprite;
            const int size = 256;
            var tex = NewTexture(size, size);
            Vector2 c = new Vector2(128f, 128f), cut = new Vector2(176f, 158f);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                    float disc = Mathf.Clamp01(118f - Vector2.Distance(p, c) + 0.5f);
                    float bite = Mathf.Clamp01(104f - Vector2.Distance(p, cut) + 0.5f);
                    tex.SetPixel(x, y, new Color(1, 1, 1, disc * (1f - bite)));
                }
            tex.Apply();
            crescentSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
            return crescentSprite;
        }

        static Sprite RadialSprite(int size, Func<float, float> alphaAtDistance)
        {
            var tex = NewTexture(size, size);
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = new Vector2((x + 0.5f - half) / half, (y + 0.5f - half) / half).magnitude;
                    tex.SetPixel(x, y, new Color(1, 1, 1, alphaAtDistance(d)));
                }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        static Sprite GradientSprite(Color top, Color bottom)
        {
            var tex = NewTexture(1, 128);
            for (int y = 0; y < 128; y++) tex.SetPixel(0, y, Color.Lerp(bottom, top, y / 127f));
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, 1, 128), new Vector2(0.5f, 0.5f));
        }

        static Texture2D NewTexture(int w, int h) =>
            new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
    }
}
