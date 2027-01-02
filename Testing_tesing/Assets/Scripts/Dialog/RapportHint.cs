using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Sits on the rapport bar: while the mouse is over it, a box next to the bar explains what the player
    // is looking at. The "?" under the bar says that there is something to find.
    public class RapportHint : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        static readonly Color TrackColor = new Color32(0x0A, 0x08, 0x07, 255);
        static readonly Color FillColor = new Color(0.72f, 0.72f, 0.74f);
        static readonly Color EmptyColor = new Color(1f, 1f, 1f, 0.25f);
        static readonly Color StrikeColor = new Color(0.9f, 0.25f, 0.25f);

        ConversationSession session;
        GameObject box;
        Text title;
        Text about;
        Text now;
        Text lines;
        Text strikes;

        void Awake()
        {
            BuildUI();
            box.SetActive(false);
        }

        public void SetUp(ConversationSession newSession)
        {
            session = newSession;
            string name = session.Character.Name;
            title.text = Lang.F($"Rapport with {name}");
            about.text = Lang.F($"How much {name} trusts you. Every message you send can change it.");
            lines.text = Lang.F($"With each line you pass, {name} tells you more personal things. The first and the last part fill more slowly.");
            strikes.text = Lang.F($"A square turns red when you cross a boundary. When all are red, or the bar is empty, {name} ends the conversation.");
            // The mouse may have been here when the last conversation was closed.
            box.SetActive(false);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (session == null)
                return;
            ShowFeeling();
            box.SetActive(true);
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            box.SetActive(false);
        }

        void Update()
        {
            if (box.activeSelf)
                ShowFeeling();
        }

        void ShowFeeling()
        {
            string name = session.Character.Name;
            string band = session.Rapport.Band;
            now.text = band == RapportModel.Cold ? Lang.F($"Right now {name} is on guard.")
                : band == RapportModel.Warm ? Lang.F($"Right now {name} trusts you.")
                : Lang.F($"Right now {name} is getting used to you.");
        }

        // ---------- UI construction ----------

        void BuildUI()
        {
            Text mark = CreateText("Question Mark", transform, 16, MutedColor);
            mark.text = "?";
            mark.fontStyle = FontStyle.Bold;
            mark.alignment = TextAnchor.MiddleCenter;
            RectTransform markRect = mark.rectTransform;
            markRect.anchorMin = Vector2.zero;
            markRect.anchorMax = new Vector2(1f, 0f);
            markRect.pivot = new Vector2(0.5f, 0f);
            markRect.sizeDelta = new Vector2(0f, 18f);
            markRect.anchoredPosition = new Vector2(0f, 3f);

            // To the left of the bar and low, so the character's face stays visible.
            RectTransform card = CreateCard("Rapport Hint", transform, 450f);
            card.anchorMin = card.anchorMax = Vector2.zero;
            card.pivot = new Vector2(1f, 0f);
            card.anchoredPosition = new Vector2(-12f, 0f);
            box = card.gameObject;

            title = CreateText("Title", card, 22, CreamColor, SerifFont);
            title.fontStyle = FontStyle.Bold;
            about = CreateText("About", card, 20, CreamColor);
            now = CreateText("Now", card, 20, AmberColor);

            var size = new Vector2(34f, 46f);
            Text fills = CreateRow(card, size, out RectTransform picture);
            FixedText.Set(fills, "Listening, understanding and open questions fill the bar. Pressure, unwanted advice and insults empty it.");
            Piece(picture, TrackColor, 0f, 16f, 46f);
            Piece(picture, FillColor, -11f, 16f, 24f);

            lines = CreateRow(card, size, out picture);
            Piece(picture, TrackColor, 0f, 16f, 46f);
            Piece(picture, CreamColor, 9f, 28f, 2f);
            Piece(picture, CreamColor, -9f, 28f, 2f);

            strikes = CreateRow(card, size, out picture);
            Piece(picture, StrikeColor, 0f, 14f, 14f).rectTransform.anchoredPosition = new Vector2(-10f, 0f);
            Piece(picture, EmptyColor, 0f, 14f, 14f).rectTransform.anchoredPosition = new Vector2(10f, 0f);
        }

        static Image Piece(Transform picture, Color color, float y, float width, float height)
        {
            Image image = CreateImage("Piece", picture, color);
            image.rectTransform.anchoredPosition = new Vector2(0f, y);
            image.rectTransform.sizeDelta = new Vector2(width, height);
            return image;
        }
    }
}
