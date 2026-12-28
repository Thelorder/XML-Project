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
    // Opens when the player is about to talk to somebody: which technique do they want to practise this time?
    // A click starts the conversation; Enter takes the one with the bright edge (what they chose last time).
    public class PracticeUI : MonoBehaviour
    {
        static readonly Color BackdropColor = new Color32(0x05, 0x08, 0x16, 170);
        // The tile under the mouse; the others are a darker shade of it.
        static readonly Color TileColor = new Color32(0x52, 0x3A, 0x26, 255);
        static readonly Color Dark = new Color(0.35f, 0.35f, 0.35f);
        static readonly Color Pressed = new Color(0.6f, 0.6f, 0.6f);
        const float Width = 1320f, TileHeight = 126f;

        public bool IsOpen => root != null && root.gameObject.activeSelf;

        RectTransform root;
        GameObject card;
        TechniqueDefinition preferred;
        Action<TechniqueDefinition> onChosen;
        Action onCancel;
        int shownFrame;

        void Awake()
        {
            root = CreateCanvas("Practice Canvas", transform, 15); // above the chat, below the report
            root.gameObject.AddComponent<GraphicRaycaster>();
            Image backdrop = CreateImage("Backdrop", root, BackdropColor);
            backdrop.raycastTarget = true;
            Stretch(backdrop.rectTransform, 0f, 0f, 0f, 0f);
            root.gameObject.SetActive(false);
        }

        void Update()
        {
            Keyboard keyboard = Keyboard.current;
            // Not in the frame in which E opened it.
            if (!IsOpen || keyboard == null || Time.frameCount <= shownFrame + 1)
                return;
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                root.gameObject.SetActive(false);
                onCancel();
            }
            else if (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)
                Choose(preferred);
        }

        // last = what they chose the last time, null = just a talk. chosen gets null for that as well.
        public void Show(AnalysisDefinition analysis, string character, TechniqueDefinition last, Action<TechniqueDefinition> chosen, Action cancel)
        {
            preferred = last;
            onChosen = chosen;
            onCancel = cancel;
            shownFrame = Time.frameCount;
            if (card != null)
                Destroy(card);
            root.gameObject.SetActive(true);
            EventSystem.current?.SetSelectedGameObject(null);
            Build(analysis, character);
        }

        void Choose(TechniqueDefinition technique)
        {
            root.gameObject.SetActive(false);
            onChosen(technique);
        }

        // ---------- UI construction ----------

        // Built anew every time: the language can change on the login screen.
        void Build(AnalysisDefinition analysis, string character)
        {
            RectTransform rect = CreateCard("Practice", root, Width);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
            card = rect.gameObject;
            card.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(36, 36, 28, 24);

            Text title = CreateText("Title", rect, 32, CreamColor);
            title.fontStyle = FontStyle.Bold;
            title.text = Lang.F($"What do you want to practise with {character}?");
            Text about = CreateText("About", rect, 19, MutedColor);
            about.text = Lang.T("Pick one way of talking. Listen for a moment when it fits: once or twice is enough. Your report shows the moments.");

            RectTransform columns = Layout<HorizontalLayoutGroup>("Columns", rect, 18f);
            foreach (IGrouping<string, TechniqueDefinition> group in analysis.Techniques.GroupBy(t => t.Group))
            {
                RectTransform column = Layout<VerticalLayoutGroup>("Group", columns, 12f);
                // Equal columns, however long their texts are.
                LayoutElement size = column.gameObject.AddComponent<LayoutElement>();
                size.preferredWidth = 0f;
                size.flexibleWidth = 1f;
                Text heading = CreateText("Heading", column, 19, AmberColor);
                heading.fontStyle = FontStyle.Bold;
                heading.text = Lang.T(group.Key);
                foreach (TechniqueDefinition technique in group)
                {
                    TechniqueDefinition choice = technique;
                    Tile(column, Lang.T(technique.Name), Lang.T(technique.Tip), Lang.T(technique.Example), technique == preferred, () => Choose(choice));
                }
            }

            Tile(rect, Lang.T("Just talk"), Lang.T("No technique this time."), null, preferred == null, () => Choose(null));
            Text keys = CreateText("Keys", rect, 17, MutedColor);
            keys.alignment = TextAnchor.MiddleCenter;
            keys.text = Lang.T("Click one to start      Enter  the one with the bright edge      Esc  back");
            LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
        }

        void Tile(Transform parent, string name, string tip, string example, bool bright, Action onClick)
        {
            Image rim = CreateImage("Tile " + name, parent, bright ? AmberColor : RimColor);
            Image face = CreateImage("Face", rim.transform, TileColor);
            face.raycastTarget = true;
            Stretch(face.rectTransform, 2f, 2f, 2f, 2f);
            face.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var button = face.gameObject.AddComponent<Button>();
            button.targetGraphic = face;
            ColorBlock colors = button.colors;
            colors.normalColor = colors.selectedColor = Dark;
            colors.highlightedColor = Color.white;
            colors.pressedColor = Pressed;
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            button.onClick.AddListener(() => onClick());

            var layout = rim.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(18, 18, 12, 12);
            layout.spacing = 4f;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            if (example != null)
                rim.gameObject.AddComponent<LayoutElement>().minHeight = TileHeight;

            Text heading = CreateText("Name", rim.transform, 22, CreamColor);
            heading.fontStyle = FontStyle.Bold;
            heading.text = name;
            CreateText("Tip", rim.transform, 18, CreamColor).text = tip;
            if (example == null)
                return;
            Text sample = CreateText("Example", rim.transform, 17, MutedColor);
            sample.fontStyle = FontStyle.Italic;
            sample.text = $"\"{example}\"";
        }

        static RectTransform Layout<T>(string name, Transform parent, float spacing) where T : HorizontalOrVerticalLayoutGroup
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(T));
            go.transform.SetParent(parent, false);
            T layout = go.GetComponent<T>();
            layout.spacing = spacing;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return (RectTransform)go.transform;
        }
    }
}
