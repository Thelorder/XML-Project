using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace Dialog
{
    // Conversation window, rapport bar, interaction prompt and crosshair, styled to match
    // the Blue Moon bar interior (dark espresso wood, antique brass/amber lamp trim, warm
    // cream ink, leather crimson accents, and neon blue-to-amber rapport bar).
    // Runs early so the UI exists before DialogManager.Awake reports anything.
    [DefaultExecutionOrder(-100)]
    public class ChatUI : MonoBehaviour
    {
        // Blue Moon bar palette (matching CardParts, LoginUI, and Bar interior materials).
        static readonly Color PanelColor = new Color32(0x15, 0x0F, 0x0C, 246);
        static readonly Color RimColor = new Color32(0xF5, 0xA7, 0x42, 86);
        static readonly Color LogColor = new Color32(0x0C, 0x08, 0x06, 244);
        static readonly Color LogEdgeColor = new Color32(0x36, 0x2A, 0x22, 220);
        static readonly Color FieldColor = new Color32(0x0E, 0x0A, 0x08, 255);
        static readonly Color FieldEdgeColor = new Color32(0x3D, 0x31, 0x29, 255);

        static readonly Color AmberColor = new Color32(0xF5, 0xA7, 0x42, 255);
        static readonly Color AmberHover = new Color32(0xFF, 0xBE, 0x62, 255);
        static readonly Color AmberPressed = new Color32(0xD9, 0x89, 0x2A, 255);
        static readonly Color EspressoInk = new Color32(0x1E, 0x12, 0x07, 255);

        static readonly Color SecondaryFill = new Color32(0x28, 0x20, 0x1B, 255);

        static readonly Color CreamColor = new Color32(0xFA, 0xF3, 0xE8, 255);
        static readonly Color MutedColor = new Color32(0xCF, 0xC1, 0xB0, 255);
        static readonly Color DimColor = new Color32(0xA8, 0x9A, 0x8A, 255);
        static readonly Color PlaceholderColor = new Color32(0x96, 0x87, 0x79, 255);
        static readonly Color StatusColor = new Color32(0xD9, 0xAC, 0x73, 255);

        static readonly Color NpcBubbleColor = new Color32(0x22, 0x18, 0x12, 244);
        static readonly Color NpcAccentColor = new Color32(0xF5, 0xA7, 0x42, 255);
        static readonly Color PlayerBubbleColor = new Color32(0x1B, 0x14, 0x15, 244);
        static readonly Color PlayerAccentColor = new Color32(0xA8, 0x46, 0x3F, 255);
        static readonly Color NoteBubbleColor = new Color32(0x1D, 0x16, 0x11, 200);
        static readonly Color NoteAccentColor = new Color32(0x8C, 0x72, 0x54, 220);

        static readonly Color ColdColor = new Color32(0x52, 0xA8, 0xF2, 255);
        static readonly Color NeutralColor = new Color32(0xB5, 0xA5, 0x93, 255);
        static readonly Color WarmColor = new Color32(0xF5, 0xA7, 0x42, 255);
        static readonly Color PipOffColor = new Color32(0x36, 0x2A, 0x22, 210);
        static readonly Color PipOnColor = new Color32(0xD6, 0x3E, 0x38, 255);
        static readonly Color TickColor = new Color32(0xF5, 0xA7, 0x42, 140);

        static readonly Color VoiceOnFill = new Color32(0x2E, 0x21, 0x15, 255);
        static readonly Color VoiceOffFill = new Color32(0x1D, 0x16, 0x12, 255);

        static readonly Color DividerLineColor = new Color32(0xF5, 0xA7, 0x42, 72);
        static readonly Color DividerDiamondColor = new Color32(0xF5, 0xA7, 0x42, 180);
        static readonly Color ScrollHandleColor = new Color32(0xF5, 0xA7, 0x42, 95);
        static readonly Color ShadowColor = new Color(0f, 0f, 0f, 0.62f);

        // Rich-text speaker & *action* colours.
        const string NpcSpeakerHex = "FFCA6A";
        const string PlayerSpeakerHex = "E8DDD0";
        const string ActionColor = "CFC0AC";

        // Rapport points per second the bar moves while catching up with the real value.
        const float BarSpeed = 30f;
        const float FadeDuration = 0.18f;

        struct MessageRow
        {
            public GameObject Root;
            public Text Body;
        }

        static readonly Dictionary<int, Sprite> roundedCache = new Dictionary<int, Sprite>();
        static Sprite shadowSprite;
        static Sprite glowSprite;

        Font font;
        Font serifFont;
        GameObject chatPanel;
        CanvasGroup chatGroup;
        Text titleText;
        Text turnText;
        Text statusText;
        Text hintText;
        Text promptText;
        Text crosshair;
        Text noticeText;
        ScrollRect scroll;
        RectTransform logContent;
        InputField inputField;
        Image inputEdge;
        Button sendButton;
        // Record button and tone of voice; stays hidden without <Microphone> in settings.xml.
        public VoiceInput Voice { get; private set; }
        VoiceReading pendingVoice;
        // Switches the character's spoken voice on and off.
        Button voiceButton;
        Text voiceButtonText;
        Image voiceButtonImage;
        Image voiceButtonEdge;

        GameObject rapportPanel;
        CanvasGroup rapportGroup;
        RectTransform barFill;
        Image barFillImage;
        RectTransform coldTick;
        RectTransform warmTick;
        RectTransform pipRow;
        Image[] strikePips = new Image[0];
        float shownRapport;
        float panelFade;
        RapportHint rapportHint;

        ConversationSession session;
        // Between the session and this window: translates when the game is in Bulgarian.
        TranslatedChat chat;
        MessageRow lastPlayerRow;
        MessageRow streamingRow;
        string streamingText;
        string pendingText;
        bool confirmLeave;
        bool queuedSubmit;
        bool scrollToBottom;
        bool focusInput;

        void Awake()
        {
            Font fallback = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            font = LoadSans(fallback);
            serifFont = LoadSerif(font);
            EnsureEventSystem();
            BuildUI();
            chatPanel.SetActive(false);
            rapportPanel.SetActive(false);
            SetInteractPrompt(null);
            ShowNotice(null);
        }

        // ---------- Public API ----------

        public void SetInteractPrompt(string text)
        {
            promptText.text = text ?? "";
            promptText.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        // Short message at the top of the screen (loading, errors). null hides it.
        public void ShowNotice(string text)
        {
            noticeText.text = text ?? "";
            noticeText.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        // What the player sees of the conversation, and when: in Bulgarian a little later than the session.
        public TranslatedChat Chat => chat;

        // translator: null = the game is in English.
        public void Open(ConversationSession newSession, ITranslator translator = null)
        {
            session = newSession;
            chat = new TranslatedChat(session, translator);
            chat.ReplyStarted += OnNpcReplyStarted;
            chat.Token += OnNpcToken;
            chat.ReplyCompleted += OnNpcReplyCompleted;
            chat.ReplyFailed += OnReplyFailed;
            chat.TurnAnalyzed += OnTurnAnalyzed;
            chat.Ended += OnEnded;

            confirmLeave = false;
            queuedSubmit = false;
            foreach (Transform child in logContent)
                Destroy(child.gameObject);

            CharacterDefinition c = session.Character;
            titleText.text = Lang.T(c.Name);
            if (session.Scenario != null)
                AddNote($"{Lang.T(session.Scenario.Title)}. {Lang.T(session.Scenario.PlayerBrief)}");
            foreach (ChatMessage message in session.Transcript)
                AddLine(message.role, message.shown ?? message.content);

            SetUpRapportBar();
            panelFade = 0f;
            chatGroup.alpha = 0f;
            rapportGroup.alpha = 0f;
            chatPanel.SetActive(true);
            rapportPanel.SetActive(true);
            crosshair.gameObject.SetActive(false);
            SetInteractPrompt(null);
            inputField.text = "";
            if (inputEdge != null)
                inputEdge.color = FieldEdgeColor;
            SetStatus("");
            RefreshVoiceButton();
            Voice.Show(!Lang.IsBulgarian);
            RefreshState();
            // Next frame, so the E that opened the chat is not typed into the field.
            focusInput = true;
        }

        public void Close()
        {
            chat?.Close();
            chat = null;
            session = null;
            streamingRow = default;
            lastPlayerRow = default;
            panelFade = 0f;
            Voice.Clear();
            chatPanel.SetActive(false);
            rapportPanel.SetActive(false);
            crosshair.gameObject.SetActive(true);
        }

        // ---------- Frame loop ----------

        void Update()
        {
            if (session == null)
                return;

            float dt = Time.unscaledDeltaTime;
            if (panelFade < 1f)
            {
                panelFade = Mathf.MoveTowards(panelFade, 1f, dt / FadeDuration);
                chatGroup.alpha = panelFade;
                rapportGroup.alpha = panelFade;
            }

            if (inputEdge != null && inputField != null)
                inputEdge.color = Color.Lerp(inputEdge.color, inputField.isFocused ? AmberColor : FieldEdgeColor, dt * 14f);

            if (focusInput)
            {
                focusInput = false;
                FocusInput();
            }

            UpdateRapportBar();

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
                TryLeave();
        }

        void LateUpdate()
        {
            if (!scrollToBottom)
                return;
            scrollToBottom = false;
            Canvas.ForceUpdateCanvases();
            scroll.verticalNormalizedPosition = 0f;
        }

        // ---------- Conversation flow ----------

        void Submit()
        {
            if (session == null || session.IsOver || session.IsActorBusy || chat.IsBusy || Voice.IsBusy)
                return;

            string text = inputField.text.Trim();
            if (text.Length == 0)
            {
                FocusInput();
                return;
            }

            // The analyzer is still labelling the previous message: send as soon as it is done.
            if (session.IsAnalyzing)
            {
                queuedSubmit = true;
                return;
            }

            confirmLeave = false;
            pendingText = text;
            pendingVoice = Voice.Reading != null && Voice.Reading.StillFits(text) ? Voice.Reading : null;
            // Add the player's line first: Send raises ReplyStarted before it
            // returns, and that adds the character's "..." line below whatever is last.
            lastPlayerRow = AddLine("user", text);
            if (!chat.Send(text, pendingVoice))
            {
                Destroy(lastPlayerRow.Root);
                lastPlayerRow = default;
                return;
            }
            inputField.text = "";
            Voice.Clear();
            RefreshState();
        }

        // Spoken words go where typed ones go, so the player can correct them before sending.
        void OnVoiceHeard(string text)
        {
            string typed = inputField.text.Trim();
            inputField.text = typed.Length > 0 ? typed + " " + text : text;
            FocusInput();
            StartCoroutine(CursorToEnd());
        }

        // Focusing selects everything, and that only happens at the end of the frame.
        System.Collections.IEnumerator CursorToEnd()
        {
            yield return null;
            inputField.MoveTextEnd(false);
        }

        void OnNpcReplyStarted()
        {
            streamingText = "";
            streamingRow = AddLine("assistant", "...");
            SetStatus(Lang.F($"{session.Character.Name} is thinking..."));
            RefreshState();
        }

        void OnNpcToken(string token)
        {
            if (streamingRow.Body == null)
                return;
            streamingText += token;
            streamingRow.Body.text = FormatLine("assistant", streamingText);
            scrollToBottom = true;
        }

        void OnNpcReplyCompleted(string reply)
        {
            if (streamingRow.Body != null)
                streamingRow.Body.text = FormatLine("assistant", reply);
            streamingRow = default;
            scrollToBottom = true;
            SetStatus(session.SaidGoodbye && session.ReachedMinTurns && !session.IsOver ? Lang.T("Press Esc to finish, or keep talking.") : "");
            RefreshVoiceButton();
            RefreshState();
            FocusInput();
        }

        void OnReplyFailed(string error)
        {
            if (streamingRow.Root != null)
                Destroy(streamingRow.Root);
            if (lastPlayerRow.Root != null)
                Destroy(lastPlayerRow.Root);
            streamingRow = default;
            lastPlayerRow = default;
            // Give the message back so the player can resend it.
            inputField.text = pendingText;
            Voice.Restore(pendingVoice);
            SetStatus(Lang.F($"Could not get a reply: {error}"));
            Debug.LogError("[Dialog] Actor LLM error: " + error);
            RefreshState();
            FocusInput();
        }

        void OnTurnAnalyzed(TurnAnalysis turn)
        {
            if (!turn.Failed)
            {
                string found = string.Join(", ", turn.Breakdown);
                // Summary on the first line (what the Console list shows), raw JSON below it.
                Debug.Log($"[Analyzer] turn {turn.Turn}: {(found.Length > 0 ? found : "nothing")} -> rapport {turn.RapportAfter:0} ({turn.RapportDelta:+0;-0;0})\n" +
                          $"Player: {turn.PlayerMessage}\n{turn.RawJson}");
            }
            UpdateStrikePips();
            RefreshState();

            if (queuedSubmit)
            {
                queuedSubmit = false;
                Submit();
            }
        }

        void OnEnded(string reason)
        {
            queuedSubmit = false;
            string name = session.Character.Name;
            SetStatus(reason == ConversationSession.EndBoundaryStrikes || reason == ConversationSession.EndRapportLost
                ? Lang.F($"{name} has ended the conversation. Press Esc to close.")
                : Lang.T("The conversation has ended. Press Esc to close."));
            RefreshState();
        }

        void TryLeave()
        {
            if (session.IsOver || session.ReachedMinTurns || confirmLeave)
            {
                string reason = session.IsOver ? session.EndReason
                    : session.ReachedMinTurns ? "player_ended" : "player_left_early";
                DialogManager.Instance.EndConversation(reason);
                return;
            }

            confirmLeave = true;
            SetStatus(Lang.F($"Leaving now ends the conversation early (minimum {session.Character.Rules.MinTurns} turns). Press Esc again to leave."));
        }

        void RefreshState()
        {
            CharacterDefinition c = session.Character;
            turnText.text = Lang.F($"Turn {session.PlayerTurns} / {c.Rules.MaxTurns}") +
                (session.ReachedMinTurns ? "" : "   ·   " + Lang.F($"at least {c.Rules.MinTurns} before leaving")) +
                $"   ·   {Lang.T(c.Difficulty)}";

            // Typing is allowed while the analyzer works; sending waits for it (queuedSubmit).
            bool canType = !session.IsOver && !session.IsActorBusy && !chat.IsBusy;
            inputField.interactable = canType;
            sendButton.interactable = canType;
            Voice.SetAvailable(canType);
            hintText.text = Lang.T(session.IsOver ? "Esc  close" : "Enter  send      Esc  leave");
        }

        void SetStatus(string text)
        {
            statusText.text = text ?? "";
            statusText.gameObject.SetActive(!string.IsNullOrEmpty(text));
        }

        void FocusInput()
        {
            if (!inputField.interactable)
                return;
            EventSystem.current?.SetSelectedGameObject(inputField.gameObject);
            inputField.ActivateInputField();
        }

        void ToggleVoiceMute()
        {
            DialogSpeech speech = DialogManager.Instance?.Speech;
            if (speech == null)
                return;
            speech.Muted = !speech.Muted;
            RefreshVoiceButton();
            FocusInput();
        }

        void RefreshVoiceButton()
        {
            if (voiceButton == null)
                return;
            DialogSpeech speech = DialogManager.Instance?.Speech;
            bool available = speech != null && speech.IsEnabled && !Lang.IsBulgarian;
            voiceButton.gameObject.SetActive(available);
            if (!available)
                return;
            bool on = !speech.Muted;
            voiceButtonText.text = on ? "Voice: On" : "Voice: Off";
            voiceButtonText.color = on ? AmberColor : DimColor;
            voiceButtonImage.color = on ? VoiceOnFill : VoiceOffFill;
            voiceButtonEdge.color = on ? AmberColor : FieldEdgeColor;
        }

        MessageRow AddLine(string role, string content)
        {
            bool isUser = role == "user";
            Image bubble = CreateRoundedPanel("Message", logContent, isUser ? PlayerBubbleColor : NpcBubbleColor, 10, false);
            var layout = bubble.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(15, 13, 10, 10);
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Image bar = CreateRoundedPanel("Accent", bubble.transform, isUser ? PlayerAccentColor : NpcAccentColor, 2, false);
            bar.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            RectTransform barRect = bar.rectTransform;
            barRect.anchorMin = new Vector2(0f, 0f);
            barRect.anchorMax = new Vector2(0f, 1f);
            barRect.offsetMin = new Vector2(4f, 6f);
            barRect.offsetMax = new Vector2(7f, -6f);

            Text body = CreateText("Body", bubble.transform, 23, CreamColor);
            body.supportRichText = true;
            body.lineSpacing = 1.15f;
            body.text = FormatLine(role, content);
            scrollToBottom = true;
            return new MessageRow { Root = bubble.gameObject, Body = body };
        }

        // Scene-setting text for the player, not part of the conversation.
        void AddNote(string text)
        {
            Image card = CreateRoundedPanel("Note", logContent, NoteBubbleColor, 9, false);
            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(13, 12, 7, 7);
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Image bar = CreateRoundedPanel("Accent", card.transform, NoteAccentColor, 1, false);
            bar.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            RectTransform barRect = bar.rectTransform;
            barRect.anchorMin = new Vector2(0f, 0f);
            barRect.anchorMax = new Vector2(0f, 1f);
            barRect.offsetMin = new Vector2(4f, 6f);
            barRect.offsetMax = new Vector2(6f, -6f);

            Text note = CreateText("Text", card.transform, 20, MutedColor);
            note.fontStyle = FontStyle.Italic;
            note.lineSpacing = 1.15f;
            note.text = text;
        }

        // *Actions* are shown in muted italics, without the stars.
        string FormatLine(string role, string content)
        {
            bool isUser = role == "user";
            string speaker = Lang.T(isUser ? "You" : session.Character.Name);
            string speakerHex = isUser ? PlayerSpeakerHex : NpcSpeakerHex;
            // Break up '<' so the player can't inject rich-text tags.
            string text = string.Join(" ", ActionText.Split(content).Select(p =>
            {
                string safe = p.Text.Trim().Replace("<", "<\u200B");
                return p.IsAction ? $"<i><color=#{ActionColor}>{safe}</color></i>" : safe;
            }));
            return $"<color=#{speakerHex}><b>{speaker}</b></color>\n{text}";
        }

        void OnInputEndEdit(string _)
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame))
                Submit();
        }

        // ---------- Rapport bar ----------

        void SetUpRapportBar()
        {
            RapportRules rules = session.Character.Rapport;
            shownRapport = session.Rapport.Value;
            SetTick(coldTick, rules.ColdBelow);
            SetTick(warmTick, rules.WarmAbove);

            foreach (Transform child in pipRow)
                Destroy(child.gameObject);
            strikePips = new Image[session.Rapport.MaxStrikes];
            for (int i = 0; i < strikePips.Length; i++)
            {
                strikePips[i] = CreateRoundedPanel("Strike", pipRow, PipOffColor, 3, false);
                var elem = strikePips[i].gameObject.AddComponent<LayoutElement>();
                elem.preferredWidth = 11;
                elem.preferredHeight = 11;
            }
            UpdateStrikePips();
            UpdateRapportBar();
            rapportHint.SetUp(session);
        }

        // Eases the bar towards the real value, like a chess evaluation bar settling.
        void UpdateRapportBar()
        {
            shownRapport = Mathf.MoveTowards(shownRapport, session.Rapport.Value, BarSpeed * Time.deltaTime);
            float t = shownRapport / 100f;
            barFill.anchorMax = new Vector2(1f, t);
            barFillImage.color = t < 0.5f
                ? Color.Lerp(ColdColor, NeutralColor, t * 2f)
                : Color.Lerp(NeutralColor, WarmColor, (t - 0.5f) * 2f);
        }

        void UpdateStrikePips()
        {
            for (int i = 0; i < strikePips.Length; i++)
                strikePips[i].color = i < session.Rapport.Strikes ? PipOnColor : PipOffColor;
        }

        static void SetTick(RectTransform tick, float value)
        {
            tick.anchorMin = new Vector2(0f, value / 100f);
            tick.anchorMax = new Vector2(1f, value / 100f);
        }

        // ---------- UI construction ----------

        void EnsureEventSystem()
        {
            if (FindAnyObjectByType<EventSystem>() != null)
                return;
            var go = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            go.transform.SetParent(transform, false);
        }

        void BuildUI()
        {
            var canvasGo = new GameObject("Dialog Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;
            canvas.pixelPerfect = true;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            RectTransform root = canvasGo.GetComponent<RectTransform>();

            crosshair = CreateText("Crosshair", root, 28, new Color32(0xF3, 0xE7, 0xD6, 175));
            crosshair.text = "+";
            crosshair.alignment = TextAnchor.MiddleCenter;
            Place(crosshair.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(40, 40));

            promptText = CreateText("Interact Prompt", root, 26, CreamColor);
            promptText.alignment = TextAnchor.MiddleCenter;
            var promptShadow = promptText.gameObject.AddComponent<Shadow>();
            promptShadow.effectColor = new Color(0.08f, 0.04f, 0.02f, 0.85f);
            promptShadow.effectDistance = new Vector2(2, -2);
            Place(promptText.rectTransform, new Vector2(0.5f, 0.4f), new Vector2(0.5f, 0.4f), new Vector2(700, 50));

            noticeText = CreateText("Notice", root, 21, AmberColor);
            noticeText.alignment = TextAnchor.MiddleCenter;
            var noticeShadow = noticeText.gameObject.AddComponent<Shadow>();
            noticeShadow.effectColor = new Color(0.08f, 0.04f, 0.02f, 0.85f);
            noticeShadow.effectDistance = new Vector2(2, -2);
            Place(noticeText.rectTransform, new Vector2(0.5f, 0.95f), new Vector2(0.5f, 0.95f), new Vector2(1200, 40));

            BuildChatPanel(root);
            BuildRapportBar(root);
        }

        // Slim vertical bar docked left of the compact chat card: neon-blue-to-amber fill = rapport,
        // brass ticks = cold/warm thresholds, crimson pips underneath = boundary strikes.
        void BuildRapportBar(RectTransform root)
        {
            Image hit = CreatePanel("Rapport", root, Color.clear);
            hit.raycastTarget = true;
            rapportPanel = hit.gameObject;
            rapportGroup = rapportPanel.AddComponent<CanvasGroup>();
            RectTransform panel = rapportPanel.GetComponent<RectTransform>();
            panel.anchorMin = new Vector2(0.594f, 0.075f);
            panel.anchorMax = new Vector2(0.625f, 0.890f);
            panel.offsetMin = panel.offsetMax = Vector2.zero;

            Image shadow = Backing(panel, "Shadow", ShadowSprite(), ShadowColor, 0f);
            shadow.rectTransform.offsetMin = new Vector2(-20, -28);
            shadow.rectTransform.offsetMax = new Vector2(20, 12);
            Backing(panel, "Rim", Rounded(14), RimColor, 0f);
            Backing(panel, "Fill", Rounded(13), PanelColor, 1.5f);

            Image track = CreateRoundedPanel("Track", panel, LogColor, 6, false);
            RectTransform trackRect = track.rectTransform;
            trackRect.anchorMin = new Vector2(0.30f, 0f);
            trackRect.anchorMax = new Vector2(0.70f, 1f);
            trackRect.offsetMin = new Vector2(0, 84);
            trackRect.offsetMax = new Vector2(0, -16);

            barFillImage = CreateRoundedPanel("Fill", trackRect, NeutralColor, 5, false);
            barFill = barFillImage.rectTransform;
            barFill.anchorMin = Vector2.zero;
            barFill.anchorMax = new Vector2(1f, 0.5f);
            barFill.offsetMin = barFill.offsetMax = Vector2.zero;

            Image coldImg = CreatePanel("Cold Tick", trackRect, TickColor);
            coldImg.raycastTarget = false;
            coldTick = coldImg.rectTransform;
            coldTick.sizeDelta = new Vector2(14, 2);
            Image warmImg = CreatePanel("Warm Tick", trackRect, TickColor);
            warmImg.raycastTarget = false;
            warmTick = warmImg.rectTransform;
            warmTick.sizeDelta = new Vector2(14, 2);

            var pips = new GameObject("Strikes", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            pipRow = pips.GetComponent<RectTransform>();
            pipRow.SetParent(panel, false);
            pipRow.anchorMin = new Vector2(0f, 0f);
            pipRow.anchorMax = new Vector2(1f, 0f);
            pipRow.pivot = new Vector2(0.5f, 0f);
            pipRow.sizeDelta = new Vector2(0, 14);
            pipRow.anchoredPosition = new Vector2(0, 50);
            var pipLayout = pips.GetComponent<HorizontalLayoutGroup>();
            pipLayout.spacing = 5;
            pipLayout.childAlignment = TextAnchor.MiddleCenter;
            pipLayout.childControlWidth = pipLayout.childControlHeight = true;
            pipLayout.childForceExpandWidth = false;

            Text label = CreateText("Label", panel, 15, MutedColor);
            FixedText.Set(label, "Rapport");
            label.alignment = TextAnchor.MiddleCenter;
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = new Vector2(0f, 0f);
            labelRect.anchorMax = new Vector2(1f, 0f);
            labelRect.pivot = new Vector2(0.5f, 0f);
            labelRect.sizeDelta = new Vector2(0, 22);
            labelRect.anchoredPosition = new Vector2(0, 22);
            rapportHint = rapportPanel.AddComponent<RapportHint>();
        }

        void BuildChatPanel(RectTransform root)
        {
            Image hit = CreatePanel("Chat Panel", root, Color.clear);
            hit.raycastTarget = true;
            chatPanel = hit.gameObject;
            chatGroup = chatPanel.AddComponent<CanvasGroup>();
            RectTransform panel = chatPanel.GetComponent<RectTransform>();
            panel.anchorMin = new Vector2(0.634f, 0.075f);
            panel.anchorMax = new Vector2(0.975f, 0.890f);
            panel.offsetMin = panel.offsetMax = Vector2.zero;

            var layout = chatPanel.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(20, 20, 16, 14);
            layout.spacing = 8;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            // Backing layers outside the layout: feathered shadow behind brass rim, dark mahogany fill, warm top lamp glow.
            Image shadow = Backing(panel, "Shadow", ShadowSprite(), ShadowColor, 0f);
            shadow.rectTransform.offsetMin = new Vector2(-26, -34);
            shadow.rectTransform.offsetMax = new Vector2(26, 16);
            Backing(panel, "Rim", Rounded(16), RimColor, 0f);
            Backing(panel, "Fill", Rounded(15), PanelColor, 1.5f);

            Image lampGlow = CreatePanel("Lamp Glow", panel, WithAlpha(AmberColor, 0.085f));
            lampGlow.sprite = GlowSprite();
            lampGlow.raycastTarget = false;
            lampGlow.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            RectTransform glowRect = lampGlow.rectTransform;
            glowRect.anchorMin = glowRect.anchorMax = new Vector2(0.5f, 1f);
            glowRect.pivot = new Vector2(0.5f, 1f);
            glowRect.anchoredPosition = Vector2.zero;
            glowRect.sizeDelta = new Vector2(560f, 190f);

            // Header row: serif character name + compact Voice pill.
            var header = new GameObject("Header", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            header.transform.SetParent(panel, false);
            var headerLayout = header.GetComponent<HorizontalLayoutGroup>();
            headerLayout.spacing = 10;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;

            titleText = CreateText("Title", header.transform, 34, CreamColor, serifFont);
            titleText.fontStyle = FontStyle.Bold;
            var titleShadow = titleText.gameObject.AddComponent<Shadow>();
            titleShadow.effectColor = new Color(0f, 0f, 0f, 0.5f);
            titleShadow.effectDistance = new Vector2(1.5f, -1.5f);
            titleText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;

            BuildVoicePill(header.transform);

            turnText = CreateText("Turns", panel, 18, MutedColor);

            BuildDivider(panel);

            // Recessed scrolling message log well.
            Image logFrame = CreateRoundedPanel("Log Frame", panel, LogEdgeColor, 12, false);
            logFrame.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;

            Image logBg = CreateRoundedPanel("Log", logFrame.transform, LogColor, 11, true);
            Stretch(logBg.rectTransform, 1.5f, 1.5f);
            logBg.gameObject.AddComponent<RectMask2D>();
            scroll = logBg.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30;
            scroll.viewport = logBg.rectTransform;

            var contentGo = new GameObject("Content", typeof(RectTransform));
            logContent = contentGo.GetComponent<RectTransform>();
            logContent.SetParent(logBg.transform, false);
            logContent.anchorMin = new Vector2(0, 1);
            logContent.anchorMax = new Vector2(1, 1);
            logContent.pivot = new Vector2(0.5f, 1);
            logContent.offsetMin = logContent.offsetMax = Vector2.zero;
            var contentLayout = contentGo.AddComponent<VerticalLayoutGroup>();
            contentLayout.padding = new RectOffset(12, 16, 12, 12);
            contentLayout.spacing = 10;
            contentLayout.childControlWidth = contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = true;
            contentLayout.childForceExpandHeight = false;
            contentGo.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = logContent;

            scroll.verticalScrollbar = BuildScrollbar(logFrame.transform);
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

            statusText = CreateText("Status", panel, 18, StatusColor);
            statusText.fontStyle = FontStyle.Italic;
            statusText.gameObject.SetActive(false);

            // Compact input row: focus-lit text field + amber Send button + optional VoiceInput.
            var row = new GameObject("Input Row", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(panel, false);
            var rowSize = row.AddComponent<LayoutElement>();
            rowSize.preferredHeight = 92;
            rowSize.flexibleHeight = 0;
            var rowLayout = row.GetComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 8;
            rowLayout.childControlWidth = rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            inputField = CreateInputField(row.transform);
            inputField.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
            sendButton = CreatePrimaryButton(row.transform, "Send");
            FixedText.Set(sendButton.GetComponentInChildren<Text>(), "Send");
            sendButton.gameObject.AddComponent<LayoutElement>().preferredWidth = 104;
            sendButton.onClick.AddListener(Submit);
            Voice = gameObject.AddComponent<VoiceInput>();
            Voice.Build(row.transform, CreateSecondaryButton);
            Voice.Heard += OnVoiceHeard;
            Voice.Status += SetStatus;

            hintText = CreateText("Hint", panel, 17, DimColor);
            hintText.alignment = TextAnchor.MiddleRight;
        }

        void BuildVoicePill(Transform parent)
        {
            voiceButtonEdge = CreateRoundedPanel("Voice Edge", parent, AmberColor, 18, true);
            var edgeLayout = voiceButtonEdge.gameObject.AddComponent<LayoutElement>();
            edgeLayout.preferredWidth = 124;
            edgeLayout.preferredHeight = 36;

            voiceButtonImage = CreateRoundedPanel("Fill", voiceButtonEdge.transform, VoiceOnFill, 17, false);
            Stretch(voiceButtonImage.rectTransform, 1.5f, 1.5f);

            voiceButton = voiceButtonEdge.gameObject.AddComponent<Button>();
            voiceButton.targetGraphic = voiceButtonEdge;
            voiceButton.transition = Selectable.Transition.ColorTint;
            voiceButton.colors = new ColorBlock
            {
                normalColor = Color.white,
                highlightedColor = new Color(1.18f, 1.12f, 1.05f, 1f),
                pressedColor = new Color(0.84f, 0.8f, 0.75f, 1f),
                selectedColor = Color.white,
                disabledColor = new Color(0.6f, 0.6f, 0.6f, 0.6f),
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            voiceButtonText = CreateText("Label", voiceButtonImage.transform, 18, AmberColor);
            voiceButtonText.text = "Voice: On";
            voiceButtonText.fontStyle = FontStyle.Bold;
            voiceButtonText.alignment = TextAnchor.MiddleCenter;
            Stretch(voiceButtonText.rectTransform, 0, 0);
            voiceButton.onClick.AddListener(ToggleVoiceMute);
        }

        void BuildDivider(Transform parent)
        {
            var holder = new GameObject("Divider", typeof(RectTransform), typeof(LayoutElement));
            holder.transform.SetParent(parent, false);
            holder.GetComponent<LayoutElement>().preferredHeight = 8;

            Image line = CreatePanel("Line", holder.transform, DividerLineColor);
            line.raycastTarget = false;
            RectTransform lineRect = line.rectTransform;
            lineRect.anchorMin = new Vector2(0f, 0.5f);
            lineRect.anchorMax = new Vector2(1f, 0.5f);
            lineRect.offsetMin = new Vector2(0f, -0.5f);
            lineRect.offsetMax = new Vector2(0f, 0.5f);

            Image diamond = CreatePanel("Diamond", holder.transform, DividerDiamondColor);
            diamond.raycastTarget = false;
            RectTransform dRect = diamond.rectTransform;
            dRect.anchorMin = dRect.anchorMax = new Vector2(0.5f, 0.5f);
            dRect.sizeDelta = new Vector2(5f, 5f);
            dRect.localRotation = Quaternion.Euler(0f, 0f, 45f);
        }

        Scrollbar BuildScrollbar(Transform parent)
        {
            var go = new GameObject("Scrollbar", typeof(RectTransform), typeof(Scrollbar));
            go.transform.SetParent(parent, false);
            RectTransform rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(1f, 0f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.offsetMin = new Vector2(-9f, 8f);
            rect.offsetMax = new Vector2(-4f, -8f);

            var area = new GameObject("Sliding Area", typeof(RectTransform));
            area.transform.SetParent(go.transform, false);
            Stretch(area.GetComponent<RectTransform>(), 0f, 0f);

            Image handle = CreateRoundedPanel("Handle", area.transform, ScrollHandleColor, 3, true);
            Stretch(handle.rectTransform, 0f, 0f);

            var sb = go.GetComponent<Scrollbar>();
            sb.direction = Scrollbar.Direction.BottomToTop;
            sb.handleRect = handle.rectTransform;
            sb.targetGraphic = handle;
            return sb;
        }

        InputField CreateInputField(Transform parent)
        {
            inputEdge = CreateRoundedPanel("Input Edge", parent, FieldEdgeColor, 10, true);
            Image bg = CreateRoundedPanel("Input", inputEdge.transform, FieldColor, 9, true);
            Stretch(bg.rectTransform, 1.5f, 1.5f);

            var field = inputEdge.gameObject.AddComponent<InputField>();
            field.targetGraphic = bg;
            field.transition = Selectable.Transition.None;

            Text placeholder = CreateText("Placeholder", bg.transform, 22, PlaceholderColor);
            FixedText.Set(placeholder, "Say something...   *put actions between stars*");
            placeholder.fontStyle = FontStyle.Italic;
            Stretch(placeholder.rectTransform, 14, 10);

            Text text = CreateText("Text", bg.transform, 22, CreamColor);
            text.supportRichText = false;
            Stretch(text.rectTransform, 14, 10);

            field.textComponent = text;
            field.placeholder = placeholder;
            field.lineType = InputField.LineType.MultiLineSubmit;
            field.characterLimit = 500;
            field.customCaretColor = true;
            field.caretColor = AmberColor;
            field.caretWidth = 2;
            field.selectionColor = WithAlpha(AmberColor, 0.35f);
            field.onEndEdit.AddListener(OnInputEndEdit);
            return field;
        }

        Button CreatePrimaryButton(Transform parent, string label)
        {
            Image bg = CreateRoundedPanel("Button " + label, parent, Color.white, 10, true);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.transition = Selectable.Transition.ColorTint;
            button.colors = new ColorBlock
            {
                normalColor = AmberColor,
                highlightedColor = AmberHover,
                pressedColor = AmberPressed,
                selectedColor = AmberColor,
                disabledColor = FieldEdgeColor,
                colorMultiplier = 1f,
                fadeDuration = 0.08f
            };
            Text text = CreateText("Label", bg.transform, 20, EspressoInk);
            text.text = label;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0, 0);
            return button;
        }

        // Uses white-based ColorTint so external callers (like VoiceInput) can recolor Image.color directly
        // without multiplying it dark against SecondaryFill.
        Button CreateSecondaryButton(Transform parent, string label)
        {
            Image bg = CreateRoundedPanel("Button " + label, parent, SecondaryFill, 10, true);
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
            Text text = CreateText("Label", bg.transform, 18, CreamColor);
            text.text = label;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0, 0);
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

        Image CreateRoundedPanel(string name, Transform parent, Color color, int radius, bool raycastTarget)
        {
            Image image = CreatePanel(name, parent, color);
            image.sprite = Rounded(radius);
            image.type = Image.Type.Sliced;
            image.raycastTarget = raycastTarget;
            return image;
        }

        Image Backing(Transform parent, string name, Sprite sprite, Color color, float inset)
        {
            Image img = CreatePanel(name, parent, color);
            img.sprite = sprite;
            img.type = Image.Type.Sliced;
            img.raycastTarget = false;
            img.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Stretch(img.rectTransform, inset, inset);
            return img;
        }

        Text CreateText(string name, Transform parent, int size, Color color, Font face = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = face != null ? face : font;
            text.fontSize = size;
            text.color = color;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        static Color WithAlpha(Color c, float a) { c.a = a; return c; }

        static Font LoadSans(Font fallback)
        {
            string[] installed = Font.GetOSInstalledFontNames();
            foreach (string name in new[] { "Segoe UI", "Calibri", "Verdana", "Arial" })
                if (Array.IndexOf(installed, name) >= 0)
                    return Font.CreateDynamicFontFromOSFont(name, 36);
            return fallback;
        }

        static Font LoadSerif(Font fallback)
        {
            string[] installed = Font.GetOSInstalledFontNames();
            foreach (string name in new[] { "Georgia", "Palatino Linotype", "Book Antiqua", "Cambria", "Times New Roman" })
                if (Array.IndexOf(installed, name) >= 0)
                    return Font.CreateDynamicFontFromOSFont(name, 48);
            return fallback;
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

        // ---------- Procedural sprites (no external assets needed) ----------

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

        static Sprite ShadowSprite()
        {
            if (shadowSprite != null) return shadowSprite;
            const int radius = 16, feather = 28, edge = radius + feather, size = edge * 2 + 2;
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

        static Sprite GlowSprite()
        {
            if (glowSprite != null) return glowSprite;
            const int size = 128;
            var tex = NewTexture(size, size);
            float half = size * 0.5f;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float d = new Vector2((x + 0.5f - half) / half, (y + 0.5f - half) / half).magnitude;
                    float a = 1f - Mathf.Clamp01(d);
                    tex.SetPixel(x, y, new Color(1, 1, 1, a * a * a));
                }
            tex.Apply();
            glowSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
            return glowSprite;
        }

        static Texture2D NewTexture(int w, int h) =>
            new Texture2D(w, h, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
    }
}
