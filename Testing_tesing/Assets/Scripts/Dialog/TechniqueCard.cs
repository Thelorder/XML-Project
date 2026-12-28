using UnityEngine;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Small card in the top left corner during a conversation: what the player is practising, and a sign every
    // time it worked. The card with the keys sits in the same place, but only while the player walks around.
    public class TechniqueCard : MonoBehaviour
    {
        static readonly Color UsedColor = new Color(0.45f, 0.8f, 0.5f);
        const float GlowSeconds = 2.5f;

        RectTransform root;
        Image rim;
        Text title;
        Text tip;
        Text example;
        Text count;

        ConversationSession session;
        int used;
        float glowUntil;

        void Awake()
        {
            BuildUI();
            root.gameObject.SetActive(false);
        }

        public void Show(ConversationSession newSession)
        {
            Hide();
            if (newSession.Technique == null)
                return;
            session = newSession;
            session.TurnAnalyzed += OnTurnAnalyzed;
            used = 0;
            glowUntil = 0f;
            title.text = Lang.T(session.Technique.Name);
            tip.text = Lang.T(session.Technique.Tip);
            example.text = $"\"{Lang.T(session.Technique.Example)}\"";
            Refresh();
            root.gameObject.SetActive(true);
        }

        public void Hide()
        {
            if (session != null)
                session.TurnAnalyzed -= OnTurnAnalyzed;
            session = null;
            root.gameObject.SetActive(false);
        }

        void OnTurnAnalyzed(TurnAnalysis turn)
        {
            if (!session.Technique.IsUsedIn(turn))
                return;
            used++;
            glowUntil = Time.unscaledTime + GlowSeconds;
            Refresh();
        }

        void Refresh()
        {
            count.text = used == 0 ? Lang.T("Not used yet") : Lang.F($"Used: {used}");
            count.color = used == 0 ? MutedColor : UsedColor;
        }

        void Update()
        {
            if (session == null)
                return;
            float glow = Mathf.Clamp01((glowUntil - Time.unscaledTime) / GlowSeconds);
            rim.color = Color.Lerp(RimColor, UsedColor, glow);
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

            FixedText.Set(CreateText("About", card, 17, AmberColor), "You are practising");
            title = CreateText("Title", card, 24, CreamColor);
            title.fontStyle = FontStyle.Bold;
            tip = CreateText("Tip", card, 19, CreamColor);
            example = CreateText("Example", card, 18, MutedColor);
            example.fontStyle = FontStyle.Italic;
            count = CreateText("Count", card, 19, MutedColor);
            count.fontStyle = FontStyle.Bold;
        }
    }
}
