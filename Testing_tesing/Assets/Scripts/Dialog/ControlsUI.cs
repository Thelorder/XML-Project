using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Small card in the top left corner that teaches the keys. It never stops the game: it is only visible
    // while the player walks around, and a key lights up once it was used. A new player sees it until the
    // first conversation; H shows and hides it at any time.
    public class ControlsUI : MonoBehaviour
    {
        static readonly Color CapColor = new Color32(0x3A, 0x2B, 0x20, 255);
        static readonly Color UsedTextColor = new Color32(0x17, 0x11, 0x0E, 255);

        const string KnownPreference = "Dialog.ControlsKnown.";
        // The mouse counts as used after this many pixels, not after a touch of the table.
        const float MouseWay = 400f;
        const float CapSize = 30f, CapGap = 4f;

        class Cap
        {
            public Key Key; // None = does not light up
            public Image Face;
            public Text Label;
            public bool Used;
        }

        readonly List<Cap> caps = new List<Cap>();
        Cap mouseCap;
        float mouseWay;

        RectTransform root;
        GameObject card;
        GameObject reminder;
        string player;

        void Awake()
        {
            BuildUI();
            root.gameObject.SetActive(false);
        }

        // Every frame. free = the player can walk: no login, conversation or other window is open.
        public void Follow(bool free, string playerId)
        {
            if (root.gameObject.activeSelf != free)
                root.gameObject.SetActive(free);
            if (!free)
                return;
            if (player != playerId)
            {
                player = playerId;
                foreach (Cap cap in caps)
                    SetUsed(cap, false);
                mouseWay = 0f;
                Open(PlayerPrefs.GetInt(KnownPreference + player) == 0);
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.hKey.wasPressedThisFrame)
            {
                if (card.activeSelf)
                    Learned();
                else
                    Open(true);
            }
            if (card.activeSelf)
                LightUp(keyboard);
        }

        // The player has talked to someone or closed the card: from now on only H opens it.
        public void Learned()
        {
            if (player != null)
                PlayerPrefs.SetInt(KnownPreference + player, 1);
            Open(false);
        }

        void Open(bool open)
        {
            card.SetActive(open);
            reminder.SetActive(!open);
        }

        void LightUp(Keyboard keyboard)
        {
            if (keyboard != null)
            {
                foreach (Cap cap in caps)
                {
                    if (!cap.Used && cap.Key != Key.None && keyboard[cap.Key].isPressed)
                        SetUsed(cap, true);
                }
            }
            if (Mouse.current != null && !mouseCap.Used)
            {
                mouseWay += Mouse.current.delta.ReadValue().magnitude;
                if (mouseWay > MouseWay)
                    SetUsed(mouseCap, true);
            }
        }

        static void SetUsed(Cap cap, bool used)
        {
            cap.Used = used;
            cap.Face.color = used ? AmberColor : CapColor;
            cap.Label.color = used ? UsedTextColor : CreamColor;
        }

        // ---------- UI construction ----------

        void BuildUI()
        {
            root = CreateCanvas("Controls Canvas", transform, 5); // below every window

            RectTransform rect = CreateCard("Controls", root, 400f);
            PlaceTopLeft(rect);
            card = rect.gameObject;
            Text title = CreateText("Title", rect, 22, CreamColor, SerifFont);
            title.fontStyle = FontStyle.Bold;
            FixedText.Set(title, "Controls");

            RectTransform keys = KeyRow(rect, "Walk");
            AddCap(keys, "W", Key.W);
            AddCap(keys, "A", Key.A);
            AddCap(keys, "S", Key.S);
            AddCap(keys, "D", Key.D);
            mouseCap = AddCap(KeyRow(rect, "Look around"), "Mouse", Key.None, 78f);
            FixedText.Set(mouseCap.Label, "Mouse");
            AddCap(KeyRow(rect, "Talk to the person in front of you"), "E", Key.None);
            AddCap(KeyRow(rect, "See your progress"), "P", Key.P);
            AddCap(KeyRow(rect, "Leave, when you stand at the door"), "Esc", Key.None, 48f);

            Text hide = CreateText("Hide", rect, 18, MutedColor);
            FixedText.Set(hide, "[H]  Hide");

            Text closed = CreateText("Reminder", root, 18, MutedColor);
            closed.gameObject.AddComponent<Shadow>().effectDistance = new Vector2(1.5f, -1.5f);
            FixedText.Set(closed, "[H]  Controls");
            PlaceTopLeft(closed.rectTransform);
            closed.rectTransform.sizeDelta = new Vector2(300f, 26f);
            reminder = closed.gameObject;
        }

        static RectTransform KeyRow(Transform card, string text)
        {
            Text label = CreateRow(card, new Vector2(4 * CapSize + 3 * CapGap, CapSize), out RectTransform keys);
            FixedText.Set(label, text);
            return keys;
        }

        Cap AddCap(RectTransform row, string name, Key key, float width = CapSize)
        {
            Image rim = CreateRoundedImage("Key " + name, row, RimColor, 6, false);
            RectTransform rect = rim.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 0.5f);
            // Only single letters stand next to each other.
            rect.anchoredPosition = new Vector2((row.childCount - 1) * (CapSize + CapGap), 0f);
            rect.sizeDelta = new Vector2(width, CapSize);
            var cap = new Cap { Key = key, Face = CreateRoundedImage("Face", rect, CapColor, 5, false) };
            Stretch(cap.Face.rectTransform, 1.5f, 1.5f, 1.5f, 1.5f);
            cap.Label = CreateText("Label", rect, 17, CreamColor);
            cap.Label.text = name;
            cap.Label.fontStyle = FontStyle.Bold;
            cap.Label.alignment = TextAnchor.MiddleCenter;
            Stretch(cap.Label.rectTransform, 0f, 0f, 0f, 0f);
            caps.Add(cap);
            return cap;
        }

        static void PlaceTopLeft(RectTransform rect)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(24f, -24f);
        }
    }
}
