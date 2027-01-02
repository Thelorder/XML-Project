using UnityEngine;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Small card in the top left corner during a conversation: what the player is practising, and a sign when it
    // worked. No counter: it is not a task to finish. The card with the keys sits in the same place, but only while
    // the player walks around.
    // Finding the right moment is part of the exercise. The card points one out only after the player has let a
    // few go by (PracticeMoments.ShouldGlow).
    public class TechniqueCard : MonoBehaviour
    {
        static readonly Color UsedColor = new Color(0.45f, 0.8f, 0.5f);
        static readonly Color OverdoneColor = ReportUI.BadColor;
        const float GlowSeconds = 2.5f;
        // Seconds from dark to bright and back.
        const float PulseSeconds = 1.8f;

        RectTransform root;
        Image rim;
        Text title;
        Text tip;
        Text example;
        Text status;

        ConversationSession session;
        TranslatedChat chat;
        float glowUntil;
        // The character has just said something the technique is right for, and the player may need the hint.
        bool pointsOut;
        // The latest line used it once too often.
        bool overdone;

        void Awake()
        {
            BuildUI();
            root.gameObject.SetActive(false);
        }

        // chat: the card changes together with what is on the screen, also while a line is being translated.
        public void Show(ConversationSession newSession, TranslatedChat newChat)
        {
            Hide();
            if (newSession.Technique == null)
                return;
            session = newSession;
            chat = newChat;
            chat.TurnAnalyzed += OnTurnAnalyzed;
            chat.ReplyCompleted += OnReply;
            chat.ReplyStarted += OnSent;
            chat.ReplyFailed += OnFailed;
            glowUntil = 0f;
            pointsOut = overdone = false;
            title.text = Lang.T(session.Technique.Name);
            tip.text = Lang.T(session.Technique.Tip);
            example.text = $"\"{Lang.T(session.Technique.Example)}\"";
            Refresh();
            root.gameObject.SetActive(true);
        }

        public void Hide()
        {
            if (session != null)
            {
                chat.TurnAnalyzed -= OnTurnAnalyzed;
                chat.ReplyCompleted -= OnReply;
                chat.ReplyStarted -= OnSent;
                chat.ReplyFailed -= OnFailed;
            }
            session = null;
            chat = null;
            root.gameObject.SetActive(false);
        }

        void OnTurnAnalyzed(TurnAnalysis turn)
        {
            overdone = turn.Behaviours.Exists(b => b.Tag == BehaviourDefinition.Trick);
            if (!overdone && session.Technique.IsUsedIn(turn))
                glowUntil = Time.unscaledTime + GlowSeconds;
            // Still open: they only asked about it.
            pointsOut = CanPointOut;
            Refresh();
        }

        // A moment from an earlier reply has to wait until the player's answer to it has been analysed.
        void OnReply(string _)
        {
            pointsOut = CanPointOut && session.Practice.OpenedIn == session.PlayerTurns;
            Refresh();
        }

        void OnSent()
        {
            pointsOut = false;
            Refresh();
        }

        // The line did not arrive, so the moment is still there.
        void OnFailed(string _)
        {
            pointsOut = CanPointOut;
            Refresh();
        }

        bool CanPointOut => session.Practice.ShouldGlow && session.TurnsLeft > 0 && !session.IsOver;

        void Refresh()
        {
            bool used = session.Practice.Uses > 0;
            status.text = pointsOut ? Lang.T("This is a good moment for it.")
                : overdone ? Lang.T("That often, it starts to sound like a trick. Once or twice, when it fits, is enough.")
                : used ? "★ " + Lang.T("You used it.")
                : Lang.T("Once or twice is enough, when it fits.");
            status.color = pointsOut ? AmberColor : overdone ? OverdoneColor : used ? UsedColor : MutedColor;
        }

        void Update()
        {
            if (session == null)
                return;
            float glow = Mathf.Clamp01((glowUntil - Time.unscaledTime) / GlowSeconds);
            Color resting = !pointsOut ? RimColor
                : Color.Lerp(RimColor, AmberColor, 0.5f - 0.5f * Mathf.Cos(Time.unscaledTime * 2f * Mathf.PI / PulseSeconds));
            rim.color = Color.Lerp(resting, UsedColor, glow);
        }

        // ---------- UI construction ----------

        void BuildUI()
        {
            root = CreateCanvas("Technique Canvas", transform, 11); // next to the chat window
            RectTransform card = CreateCard("Technique", root, 400f);
            card.anchorMin = card.anchorMax = card.pivot = new Vector2(0f, 1f);
            card.anchoredPosition = new Vector2(24f, -24f);
            card.GetComponent<VerticalLayoutGroup>().spacing = 6f;
            rim = card.GetComponent<Image>();

            Text about = CreateText("About", card, 18, AmberColor);
            about.fontStyle = FontStyle.Bold;
            FixedText.Set(about, "You are practising");
            title = CreateText("Title", card, 25, CreamColor, SerifFont);
            title.fontStyle = FontStyle.Bold;
            tip = CreateText("Tip", card, 20, CreamColor);
            example = CreateText("Example", card, 19, MutedColor);
            example.fontStyle = FontStyle.Italic;
            status = CreateText("Status", card, 20, MutedColor);
            status.fontStyle = FontStyle.Bold;
        }
    }
}
