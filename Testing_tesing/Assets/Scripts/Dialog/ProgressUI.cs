using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dialog
{
    // Progress across all saved conversations of the player, built in code like ReportUI:
    //   top   - one tab per character played (name + difficulty), plus "All"
    //   left  - total score per conversation, then one small chart per rubric criterion
    //   right - summary numbers and the unhelpful habits that keep coming back
    public class ProgressUI : MonoBehaviour
    {
        static readonly Color BackdropColor = CardParts.BackdropColor;
        static readonly Color CardColor = CardParts.CardColor;
        static readonly Color RowColor = CardParts.RowColor;
        static readonly Color TrackColor = CardParts.WellColor;
        static readonly Color GuideColor = CardParts.WithAlpha(CardParts.AmberColor, 0.18f);
        static readonly Color AccentColor = CardParts.AmberColor;
        static readonly Color MutedColor = CardParts.MutedColor;
        static readonly Color GoodColor = ReportUI.GoodColor;
        static readonly Color BadColor = ReportUI.BadColor;
        static readonly Color MidColor = new Color32(0xF5, 0xB4, 0x4C, 255);
        static readonly Color NeutralColor = new Color32(0xC2, 0xB5, 0xA5, 255);

        public bool IsOpen => root != null && root.gameObject.activeSelf;

        Font font;
        Font serifFont;
        RectTransform root;
        // Rebuilt on every Show.
        RectTransform content;
        // Rebuilt on every tab switch.
        RectTransform view;
        readonly List<(string id, Image bg, Text label, string name, string difficulty)> tabs = new List<(string id, Image bg, Text label, string name, string difficulty)>();

        // All sessions, oldest first.
        List<SessionReport> all = new List<SessionReport>();
        GameData data;
        AnalysisDefinition analysis;
        Action onClosed;
        // Erases what the characters remember; null = there is no memory to erase.
        Action onForget;
        int shownFrame;
        // Character id of the open tab; null = "All".
        string selected;

        // Drawn after layout, when their sizes are known.
        RectTransform totalChart;
        readonly List<(RectTransform chart, List<float?> values)> miniCharts = new List<(RectTransform chart, List<float?> values)>();

        void Awake()
        {
            EnsureShell();
            root.gameObject.SetActive(false);
        }

        void Update()
        {
            if (!IsOpen || Time.frameCount <= shownFrame + 1)
                return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
                Close();
        }

        // ---------- Public API ----------

        // sessions: all saved sessions of this player, any order. data: for character names/difficulty.
        public void Show(IReadOnlyList<SessionReport> sessions, GameData gameData, AnalysisDefinition analysisDefinition, Action closed, Action forget = null)
        {
            EnsureShell();
            onForget = forget;
            all = sessions == null
                ? new List<SessionReport>()
                : sessions.Where(s => s != null).OrderBy(s => s.Started).ToList();
            data = gameData;
            analysis = analysisDefinition != null ? analysisDefinition : gameData?.Analysis;
            onClosed = closed;
            shownFrame = Time.frameCount;

            root.gameObject.SetActive(true);
            if (content != null)
            {
                content.gameObject.SetActive(false);
                Destroy(content.gameObject);
            }
            content = null;
            view = null;
            tabs.Clear();
            BuildContent();

            SessionReport latest = all.Count > 0 ? all[all.Count - 1] : null;
            Select(latest?.CharacterId);
        }

        public void Hide()
        {
            if (root != null)
                root.gameObject.SetActive(false);
        }

        void Close()
        {
            Hide();
            Action closed = onClosed;
            onClosed = null;
            closed?.Invoke();
        }

        // ---------- Layout ----------

        void EnsureShell()
        {
            if (root != null)
                return;
            font = CardParts.SansFont;
            serifFont = CardParts.SerifFont;

            var canvasGo = new GameObject("Progress Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 20; // above the chat (10)
            canvas.pixelPerfect = true;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            root = canvasGo.GetComponent<RectTransform>();

            Image backdrop = Panel("Backdrop", root, BackdropColor);
            Stretch(backdrop.rectTransform, 0, 0);
            backdrop.raycastTarget = true; // blocks clicks to anything behind

            Image glow = Panel("Lamp Glow", root, CardParts.WithAlpha(CardParts.AmberColor, 0.09f));
            glow.sprite = CardParts.GlowSprite();
            glow.raycastTarget = false;
            RectTransform gr = glow.rectTransform;
            gr.anchorMin = gr.anchorMax = new Vector2(0.5f, 1f);
            gr.pivot = new Vector2(0.5f, 0.65f);
            gr.anchoredPosition = Vector2.zero;
            gr.sizeDelta = new Vector2(1600f, 680f);
        }

        void BuildContent()
        {
            content = NewRect("Content", root);
            Stretch(content, 0, 0);

            Text title = Label("Title", content, 42, CardParts.CreamColor, serifFont);
            title.fontStyle = FontStyle.Bold;
            var titleShadow = title.gameObject.AddComponent<Shadow>();
            titleShadow.effectColor = new Color(0f, 0f, 0f, 0.55f);
            titleShadow.effectDistance = new Vector2(1.5f, -1.5f);
            title.text = Lang.T("Your progress");
            Anchor(title.rectTransform, new Vector2(0.03f, 0.9f), new Vector2(0.7f, 0.97f));

            Text hint = Label("Hint", content, 20, MutedColor);
            hint.alignment = TextAnchor.MiddleRight;
            hint.text = Lang.T("Esc to close");
            Anchor(hint.rectTransform, new Vector2(0.7f, 0.9f), new Vector2(0.97f, 0.97f));

            BuildTabs();

            Text note = Label("Note", content, 20, MutedColor);
            note.fontStyle = FontStyle.Italic;
            note.text = Lang.T("Grey dots: conversations that ended before the minimum length.");
            Anchor(note.rectTransform, new Vector2(0.03f, 0.03f), new Vector2(0.58f, 0.08f));

            if (onForget != null && all.Count > 0)
                BuildForgetButton();

            Button closeBtn = CardParts.CreatePrimaryButton(content, Lang.T("Close"), 24, 12);
            Anchor((RectTransform)closeBtn.transform, new Vector2(0.82f, 0.025f), new Vector2(0.97f, 0.08f));
            closeBtn.onClick.AddListener(Close);
        }

        // Cannot be undone, so it asks once more on the button itself.
        void BuildForgetButton()
        {
            Button button = CardParts.CreateSecondaryButton(content, Lang.T("Make them forget me"), 21, 10);
            Image bg = button.GetComponent<Image>();
            Anchor((RectTransform)bg.transform, new Vector2(0.6f, 0.025f), new Vector2(0.805f, 0.08f));
            Text label = button.GetComponentInChildren<Text>();

            bool asked = false;
            button.onClick.AddListener(() =>
            {
                if (!asked)
                {
                    asked = true;
                    label.text = Lang.T("Sure? Click again");
                    bg.color = BadColor;
                    label.color = CardParts.CreamColor;
                    return;
                }
                button.interactable = false;
                bg.color = RowColor;
                label.color = MutedColor;
                onForget();
                label.text = Lang.T("You are a stranger again");
            });
        }

        void BuildTabs()
        {
            RectTransform row = NewRect("Tabs", content);
            Anchor(row, new Vector2(0.03f, 0.845f), new Vector2(0.97f, 0.895f));
            var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 10;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = true;

            // Characters in the order of the game data; unknown ids (removed characters) last.
            List<string> ids = all.Select(s => s.CharacterId).Distinct().OrderBy(id => CharacterOrder(id)).ToList();
            foreach (string id in ids)
                AddTab(row, id, Escape(Lang.T(CharacterName(id))), Escape(Lang.T(CharacterDifficulty(id))));
            AddTab(row, null, Lang.T("All"), "");
        }

        void AddTab(RectTransform row, string id, string name, string difficulty)
        {
            Image bg = CardParts.CreateRoundedImage("Tab " + (id ?? "all"), row, RowColor, 10, true);
            var layout = bg.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(22, 22, 4, 4);
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(() => Select(id));

            Text label = Label("Label", bg.transform, 22, CardParts.CreamColor);
            label.fontStyle = FontStyle.Bold;
            label.supportRichText = true;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.alignment = TextAnchor.MiddleCenter;
            tabs.Add((id, bg, label, name, difficulty));
        }

        void Select(string characterId)
        {
            selected = characterId;
            foreach (var tab in tabs)
            {
                bool active = tab.id == selected;
                tab.bg.color = active ? AccentColor : RowColor;
                tab.label.color = active ? CardParts.EspressoInk : CardParts.CreamColor;
                string subHex = active ? "4A3015" : CardParts.MutedHex;
                tab.label.text = tab.name + (string.IsNullOrEmpty(tab.difficulty) ? "" : $"  <color=#{subHex}>{tab.difficulty}</color>");
            }

            if (view != null)
            {
                view.gameObject.SetActive(false);
                Destroy(view.gameObject);
            }
            view = NewRect("View", content);
            Stretch(view, 0, 0);

            List<SessionReport> shown = selected == null ? all : all.Where(s => s.CharacterId == selected).ToList();
            totalChart = null;
            miniCharts.Clear();
            BuildScores(shown);
            BuildSummary(shown);

            // The chart lines need their final sizes, which exist only after layout.
            Canvas.ForceUpdateCanvases();
            DrawTotalChart(shown);
            foreach (var mini in miniCharts)
                DrawMiniChart(mini.chart, mini.values);
        }

        // ---------- Left: scores ----------

        void BuildScores(List<SessionReport> shown)
        {
            RectTransform c = FrameCard("Scores", new Vector2(0.03f, 0.1f), new Vector2(0.68f, 0.83f));

            Text heading = Heading(c, "Total score per conversation");
            Anchor(heading.rectTransform, new Vector2(0.03f, 0.92f), new Vector2(0.97f, 0.98f));

            if (shown.Count == 0)
            {
                Text empty = Label("Empty", c, 28, MutedColor);
                empty.alignment = TextAnchor.MiddleCenter;
                empty.fontStyle = FontStyle.Italic;
                empty.text = Lang.T("No sessions yet");
                Anchor(empty.rectTransform, new Vector2(0.03f, 0.4f), new Vector2(0.97f, 0.6f));
                return;
            }

            totalChart = NewRect("Total Chart", c);
            Anchor(totalChart, new Vector2(0.08f, 0.53f), new Vector2(0.97f, 0.89f));
            bool uniform = UniformMax(shown);
            int max = shown[0].MaxTotal;
            YLabel(totalChart, 0f, uniform ? "0" : "0%");
            YLabel(totalChart, 0.5f, uniform ? Num(max / 2f, "0.#") : "50%");
            YLabel(totalChart, 1f, uniform ? max.ToString(CultureInfo.InvariantCulture) : "100%");

            Text caption = Label("X Caption", c, 17, MutedColor);
            caption.alignment = TextAnchor.MiddleCenter;
            caption.text = Lang.T("conversation (oldest first)");
            Anchor(caption.rectTransform, new Vector2(0.08f, 0.45f), new Vector2(0.97f, 0.48f));

            Text skills = Heading(c, "By skill  (1 to 5)");
            Anchor(skills.rectTransform, new Vector2(0.03f, 0.39f), new Vector2(0.97f, 0.44f));
            BuildSmallMultiples(c, shown, new Vector2(0.02f, 0.02f), new Vector2(0.98f, 0.385f));
        }

        void YLabel(RectTransform chart, float fraction, string text)
        {
            Text t = Label("Y " + text, chart, 17, MutedColor);
            t.alignment = TextAnchor.MiddleRight;
            t.text = text;
            RectTransform rect = t.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, fraction);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.anchoredPosition = new Vector2(-12f, 0f);
            rect.sizeDelta = new Vector2(80f, 24f);
        }

        void BuildSmallMultiples(RectTransform card, List<SessionReport> shown, Vector2 min, Vector2 max)
        {
            // Every criterion id in the shown sessions, in order of first appearance; latest label wins.
            var ids = new List<string>();
            var labels = new Dictionary<string, string>();
            foreach (SessionReport s in shown)
            {
                foreach (CriterionScore crit in s.Criteria)
                {
                    if (crit == null || crit.Id == null)
                        continue;
                    if (!labels.ContainsKey(crit.Id))
                        ids.Add(crit.Id);
                    labels[crit.Id] = string.IsNullOrEmpty(crit.Label) ? Capitalize(Pretty(crit.Id)) : crit.Label;
                }
            }

            RectTransform area = NewRect("Skills", card);
            Anchor(area, min, max);
            if (ids.Count == 0)
            {
                Text none = Label("None", area, 20, MutedColor);
                none.text = Lang.T("No skill scores recorded.");
                Stretch(none.rectTransform, 8, 8);
                return;
            }

            int n = ids.Count;
            int cols = n == 4 ? 2 : Mathf.Min(n, 3);
            int rows = (n + cols - 1) / cols;
            for (int i = 0; i < n; i++)
            {
                string id = ids[i];
                int col = i % cols, row = i / cols;
                Image cell = CardParts.CreateRoundedImage("Skill " + id, area, RowColor, 10, false);
                RectTransform rect = cell.rectTransform;
                rect.anchorMin = new Vector2(col / (float)cols, 1f - (row + 1) / (float)rows);
                rect.anchorMax = new Vector2((col + 1) / (float)cols, 1f - row / (float)rows);
                rect.offsetMin = new Vector2(5f, 5f);
                rect.offsetMax = new Vector2(-5f, -5f);

                List<float?> values = shown.Select(s => (float?)s.Criteria.FirstOrDefault(cs => cs != null && cs.Id == id)?.Score).ToList();
                float first = values.First(v => v.HasValue).Value;
                float last = values.Last(v => v.HasValue).Value;
                int present = values.Count(v => v.HasValue);

                Text name = Label("Name", rect, 19, CardParts.CreamColor);
                name.text = Lang.T(labels[id]);
                name.alignment = TextAnchor.MiddleLeft;
                name.horizontalOverflow = HorizontalWrapMode.Overflow;
                Anchor(name.rectTransform, new Vector2(0.04f, 0.68f), new Vector2(0.6f, 0.97f));

                Text value = Label("Value", rect, 19, CardParts.CreamColor);
                value.supportRichText = true;
                value.alignment = TextAnchor.MiddleRight;
                if (present > 1)
                {
                    float delta = last - first;
                    Color deltaColor = Mathf.Abs(delta) < 0.05f ? NeutralColor : delta > 0 ? GoodColor : BadColor;
                    value.text = $"{Num(first, "0.0")} → {Num(last, "0.0")}  <color={Hex(deltaColor)}>{Signed(delta)}</color>";
                }
                else
                {
                    value.text = Num(last, "0.0");
                }
                Anchor(value.rectTransform, new Vector2(0.55f, 0.68f), new Vector2(0.96f, 0.97f));

                Image well = CardParts.CreateRoundedImage("Well", rect, TrackColor, 7, false);
                Anchor(well.rectTransform, new Vector2(0.04f, 0.09f), new Vector2(0.96f, 0.64f));
                RectTransform chart = NewRect("Mini Chart", well.transform);
                Stretch(chart, 2f, 2f);
                miniCharts.Add((chart, values));
            }
        }

        // ---------- Right: summary ----------

        void BuildSummary(List<SessionReport> shown)
        {
            RectTransform card = FrameCard("Summary", new Vector2(0.7f, 0.1f), new Vector2(0.97f, 0.83f));
            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(24, 24, 20, 20);
            layout.spacing = 8;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Heading(card, "Summary");
            Text stats = Label("Stats", card, 21, CardParts.CreamColor);
            stats.supportRichText = true;
            stats.lineSpacing = 1.15f;
            stats.text = SummaryText(shown);
            Spacer(card, 12);

            Heading(card, "Recurring habits");
            Text explain = Label("Explain", card, 18, MutedColor);
            explain.fontStyle = FontStyle.Italic;
            explain.text = Lang.T("In how many of these conversations each unhelpful habit showed up.");
            Text habits = Label("Habits", card, 21, CardParts.CreamColor);
            habits.supportRichText = true;
            habits.lineSpacing = 1.15f;
            habits.text = HabitsText(shown);
        }

        RectTransform FrameCard(string name, Vector2 min, Vector2 max)
        {
            Image hit = Panel(name, view, Color.clear);
            hit.raycastTarget = true;
            RectTransform rect = hit.rectTransform;
            Anchor(rect, min, max);
            Image shadow = CardParts.CreateBacking(rect, "Shadow", CardParts.ShadowSprite(), CardParts.ShadowColor, 0f);
            shadow.rectTransform.offsetMin = new Vector2(-24, -32);
            shadow.rectTransform.offsetMax = new Vector2(24, 14);
            CardParts.CreateBacking(rect, "Rim", CardParts.Rounded(16), CardParts.RimColor, 0f);
            CardParts.CreateBacking(rect, "Fill", CardParts.Rounded(15), CardColor, 1.5f);
            return rect;
        }

        string SummaryText(List<SessionReport> shown)
        {
            int n = shown.Count;
            if (n == 0)
                return $"<color=#{CardParts.MutedHex}>{Lang.T("No conversations yet.")}</color>";

            var lines = new List<string>();
            int shortOnes = shown.Count(s => !s.Complete);
            lines.Add($"{Lang.T("Conversations played:")}  <b>{n}</b>" +
                      (shortOnes > 0 ? $"  <color=#{CardParts.MutedHex}>{Lang.F($"({shortOnes} cut short)")}</color>" : ""));

            SessionReport best = shown.OrderByDescending(s => Fraction(s)).First();
            lines.Add($"{Lang.T("Best total:")}  <color={Hex(ScoreColor(Fraction(best)))}><b>{best.Total}</b></color> / {best.MaxTotal}" +
                      (selected == null ? $"  <color=#{CardParts.MutedHex}>({Escape(Lang.T(CharacterName(best.CharacterId)))})</color>" : ""));

            int k = n >= 6 ? 3 : n / 2;
            if (k == 0)
            {
                lines.Add($"{Lang.T("Average trend:")}  <color=#{CardParts.MutedHex}>{Lang.T("needs at least 2 conversations")}</color>");
            }
            else
            {
                bool uniform = UniformMax(shown);
                Func<SessionReport, float> score = s => uniform ? s.Total : Fraction(s) * 100f;
                float firstAvg = shown.Take(k).Average(score);
                float lastAvg = shown.Skip(n - k).Average(score);
                float diff = lastAvg - firstAvg;
                string unit = uniform ? "" : "%";
                Color c = Mathf.Abs(diff) < 0.05f ? NeutralColor : diff > 0 ? GoodColor : BadColor;
                lines.Add(Lang.F($"Average, first {k} vs last {k}:") + "\n" +
                          $"   <b>{Num(firstAvg, "0.#")}{unit}</b>  →  <b>{Num(lastAvg, "0.#")}{unit}</b>   <color={Hex(c)}>{Signed(diff)}</color>");
            }

            var ending = shown.GroupBy(s => s.EndReason ?? "")
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Max(s => s.Started))
                .First();
            lines.Add($"{Lang.T("Most common ending:")}\n   <b>{DescribeEnd(ending.Key)}</b>  <color=#{CardParts.MutedHex}>{Lang.F($"({ending.Count()} of {n})")}</color>");
            return string.Join("\n\n", lines);
        }

        string HabitsText(List<SessionReport> shown)
        {
            int n = shown.Count;
            if (n == 0 || analysis == null)
                return $"<color=#{CardParts.MutedHex}>-</color>";

            // Same source as the report's patterns: the per-session TagCounts.
            var counts = analysis.Behaviours
                .Where(b => b != null && b.Polarity == "negative" && !string.IsNullOrEmpty(b.Id))
                .Select(b => (id: b.Id, sessions: shown.Count(s => s.TagCounts != null && s.TagCounts.TryGetValue(b.Id, out int c) && c > 0)))
                .Where(x => x.sessions > 0)
                .OrderByDescending(x => x.sessions)
                .ThenBy(x => x.id, StringComparer.Ordinal)
                .Take(6)
                .ToList();
            if (counts.Count == 0)
                return $"<color={Hex(GoodColor)}>{Lang.T("None of the unhelpful habits showed up. Well done.")}</color>";

            return string.Join("\n", counts.Select(x =>
                $"<color={Hex(BadColor)}>{Capitalize(Pretty(x.id))}</color> — {(n == 1 ? Lang.F($"{x.sessions} of {n} session") : Lang.F($"{x.sessions} of {n} sessions"))}"));
        }

        // ---------- Charts (built from Images, see UiShapes) ----------

        void DrawTotalChart(List<SessionReport> shown)
        {
            if (totalChart == null || shown.Count == 0)
                return;
            RectTransform chart = totalChart;
            float w = chart.rect.width, h = chart.rect.height;
            if (w <= 0 || h <= 0)
                return;
            var origin = Vector2.zero; // bottom-left corner
            const float inset = 14f;
            int n = shown.Count;

            UiShapes.Line(chart, origin, new Vector2(0f, 0f), new Vector2(w, 0f), 2f, CardParts.WithAlpha(CardParts.AmberColor, 0.35f));
            UiShapes.Line(chart, origin, new Vector2(0f, h * 0.5f), new Vector2(w, h * 0.5f), 1.5f, GuideColor);
            UiShapes.Line(chart, origin, new Vector2(0f, h), new Vector2(w, h), 1f, CardParts.WithAlpha(CardParts.AmberColor, 0.12f));

            Vector2 P(int i) => new Vector2(X(i, n, w, inset), Mathf.Clamp01(Fraction(shown[i])) * h);

            for (int i = 0; i + 1 < n; i++)
                UiShapes.Line(chart, origin, P(i), P(i + 1), 3f, AccentColor);

            float dot = n <= 12 ? 13f : n <= 24 ? 10f : 8f;
            for (int i = 0; i < n; i++)
            {
                SessionReport s = shown[i];
                UiShapes.Dot(chart, origin, P(i), dot, s.Complete ? ScoreColor(Fraction(s)) : MutedColor);
                if (n <= 12)
                {
                    Text value = Label("Value " + (i + 1), chart, 17, CardParts.CreamColor);
                    value.fontStyle = FontStyle.Bold;
                    value.alignment = TextAnchor.MiddleCenter;
                    value.text = s.Total.ToString(CultureInfo.InvariantCulture);
                    Place(value.rectTransform, Vector2.zero, new Vector2(60f, 24f));
                    value.rectTransform.anchoredPosition = P(i) + new Vector2(0f, 19f);
                }
            }

            // Session numbers; thinned so at most ~15 labels fit under the axis.
            int step = Mathf.Max(1, Mathf.CeilToInt(n / 15f));
            for (int i = 0; i < n; i++)
            {
                bool show = i % step == 0 || (i == n - 1 && (n - 1) % step > step / 2);
                if (!show)
                    continue;
                Text label = Label("X " + (i + 1), chart, 17, MutedColor);
                label.alignment = TextAnchor.MiddleCenter;
                label.text = (i + 1).ToString(CultureInfo.InvariantCulture);
                Place(label.rectTransform, Vector2.zero, new Vector2(48f, 24f));
                label.rectTransform.anchoredPosition = new Vector2(X(i, n, w, inset), -16f);
            }
        }

        // values: 1..5 per session (null = criterion not scored in that session), same x as the total chart.
        void DrawMiniChart(RectTransform chart, List<float?> values)
        {
            float w = chart.rect.width, h = chart.rect.height;
            if (w <= 0 || h <= 0)
                return;
            var origin = Vector2.zero;
            const float inset = 8f;
            int n = values.Count;

            UiShapes.Line(chart, origin, new Vector2(0f, h * 0.5f), new Vector2(w, h * 0.5f), 1f, GuideColor);

            Vector2 P(int i) => new Vector2(X(i, n, w, inset), Mathf.Clamp01((values[i].Value - 1f) / 4f) * h);

            int previous = -1;
            for (int i = 0; i < n; i++)
            {
                if (!values[i].HasValue)
                    continue;
                if (previous >= 0)
                    UiShapes.Line(chart, origin, P(previous), P(i), 2f, AccentColor);
                previous = i;
            }
            float dot = n <= 15 ? 7f : 5f;
            for (int i = 0; i < n; i++)
            {
                if (values[i].HasValue)
                    UiShapes.Dot(chart, origin, P(i), dot, ScoreColor((values[i].Value - 1f) / 4f));
            }
        }

        static float X(int i, int n, float w, float inset)
        {
            return n > 1 ? inset + i * (w - 2f * inset) / (n - 1) : w * 0.5f;
        }

        // ---------- Data helpers ----------

        static float Fraction(SessionReport s)
        {
            return s.Total / (float)Math.Max(1, s.MaxTotal);
        }

        static bool UniformMax(List<SessionReport> shown)
        {
            return shown.Count > 0 && shown.All(s => s.MaxTotal == shown[0].MaxTotal);
        }

        int CharacterOrder(string id)
        {
            if (data == null)
                return int.MaxValue;
            int index = data.Characters.FindIndex(c => c != null && c.Id == id);
            return index < 0 ? int.MaxValue : index;
        }

        string CharacterName(string id)
        {
            string name = data?.FindCharacter(id)?.Name;
            if (!string.IsNullOrEmpty(name))
                return name;
            SessionReport last = all.LastOrDefault(s => s.CharacterId == id);
            return !string.IsNullOrEmpty(last?.CharacterName) ? last.CharacterName : Pretty(id);
        }

        string CharacterDifficulty(string id)
        {
            string difficulty = data?.FindCharacter(id)?.Difficulty;
            return !string.IsNullOrEmpty(difficulty) ? difficulty : all.LastOrDefault(s => s.CharacterId == id)?.Difficulty;
        }

        string DescribeEnd(string reason)
        {
            switch (reason)
            {
                case ConversationSession.EndTurnLimit: return Lang.T("Ran its full length");
                case ConversationSession.EndBoundaryStrikes: return Lang.T("Ended early: too many boundaries crossed");
                case ConversationSession.EndRapportLost:
                    return selected != null ? Lang.F($"{Escape(CharacterName(selected))} lost interest and left") : Lang.T("The character lost interest and left");
                case "player_left_early": return Lang.T("You left early");
                case "player_ended": return Lang.T("You ended the conversation");
                case "":
                case "unknown": return Lang.T("Unknown");
                default: return Capitalize(Pretty(reason));
            }
        }

        // ---------- UI helpers (copied from ReportUI) ----------

        Text Heading(Transform parent, string text)
        {
            Text t = Label("Heading", parent, 22, AccentColor);
            t.fontStyle = FontStyle.Bold;
            t.text = Lang.T(text);
            return t;
        }

        static void Spacer(Transform parent, float height)
        {
            var go = new GameObject("Spacer", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            go.AddComponent<LayoutElement>().preferredHeight = height;
        }

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        static Color ScoreColor(float fraction)
        {
            return fraction < 0.4f ? BadColor : fraction < 0.7f ? MidColor : GoodColor;
        }

        static string Pretty(string id)
        {
            return Lang.T((id ?? "").Replace('_', ' '));
        }

        static string Capitalize(string s)
        {
            return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        static string Num(float value, string format)
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        static string Signed(float value)
        {
            return value.ToString("+0.0;-0.0;±0.0", CultureInfo.InvariantCulture);
        }

        static string Hex(Color c)
        {
            return "#" + ColorUtility.ToHtmlStringRGB(c);
        }

        // Names from data files must not be read as rich-text tags.
        static string Escape(string s)
        {
            return (s ?? "").Replace("<", "‹").Replace(">", "›");
        }

        Image Panel(string name, Transform parent, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var image = go.GetComponent<Image>();
            image.color = color;
            return image;
        }

        Text Label(string name, Transform parent, int size, Color color, Font face = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = face != null ? face : font;
            text.fontSize = size;
            text.color = color;
            text.lineSpacing = 1.12f;
            text.supportRichText = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        static void Place(RectTransform rect, Vector2 anchor, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = size;
        }

        static void Anchor(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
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
