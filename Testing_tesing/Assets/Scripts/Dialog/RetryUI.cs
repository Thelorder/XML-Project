using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Opens on top of the report: the player says one of their lines differently and sees the character's new
    // reply and the new labels next to the old ones. As often as they like; every attempt starts from the
    // same moment in the conversation (ConversationTape). Nothing of it is scored, saved or remembered.
    public class RetryUI : MonoBehaviour
    {
        static readonly Color BackdropColor = new Color(0f, 0f, 0f, 0.72f);
        static readonly Color ColumnColor = new Color32(0x0F, 0x0B, 0x09, 255);
        static readonly Color FieldColor = new Color32(0x33, 0x29, 0x22, 255);
        static readonly Color DarkColor = new Color32(0x1E, 0x12, 0x07, 255);
        static readonly Color NpcColor = new Color(1f, 0.86f, 0.55f);

        // Why an attempt is closed; never saved.
        const string Practice = "practice";

        public bool IsOpen => root != null && root.gameObject.activeSelf;
        // Record button, as in the chat; hidden without <Microphone> in settings.xml.
        public VoiceInput Voice { get; private set; }

        RectTransform root;
        Text title;
        Text about;
        Text situation;
        Text before;
        Text now;
        ScrollRect nowScroll;
        Text verdict;
        Text status;
        InputField input;
        Button send;

        GameData data;
        ConversationTape tape;
        SessionReport report;
        TurnRecord old;
        ITranslator translator;
        DialogSpeech speech;
        Action onClosed;
        int shownFrame;
        bool focus;

        // The running attempt.
        ConversationSession session;
        TranslatedChat chat;
        string said;
        VoiceReading saidVoice;
        string reply;

        void Awake()
        {
            BuildUI();
            root.gameObject.SetActive(false);
        }

        // translator: null = English. speech: null = no voices.
        public void Show(GameData gameData, ConversationTape recorded, SessionReport of, TurnRecord turn, ITranslator language, DialogSpeech voices, Action closed)
        {
            data = gameData;
            tape = recorded;
            report = of;
            old = turn;
            translator = language;
            speech = voices;
            onClosed = closed;
            shownFrame = Time.frameCount;

            string name = report.CharacterName;
            title.text = Lang.T("Say it differently");
            about.text = Lang.F($"Only practice: your score and what {name} remembers stay as they are.");
            ChatMessage last = tape.Session.Transcript[old.Line - 2];
            situation.text = $"<color=#{ColorUtility.ToHtmlStringRGB(MutedColor)}>{Lang.F($"{name} had just said:")}</color>\n{ReportUI.WithActions(last.shown ?? last.content)}";
            before.text = Describe(old.PlayerShown ?? old.Player, old.NpcShown ?? report.ForPlayer(old.Npc), old);
            now.text = $"<color=#{ColorUtility.ToHtmlStringRGB(MutedColor)}>{Lang.T("Type your new line below.")}</color>";
            verdict.text = "";
            status.text = "";
            input.text = "";
            root.gameObject.SetActive(true);
            Voice.Show(!Lang.IsBulgarian);
            Refresh();
            focus = true;
        }

        void Update()
        {
            if (!IsOpen)
                return;
            if (focus)
            {
                focus = false;
                Focus();
            }
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame && Time.frameCount > shownFrame + 1)
                Close();
        }

        void OnDestroy() => StopAttempt();

        void Close()
        {
            StopAttempt();
            speech?.StopAndDetach();
            Voice.Clear();
            root.gameObject.SetActive(false);
            onClosed();
        }

        // ---------- one attempt ----------

        bool IsBusy => session != null && (session.IsActorBusy || session.IsAnalyzing || chat.IsBusy);

        void Submit()
        {
            string text = input.text.Trim();
            if (IsBusy || Voice.IsBusy)
                return;
            if (text.Length == 0)
            {
                Focus();
                return;
            }
            StopAttempt();
            session = tape.Rewind(old.Number);
            if (session == null)
            {
                status.text = Lang.T("This line cannot be repeated.");
                return;
            }
            said = text;
            saidVoice = Voice.Reading != null && Voice.Reading.StillFits(text) ? Voice.Reading : null;
            reply = null;
            chat = new TranslatedChat(session, translator);
            chat.Token += token => ShowReply(reply + token);
            chat.ReplyCompleted += ShowReply;
            chat.ReplyFailed += OnFailed;
            chat.TurnAnalyzed += _ => OnAnalyzed();
            speech?.Attach(session);
            verdict.text = "";
            status.text = Lang.F($"{report.CharacterName} is thinking...");
            ShowReply(null);
            if (chat.Send(text, saidVoice))
                Voice.Clear();
            else
                OnFailed("the conversation is not ready");
            Refresh();
        }

        void ShowReply(string text)
        {
            if (string.IsNullOrEmpty(reply) && !string.IsNullOrEmpty(text))
                status.text = "";
            reply = text;
            now.text = Describe(said, string.IsNullOrEmpty(text) ? "..." : text, null);
            ScrollDown();
        }

        void OnFailed(string error)
        {
            status.text = Lang.F($"Could not get a reply: {error}");
            now.text = Describe(said, null, null);
            Voice.Restore(saidVoice);
            StopAttempt();
            Refresh();
            Focus();
        }

        void OnAnalyzed()
        {
            string name = report.CharacterName;
            // The same steps as for the real report, so the two sides can be compared.
            TurnRecord result = new ConversationReporter(data, null, null).Build(ReportInput.FromSession(session, null), null, null).Turns.Last();
            bool wouldLeave = session.Rapport.StruckOut || session.Rapport.Lost;
            now.text = Describe(said, reply, result);
            ScrollDown();
            int change = result.Delta - old.Delta;
            verdict.color = change > 0 ? ReportUI.GoodColor : change < 0 ? ReportUI.BadColor : CreamColor;
            verdict.text = result.AnalysisFailed || old.AnalysisFailed ? ""
                : change > 0 ? Lang.F($"Better: rapport {result.Delta:+0;-0;±0} instead of {old.Delta:+0;-0;±0}.")
                : change < 0 ? Lang.F($"Weaker: rapport {result.Delta:+0;-0;±0} instead of {old.Delta:+0;-0;±0}.")
                : Lang.F($"The same effect as before: rapport {result.Delta:+0;-0;±0}.");
            if (wouldLeave)
                verdict.text += " " + Lang.F($"{name} would have ended the conversation here.");
            status.text = Lang.T("You can try again: change your line and send it.");
            StopAttempt();
            Refresh();
            Focus();
        }

        // The voice may still be speaking, so it is left alone.
        void StopAttempt()
        {
            chat?.Close();
            session?.Close(Practice);
            chat = null;
            session = null;
        }

        // Your line, the answer to it and, once it is known, what the analyzer saw in it.
        string Describe(string player, string npc, TurnRecord result)
        {
            string muted = ColorUtility.ToHtmlStringRGB(MutedColor);
            var parts = new List<string> { $"<color=#{muted}>{Lang.T("You")}</color>\n{ReportUI.WithActions(player ?? "")}" };
            if (npc != null)
                parts.Add($"<color=#{muted}>{Lang.T(report.CharacterName)}</color>\n<color=#{ColorUtility.ToHtmlStringRGB(NpcColor)}>{ReportUI.WithActions(npc)}</color>");
            if (result != null)
            {
                parts.Add(result.AnalysisFailed ? $"<color=#{muted}>{Lang.T("This message could not be analysed.")}</color>"
                    : $"<b>{Lang.T("Rapport")} {result.Delta:+0;-0;±0}</b>\n{ReportUI.Findings(result, data.Analysis, report)}");
            }
            return string.Join("\n\n", parts);
        }

        void Refresh()
        {
            bool can = !IsBusy;
            input.interactable = can;
            send.interactable = can;
            Voice.SetAvailable(can);
        }

        void Focus()
        {
            if (!input.interactable)
                return;
            EventSystem.current?.SetSelectedGameObject(input.gameObject);
            input.ActivateInputField();
        }

        void ScrollDown()
        {
            Canvas.ForceUpdateCanvases();
            nowScroll.verticalNormalizedPosition = 0f;
        }

        void OnVoiceHeard(string text)
        {
            string typed = input.text.Trim();
            input.text = typed.Length > 0 ? typed + " " + text : text;
            Focus();
        }

        void OnEndEdit(string _)
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame))
                Submit();
        }

        // ---------- UI construction ----------

        void BuildUI()
        {
            root = CreateCanvas("Retry Canvas", transform, 25); // above the report (20)
            root.gameObject.AddComponent<GraphicRaycaster>();
            Image backdrop = CreateImage("Backdrop", root, BackdropColor);
            backdrop.raycastTarget = true;
            Stretch(backdrop.rectTransform, 0f, 0f, 0f, 0f);

            Image rim = CreateImage("Rim", root, RimColor);
            rim.rectTransform.anchorMin = new Vector2(0.12f, 0.07f);
            rim.rectTransform.anchorMax = new Vector2(0.88f, 0.93f);
            rim.rectTransform.offsetMin = rim.rectTransform.offsetMax = Vector2.zero;
            Image card = CreateImage("Card", rim.transform, new Color(CardColor.r, CardColor.g, CardColor.b, 1f));
            Stretch(card.rectTransform, 2f, 2f, 2f, 2f);
            Group<VerticalLayoutGroup>(card.gameObject, 12f).padding = new RectOffset(36, 36, 26, 22);

            title = CreateText("Title", card.transform, 32, CreamColor);
            title.fontStyle = FontStyle.Bold;
            about = CreateText("About", card.transform, 19, MutedColor);
            situation = CreateText("Situation", card.transform, 21, NpcColor);
            situation.supportRichText = true;

            RectTransform columns = Row("Columns", card.transform, 18f);
            columns.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            before = Column(columns, "Last time", out _);
            now = Column(columns, "Now", out nowScroll);

            verdict = CreateText("Verdict", card.transform, 23, CreamColor);
            verdict.fontStyle = FontStyle.Bold;
            verdict.gameObject.AddComponent<LayoutElement>().minHeight = 28f;

            RectTransform inputRow = Row("Input Row", card.transform, 10f);
            var rowSize = inputRow.gameObject.AddComponent<LayoutElement>();
            rowSize.preferredHeight = 104f;
            rowSize.flexibleHeight = 0f;
            input = CreateField(inputRow);
            send = CreateButton(inputRow, "Send");
            FixedText.Set(send.GetComponentInChildren<Text>(), "Send");
            send.gameObject.AddComponent<LayoutElement>().preferredWidth = 140f;
            send.onClick.AddListener(Submit);
            Voice = gameObject.AddComponent<VoiceInput>();
            Voice.Build(inputRow, CreateButton);
            Voice.Heard += OnVoiceHeard;
            Voice.Status += text => status.text = text;

            RectTransform footer = Row("Footer", card.transform, 10f);
            var footerSize = footer.gameObject.AddComponent<LayoutElement>();
            footerSize.preferredHeight = 46f;
            footerSize.flexibleHeight = 0f;
            status = CreateText("Status", footer, 19, MutedColor);
            status.fontStyle = FontStyle.Italic;
            status.alignment = TextAnchor.MiddleLeft;
            status.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            Button back = CreateButton(footer, "Back");
            FixedText.Set(back.GetComponentInChildren<Text>(), "Back to the report");
            back.gameObject.AddComponent<LayoutElement>().preferredWidth = 260f;
            back.onClick.AddListener(Close);
        }

        static T Group<T>(GameObject on, float spacing) where T : HorizontalOrVerticalLayoutGroup
        {
            T layout = on.AddComponent<T>();
            layout.spacing = spacing;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            return layout;
        }

        static RectTransform Row(string name, Transform parent, float spacing)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            Group<HorizontalLayoutGroup>(go, spacing).childForceExpandHeight = true;
            return (RectTransform)go.transform;
        }

        // One side of the comparison; scrolls when the lines are long.
        static Text Column(Transform row, string heading, out ScrollRect scroll)
        {
            Image panel = CreateImage(heading, row, ColumnColor);
            var size = panel.gameObject.AddComponent<LayoutElement>();
            size.preferredWidth = 0f;
            size.flexibleWidth = 1f;
            Text label = CreateText("Heading", panel.transform, 19, AmberColor);
            label.fontStyle = FontStyle.Bold;
            FixedText.Set(label, heading);
            RectTransform labelRect = label.rectTransform;
            labelRect.anchorMin = new Vector2(0f, 1f);
            labelRect.anchorMax = Vector2.one;
            labelRect.pivot = new Vector2(0.5f, 1f);
            labelRect.sizeDelta = new Vector2(-36f, 26f);
            labelRect.anchoredPosition = new Vector2(0f, -12f);

            Image view = CreateImage("View", panel.transform, new Color(0f, 0f, 0f, 0f));
            view.raycastTarget = true; // for the mouse wheel
            Stretch(view.rectTransform, 18f, 12f, 18f, 44f);
            view.gameObject.AddComponent<RectMask2D>();
            Text text = CreateText("Text", view.transform, 20, CreamColor);
            text.supportRichText = true;
            RectTransform rect = text.rectTransform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            text.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;
            scroll.viewport = view.rectTransform;
            scroll.content = rect;
            return text;
        }

        InputField CreateField(Transform parent)
        {
            Image box = CreateImage("Input", parent, FieldColor);
            box.raycastTarget = true;
            box.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            var field = box.gameObject.AddComponent<InputField>();
            field.targetGraphic = box;
            Text placeholder = CreateText("Placeholder", box.transform, 21, MutedColor);
            FixedText.Set(placeholder, "What could you have said instead?");
            placeholder.fontStyle = FontStyle.Italic;
            Stretch(placeholder.rectTransform, 14f, 10f, 14f, 10f);
            Text text = CreateText("Text", box.transform, 21, Color.white);
            text.supportRichText = false;
            Stretch(text.rectTransform, 14f, 10f, 14f, 10f);
            field.textComponent = text;
            field.placeholder = placeholder;
            field.lineType = InputField.LineType.MultiLineSubmit;
            field.characterLimit = 500;
            field.caretColor = Color.white;
            field.selectionColor = new Color(AmberColor.r, AmberColor.g, AmberColor.b, 0.35f);
            field.onEndEdit.AddListener(OnEndEdit);
            return field;
        }

        static Button CreateButton(Transform parent, string label)
        {
            Image face = CreateImage("Button " + label, parent, AmberColor);
            face.raycastTarget = true;
            var button = face.gameObject.AddComponent<Button>();
            button.targetGraphic = face;
            Text text = CreateText("Label", face.transform, 21, DarkColor);
            text.text = label;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0f, 0f, 0f, 0f);
            return button;
        }
    }
}
