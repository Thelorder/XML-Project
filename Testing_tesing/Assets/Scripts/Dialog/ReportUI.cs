using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dialog
{
    // End-of-conversation report, built in code like ChatUI. Three columns:
    //   left   - total score, skills radar, one bar per rubric criterion, message breakdown bar
    //   middle - rapport curve and the player's messages ("!" = flagged); click one for details
    //   right  - the technique the player practised, overview, strengths, weaknesses, hint (with a rewritten line), recurring habits
    public class ReportUI : MonoBehaviour
    {
        static readonly Color BackdropColor = new Color(0.05f, 0.05f, 0.06f, 0.97f);
        static readonly Color CardColor = new Color(0.11f, 0.11f, 0.12f, 1f);
        static readonly Color RowColor = new Color(0.16f, 0.16f, 0.18f, 1f);
        static readonly Color TrackColor = new Color(1f, 1f, 1f, 0.08f);
        static readonly Color AccentColor = new Color(0.33f, 0.62f, 0.95f, 1f);
        static readonly Color MutedColor = new Color(0.6f, 0.6f, 0.62f);
        public static readonly Color GoodColor = new Color(0.45f, 0.8f, 0.5f);
        public static readonly Color BadColor = new Color(0.92f, 0.36f, 0.33f);
        static readonly Color MidColor = new Color(1f, 0.72f, 0.3f);
        static readonly Color NeutralColor = new Color(0.6f, 0.6f, 0.65f);

        Font font;
        RectTransform root;

        // Rebuilt on every Show.
        RectTransform content;
        Text detailText;
        RectTransform detailList;
        // The message in the details box, and the button to say it differently; null = there is none.
        TurnRecord selected;
        GameObject tryAgainButton;
        // Drawn after layout, when its size is known.
        RectTransform rapportChart;
        AnalysisDefinition analysis;
        SessionReport report;
        Action onClosed;
        Action<TurnRecord> onTryAgain;
        TechniqueUse practised;
        int shownFrame;

        // Another window lies on top: its keys are not for the report.
        public bool Covered { private get; set; }

        void Awake()
        {
            font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            BuildShell();
            root.gameObject.SetActive(false);
        }

        void Update()
        {
            if (Covered)
                shownFrame = Time.frameCount;
            if (!root.gameObject.activeSelf || Time.frameCount <= shownFrame + 1)
                return;
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && (keyboard.escapeKey.wasPressedThisFrame || keyboard.enterKey.wasPressedThisFrame))
                CloseReport();
        }

        // ---------- Public API ----------

        // tryAgain: opens a line to be said differently; null = the conversation itself is no longer there.
        public void Show(SessionReport newReport, AnalysisDefinition analysisDefinition, Action closed, Action<TurnRecord> tryAgain = null)
        {
            report = newReport;
            analysis = analysisDefinition;
            practised = TechniqueUse.Of(report, analysis);
            onClosed = closed;
            onTryAgain = tryAgain;
            tryAgainButton = null;
            shownFrame = Time.frameCount;

            root.gameObject.SetActive(true);
            if (content != null)
                Destroy(content.gameObject);
            BuildReport();
        }

        void CloseReport()
        {
            root.gameObject.SetActive(false);
            Action closed = onClosed;
            onClosed = null;
            closed?.Invoke();
        }

        // ---------- Layout ----------

        void BuildShell()
        {
            var canvasGo = new GameObject("Report Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 20; // above the chat (10)
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            root = canvasGo.GetComponent<RectTransform>();

            Image backdrop = Panel("Backdrop", root, BackdropColor);
            Stretch(backdrop.rectTransform, 0, 0);
            backdrop.raycastTarget = true; // blocks clicks to anything behind
        }

        void BuildReport()
        {
            var go = new GameObject("Content", typeof(RectTransform));
            content = go.GetComponent<RectTransform>();
            content.SetParent(root, false);
            Stretch(content, 0, 0);

            BuildHeader();
            BuildSkillsColumn(Column("Skills", 0.03f, 0.31f));
            BuildConversationColumn(Column("Conversation", 0.33f, 0.66f));
            BuildFeedbackColumn(Column("Feedback", 0.68f, 0.97f));
            BuildFooter();

            // The rapport chart's lines need its final size, which exists only after layout.
            Canvas.ForceUpdateCanvases();
            DrawRapportChart(rapportChart);
        }

        RectTransform Column(string name, float xMin, float xMax)
        {
            Image card = Panel(name, content, CardColor);
            RectTransform rect = card.rectTransform;
            rect.anchorMin = new Vector2(xMin, 0.1f);
            rect.anchorMax = new Vector2(xMax, 0.86f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var layout = card.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(24, 24, 20, 20);
            layout.spacing = 8;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return rect;
        }

        void BuildHeader()
        {
            Text title = Label("Title", content, 40, Color.white);
            title.fontStyle = FontStyle.Bold;
            title.text = Lang.F($"Conversation with {report.CharacterName}");
            Anchor(title.rectTransform, new Vector2(0.03f, 0.9f), new Vector2(0.7f, 0.97f));

            Text sub = Label("Subtitle", content, 22, MutedColor);
            sub.text = $"{DescribeEnd()}   ·   {Lang.F($"{report.PlayerTurns} of {report.MaxTurns} turns")}   ·   {Lang.T(report.Difficulty)}";
            Anchor(sub.rectTransform, new Vector2(0.03f, 0.865f), new Vector2(0.7f, 0.905f));

            Text total = Label("Total", content, 64, ScoreColor(report.Total / (float)Math.Max(1, report.MaxTotal)));
            total.fontStyle = FontStyle.Bold;
            total.alignment = TextAnchor.MiddleRight;
            total.supportRichText = true;
            total.text = $"{report.Total}<size=28><color=#999999> / {report.MaxTotal}</color></size>";
            Anchor(total.rectTransform, new Vector2(0.7f, 0.895f), new Vector2(0.97f, 0.98f));

            Text previous = Label("Previous", content, 20, MutedColor);
            previous.alignment = TextAnchor.MiddleRight;
            if (report.PreviousTotal.HasValue)
            {
                int diff = report.Total - report.PreviousTotal.Value;
                previous.text = Lang.F($"last time with {report.CharacterName}: {report.PreviousTotal.Value}  ({diff:+0;-0;±0})");
            }
            else
            {
                previous.text = Lang.F($"first recorded conversation with {report.CharacterName}");
            }
            Anchor(previous.rectTransform, new Vector2(0.6f, 0.865f), new Vector2(0.97f, 0.9f));
        }

        void BuildFooter()
        {
            Text note = Label("Note", content, 20, MutedColor);
            note.fontStyle = FontStyle.Italic;
            var notes = new List<string>();
            if (!report.EvaluatorOk)
                notes.Add(Lang.T("The coach model could not finish, so scores are based on the per-message analysis only."));
            if (!report.Complete)
                notes.Add(Lang.F($"Short conversation ({report.PlayerTurns} of at least {report.MinTurns} turns): scores are held back."));
            if (report.PartlyEnglish)
                notes.Add(Lang.T("The translator did not answer, so part of the feedback is in English."));
            note.text = string.Join("  ", notes);
            Anchor(note.rectTransform, new Vector2(0.03f, 0.03f), new Vector2(0.75f, 0.08f));

            Image bg = Panel("Continue", content, AccentColor);
            Anchor(bg.rectTransform, new Vector2(0.82f, 0.025f), new Vector2(0.97f, 0.08f));
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(CloseReport);
            Text label = Label("Label", bg.transform, 26, Color.white);
            label.text = Lang.T("Continue");
            label.fontStyle = FontStyle.Bold;
            label.alignment = TextAnchor.MiddleCenter;
            Stretch(label.rectTransform, 0, 0);
        }

        // ---------- Left: skills ----------

        void BuildSkillsColumn(RectTransform column)
        {
            Heading(column, "Skills");

            // Radar with a fixed size, centred, so every position is known right away.
            var holder = new GameObject("Radar Holder", typeof(RectTransform));
            holder.transform.SetParent(column, false);
            holder.AddComponent<LayoutElement>().preferredHeight = 290;
            var radarGo = new GameObject("Radar", typeof(RectTransform));
            radarGo.transform.SetParent(holder.transform, false);
            var radar = (RectTransform)radarGo.transform;
            Place(radar, new Vector2(0.5f, 0.5f), new Vector2(190, 190));
            DrawRadar(radar, report.Criteria.Select(c => (c.Score - 1f) / 4f).ToArray(), 95f);
            for (int i = 0; i < report.Criteria.Count; i++)
            {
                Text t = Label("Axis " + i, radar, 17, MutedColor);
                t.alignment = TextAnchor.MiddleCenter;
                t.text = Lang.T(report.Criteria[i].Label);
                Place(t.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(170, 44));
                t.rectTransform.anchoredPosition = RadarPoint(i, report.Criteria.Count, 95f * 1.3f);
            }

            foreach (CriterionScore c in report.Criteria)
                CriterionRow(column, c);

            Heading(column, "Your messages");
            BuildBreakdown(column);
        }

        void CriterionRow(RectTransform parent, CriterionScore c)
        {
            Image bg = Panel("Criterion " + c.Id, parent, RowColor);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(() => ShowCriterionDetail(c));
            var layout = bg.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(12, 12, 6, 6);
            layout.spacing = 8;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            Text label = Label("Label", bg.transform, 20, Color.white);
            label.text = Lang.T(c.Label);
            label.gameObject.AddComponent<LayoutElement>().preferredWidth = 210;

            Image track = Panel("Track", bg.transform, TrackColor);
            var trackLayout = track.gameObject.AddComponent<LayoutElement>();
            trackLayout.flexibleWidth = 1;
            trackLayout.preferredHeight = 14;
            Image fill = Panel("Fill", track.transform, ScoreColor((c.Score - 1f) / 4f));
            fill.rectTransform.anchorMin = Vector2.zero;
            fill.rectTransform.anchorMax = new Vector2(c.Score / 5f, 1f);
            fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;

            Text value = Label("Value", bg.transform, 20, Color.white);
            value.alignment = TextAnchor.MiddleRight;
            value.text = c.Score.ToString("0.0");
            value.gameObject.AddComponent<LayoutElement>().preferredWidth = 44;
        }

        void BuildBreakdown(RectTransform parent)
        {
            int positive = 0, negative = 0, neutral = 0;
            foreach (TurnRecord t in report.Turns)
            {
                foreach (string tag in t.Tags)
                {
                    string polarity = analysis.FindBehaviour(tag)?.Polarity;
                    if (polarity == "positive") positive++;
                    else if (polarity == "negative") negative++;
                    else neutral++;
                }
            }

            var row = new GameObject("Breakdown", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            row.AddComponent<LayoutElement>().preferredHeight = 90;
            var layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 24;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = false;

            // Segmented bar: one part per kind of label, widths proportional to the counts.
            var bar = new GameObject("Bar", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            bar.transform.SetParent(row.transform, false);
            var barElement = bar.AddComponent<LayoutElement>();
            barElement.preferredWidth = 170;
            barElement.preferredHeight = 22;
            var barLayout = bar.GetComponent<HorizontalLayoutGroup>();
            barLayout.spacing = 2;
            barLayout.childControlWidth = barLayout.childControlHeight = true;
            barLayout.childForceExpandWidth = false;
            barLayout.childForceExpandHeight = true;
            int total = positive + neutral + negative;
            if (total == 0)
                BarPart(bar.transform, 1, TrackColor);
            BarPart(bar.transform, positive, GoodColor);
            BarPart(bar.transform, neutral, NeutralColor);
            BarPart(bar.transform, negative, BadColor);

            Text legend = Label("Legend", row.transform, 20, Color.white);
            legend.supportRichText = true;
            legend.text = $"<color={Hex(GoodColor)}>■</color>  {Lang.T("Helpful moves")}   {positive}\n" +
                          $"<color={Hex(NeutralColor)}>■</color>  {Lang.T("Neutral")}   {neutral}\n" +
                          $"<color={Hex(BadColor)}>■</color>  {Lang.T("Hurt rapport")}   {negative}";
            legend.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1;
        }

        // ---------- Middle: conversation ----------

        void BuildConversationColumn(RectTransform column)
        {
            Heading(column, Lang.F($"Rapport with {report.CharacterName}"));
            var chartGo = new GameObject("Rapport Chart", typeof(RectTransform));
            chartGo.transform.SetParent(column, false);
            chartGo.AddComponent<LayoutElement>().preferredHeight = 130;
            rapportChart = (RectTransform)chartGo.transform;
            if (report.StartChange != 0)
            {
                Text start = Label("Start", column, 18, MutedColor);
                start.fontStyle = FontStyle.Italic;
                start.text = report.StartChange > 0
                    ? Lang.F($"Started {report.StartChange} points higher than usual: {report.CharacterName} remembered your last conversation fondly.")
                    : Lang.F($"Started {-report.StartChange} points lower than usual: {report.CharacterName} had not forgotten how your last conversation went.");
            }

            Heading(column, "Messages  (click one for details)");
            RectTransform list = ScrollList(column, flexible: true);
            foreach (TurnRecord t in report.Turns)
                MessageRow(list, t);

            Image detailBg = Panel("Details", column, RowColor);
            detailBg.gameObject.AddComponent<LayoutElement>().preferredHeight = 210;
            detailBg.gameObject.AddComponent<RectMask2D>();
            // Scrolls: a line with several labels has more to explain than fits.
            detailList = ScrollList(detailBg.transform as RectTransform, flexible: false);
            Stretch((RectTransform)detailList.parent, 14, 10);
            detailText = Label("Text", detailList, 19, Color.white);
            detailText.supportRichText = true;
            detailText.alignment = TextAnchor.UpperLeft;

            if (onTryAgain != null && report.Turns.Count > 0)
                tryAgainButton = TryAgainButton(column, Lang.T("Say this line differently"), () => onTryAgain(selected)).gameObject;

            TurnRecord first = report.Turns.FirstOrDefault(t => t.Flagged) ?? report.Turns.FirstOrDefault();
            if (first != null)
                ShowTurnDetail(first);
            else
                detailText.text = $"<color=#999999>{Lang.T("No messages.")}</color>";
        }

        Button TryAgainButton(Transform parent, string text, Action onClick)
        {
            Image bg = Panel("Try Again", parent, AccentColor);
            bg.gameObject.AddComponent<LayoutElement>().minHeight = 42;
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(() => onClick());
            Text label = Label("Label", bg.transform, 21, Color.white);
            label.text = text;
            label.fontStyle = FontStyle.Bold;
            label.alignment = TextAnchor.MiddleCenter;
            Stretch(label.rectTransform, 0, 0);
            return button;
        }

        // ---------- Charts (built from Images, see UiShapes) ----------

        // values 0..1 per spoke; radius in pixels; drawn around the centre of parent.
        void DrawRadar(RectTransform parent, float[] values, float radius)
        {
            var centre = new Vector2(0.5f, 0.5f);
            int n = values.Length;
            if (n < 3)
                return;
            var grid = new Color(1f, 1f, 1f, 0.12f);
            for (int ring = 1; ring <= 4; ring++)
            {
                for (int i = 0; i < n; i++)
                    UiShapes.Line(parent, centre, RadarPoint(i, n, radius * ring / 4f), RadarPoint((i + 1) % n, n, radius * ring / 4f), 1.5f, grid);
            }
            for (int i = 0; i < n; i++)
                UiShapes.Line(parent, centre, Vector2.zero, RadarPoint(i, n, radius), 1.5f, grid);

            var edge = new Color(AccentColor.r, AccentColor.g, AccentColor.b, 0.95f);
            for (int i = 0; i < n; i++)
            {
                Vector2 a = RadarPoint(i, n, radius * Mathf.Clamp01(values[i]));
                Vector2 b = RadarPoint((i + 1) % n, n, radius * Mathf.Clamp01(values[(i + 1) % n]));
                UiShapes.Line(parent, centre, a, b, 3f, edge);
            }
            for (int i = 0; i < n; i++)
                UiShapes.Dot(parent, centre, RadarPoint(i, n, radius * Mathf.Clamp01(values[i])), 8f, ScoreColor(values[i]));
        }

        // Spoke i of n, clockwise from the top, at the given distance from the centre.
        static Vector2 RadarPoint(int i, int n, float distance)
        {
            float angle = Mathf.PI * 0.5f - i * 2f * Mathf.PI / n;
            return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;
        }

        // Rapport after each turn (0..100), with the cold and warm zones shaded; strikes in red.
        void DrawRapportChart(RectTransform chart)
        {
            float w = chart.rect.width, h = chart.rect.height;
            var origin = Vector2.zero; // bottom-left corner
            UiShapes.Band(chart, new Vector2(0f, 0f), new Vector2(1f, report.ColdBelow / 100f), new Color(0.35f, 0.55f, 0.95f, 0.14f));
            UiShapes.Band(chart, new Vector2(0f, report.WarmAbove / 100f), new Vector2(1f, 1f), new Color(1f, 0.68f, 0.28f, 0.14f));
            if (w <= 0 || h <= 0)
                return;

            var values = new List<float> { report.StartRapport };
            var strikes = new List<bool> { false };
            values.AddRange(report.Turns.Select(t => t.RapportAfter));
            strikes.AddRange(report.Turns.Select(t => t.Strike));
            float step = values.Count > 1 ? w / (values.Count - 1) : 0f;
            Vector2 P(int i) => new Vector2(values.Count > 1 ? i * step : w * 0.5f, Mathf.Clamp(values[i], 0f, 100f) / 100f * h);

            var lineColor = new Color(1f, 0.86f, 0.55f);
            for (int i = 0; i + 1 < values.Count; i++)
                UiShapes.Line(chart, origin, P(i), P(i + 1), 3f, lineColor);
            for (int i = 0; i < values.Count; i++)
                UiShapes.Dot(chart, origin, P(i), strikes[i] ? 12f : 7f, strikes[i] ? BadColor : lineColor);
        }

        static void BarPart(Transform bar, int count, Color color)
        {
            if (count <= 0)
                return;
            var go = new GameObject("Part", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(bar, false);
            go.GetComponent<Image>().color = color;
            go.GetComponent<Image>().raycastTarget = false;
            go.AddComponent<LayoutElement>().flexibleWidth = count;
        }

        void MessageRow(RectTransform list, TurnRecord t)
        {
            Image bg = Panel("Turn " + t.Number, list, RowColor);
            var button = bg.gameObject.AddComponent<Button>();
            button.targetGraphic = bg;
            button.onClick.AddListener(() => ShowTurnDetail(t));
            var layout = bg.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(12, 12, 8, 8);
            layout.spacing = 2;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            Text line = Label("Line", bg.transform, 19, Color.white);
            line.supportRichText = true;
            string flag = t.Flagged ? $"<color={Hex(BadColor)}><b>!</b></color>  " : "    ";
            line.text = $"{flag}<color=#999999>{t.Number}.</color>  {WithActions(t.PlayerShown ?? t.Player ?? Lang.T("(not stored)"))}";

            Text tags = Label("Tags", bg.transform, 16, MutedColor);
            tags.supportRichText = true;
            string delta = t.AnalysisFailed ? Lang.T("not analysed") : $"{t.Delta:+0;-0;±0}";
            string star = t.Technique && !t.Tags.Contains(BehaviourDefinition.Trick) ? $"<color={Hex(GoodColor)}><b>★ {Lang.T(practised?.Technique.Name)}</b></color>  ·  " : "";
            tags.text = $"       {star}{TagList(t)}   <color={Hex(t.Delta > 0 ? GoodColor : t.Delta < 0 ? BadColor : MutedColor)}>{delta}</color>";
        }

        void ShowTurnDetail(TurnRecord t)
        {
            selected = t;
            if (tryAgainButton != null)
                tryAgainButton.SetActive(true);
            var lines = new List<string>();
            lines.Add($"<b>{Lang.F($"Message {t.Number}")}</b>   {Lang.F($"rapport {t.RapportAfter:0} ({t.Delta:+0;-0;±0})")}{(t.Strike ? $"   <color={Hex(BadColor)}>{Lang.T("strike")}</color>" : "")}");
            if (t.Npc != null)
                lines.Add($"<color=#ffdb8c>{Lang.T(report.CharacterName)}:</color> {WithActions(t.NpcShown ?? report.ForPlayer(t.Npc))}");
            foreach (string flag in t.Flags)
                lines.Add($"<color={Hex(BadColor)}>!</color> {Escape(report.ForPlayer(flag))}");
            string found = Findings(t, analysis, report);
            if (found.Length > 0)
                lines.Add(found);
            if (t.AnalysisFailed)
                lines.Add($"<color=#999999>{Lang.T("This message could not be analysed.")}</color>");
            SetDetail(lines);
        }

        // Everything the analyzer saw in a line, with the explanation for the player.
        public static string Findings(TurnRecord t, AnalysisDefinition analysis, SessionReport report)
        {
            var lines = new List<string>();
            if (t.Technique && !t.Tags.Contains(BehaviourDefinition.Trick))
                lines.Add($"<color={Hex(GoodColor)}>★ {Lang.F($"You used your technique: {analysis.FindTechnique(report.Technique)?.Name}")}</color>");
            else if (t.Moment == PracticeMoments.Passed)
                lines.Add($"<color={Hex(MidColor)}>{Lang.F($"A good moment for your technique went by: {analysis.FindTechnique(report.Technique)?.Name}")}</color>");
            foreach (string tag in t.Tags)
            {
                BehaviourDefinition b = analysis.FindBehaviour(tag);
                lines.Add($"<color={Hex(PolarityColor(tag, analysis))}>{Pretty(tag)}</color>: {Escape(Lang.T(!string.IsNullOrEmpty(b?.Explain) ? b.Explain : b?.Description ?? ""))}");
            }
            if (t.Cue == "noticed") lines.Add($"<color={Hex(GoodColor)}>{Lang.F($"Noticed how {report.CharacterName} was feeling")}</color>");
            if (t.Cue == "missed") lines.Add($"<color={Hex(BadColor)}>{Lang.F($"Missed a hint about how {report.CharacterName} was feeling")}</color>");
            if (t.Boundary != null) lines.Add($"<color={Hex(BadColor)}>{Lang.F($"Crossed a boundary: {Pretty(t.Boundary)}")}{(t.Strike ? "" : " " + Lang.T("(first time: a warning, no strike)"))}</color>");
            foreach (TriggerHit h in t.Triggers)
                lines.Add($"<color={Hex(h.HandledWell ? GoodColor : BadColor)}>{(h.HandledWell ? Lang.F($"Touched on {Pretty(h.Id)} (well)") : Lang.F($"Touched on {Pretty(h.Id)} (badly)"))}</color>");
            return string.Join("\n", lines);
        }

        void ShowCriterionDetail(CriterionScore c)
        {
            if (tryAgainButton != null)
                tryAgainButton.SetActive(false);
            var lines = new List<string>();
            lines.Add($"<b>{Lang.T(c.Label)}</b>   {c.Score:0.0} / 5   <color=#999999>{Lang.F($"(coach {(c.EvaluatorScore.HasValue ? c.EvaluatorScore.Value.ToString("0") : "-")}, message analysis {c.LabelScore:0.0})")}</color>");
            if (!string.IsNullOrEmpty(c.Comment))
                lines.Add(Escape(report.ForPlayer(c.Comment)));
            if (c.EvidenceLine > 0 && !string.IsNullOrEmpty(c.EvidenceQuote))
            {
                TurnRecord turn = report.Turns.FirstOrDefault(t => t.Line == c.EvidenceLine);
                string where = turn != null ? Lang.F($"message {turn.Number}") : Lang.F($"line {c.EvidenceLine}");
                // The coach quotes the English; a Bulgarian player gets the whole message as they wrote it.
                string quote = turn?.PlayerShown ?? c.EvidenceQuote;
                bool exact = c.EvidenceVerified || turn?.PlayerShown != null;
                lines.Add($"<color=#999999>{Lang.T("Evidence")} ({where}{(exact ? "" : ", " + Lang.T("not found word for word"))}):</color> \"{Escape(quote)}\"");
            }
            SetDetail(lines);
        }

        void SetDetail(List<string> lines)
        {
            detailText.text = string.Join("\n", lines);
            detailList.anchoredPosition = Vector2.zero; // back to the top
        }

        // ---------- Right: feedback ----------

        void BuildFeedbackColumn(RectTransform column)
        {
            RectTransform list = ScrollList(column, flexible: true);
            if (practised != null)
            {
                Section(list, "Your technique", DescribePractice());
                BuildMoments(list);
            }

            if (report.EvaluatorOk)
            {
                Section(list, "Overview", Escape(report.ForPlayer(report.Overview)));
                Section(list, "What went well", Bullets(report.Strengths, GoodColor, "+"));
                Section(list, "What to work on", Bullets(report.Weaknesses, BadColor, "-"));

                string hint = Escape(report.ForPlayer(report.Recommendation) ?? "");
                TurnRecord rewritten = report.Turns.FirstOrDefault(t => t.Line == report.RewriteLine);
                if (rewritten != null && !string.IsNullOrEmpty(report.RewriteText))
                {
                    hint += $"\n\n<color=#999999>{Lang.F($"Instead of (message {rewritten.Number}):")}</color>\n<i>\"{Escape(rewritten.PlayerShown ?? rewritten.Player)}\"</i>" +
                            $"\n<color=#999999>{Lang.T("you could say:")}</color>\n<color={Hex(GoodColor)}>\"{Escape(report.ForPlayer(report.RewriteText))}\"</color>";
                }
                Section(list, "Hint", hint);
                // Not twice: a moment that went by has its own button already.
                if (rewritten != null && onTryAgain != null && (practised == null || !practised.Missed.Take(MaxMoments).Contains(rewritten)))
                {
                    TryAgainButton(list, Lang.F($"Try message {rewritten.Number} again"), () => onTryAgain(rewritten));
                    Spacer(list, 8);
                }
            }
            else
            {
                Section(list, "Overview", Lang.T("Detailed feedback is not available for this conversation. " +
                    "The scores on the left come from the per-message analysis; click a message to see what was noticed."));
            }

            if (report.Patterns.Count > 0)
            {
                var lines = report.Patterns.Select(p =>
                {
                    string name = $"<color={Hex(p.Repeated ? BadColor : GoodColor)}>{Pretty(p.Behaviour)}</color>";
                    return p.Repeated
                        ? Lang.F($"{name}: again this time (also in {p.Sessions} of your last {p.OutOf} conversations)")
                        : Lang.F($"{name}: avoided this time (it showed up in {p.Sessions} of your last {p.OutOf})");
                });
                Section(list, "Recurring habits", string.Join("\n", lines));
            }
        }

        // Where the player used what they were practising, did the opposite, or missed a chance.
        string DescribePractice()
        {
            TechniqueDefinition t = practised.Technique;
            bool noMoment = practised.Taken.Count + practised.Missed.Count == 0;
            string Numbers(List<TurnRecord> turns) => string.Join(", ", turns.Select(x => x.Number));
            var lines = new List<string> { $"<b>{Escape(Lang.T(t.Name))}</b>: {Escape(Lang.T(t.Tip))}" };
            lines.Add(practised.Used.Count == 0 ? Lang.F($"You did not use it this time. It can sound like this: \"{t.Example}\"")
                : $"<color={Hex(GoodColor)}>★</color>  " + (practised.Used.Count == 1 ? Lang.F($"You used it once, in message {Numbers(practised.Used)}.")
                    : Lang.F($"You used it {practised.Used.Count} times: messages {Numbers(practised.Used)}.")));
            if (practised.TooOften)
                lines.Add($"<color={Hex(MidColor)}><b>!</b></color>  " + Lang.T("That often, it starts to sound like a trick. Once or twice, when it fits, is enough.")
                    + (practised.Tricks.Count > 0 ? " " + Lang.F($"It cost you rapport in these messages: {Numbers(practised.Tricks)}.") : ""));
            if (noMoment && practised.Used.Count == 0)
                lines.Add(Lang.F($"There was no good moment for it. Talk a little longer, or let {report.CharacterName} get to know you first."));
            foreach (TurnRecord turn in practised.Against)
                lines.Add($"<color={Hex(BadColor)}><b>-</b></color>  " + Lang.F($"The opposite of it: message {turn.Number} ({Pretty(turn.Tags.First(t.Against.Contains))})."));
            return string.Join("\n", lines);
        }

        // What the character had said when the technique would have fitted, and another try at the answer.
        void BuildMoments(RectTransform list)
        {
            foreach (TurnRecord turn in practised.Missed.Take(MaxMoments))
            {
                // The first line answers the greeting.
                TurnRecord before = report.Turns.LastOrDefault(t => t.Number < turn.Number);
                string said = before == null ? report.ForPlayer(report.Opening) : before.NpcShown ?? report.ForPlayer(before.Npc);
                Text text = Label("Moment", list, 20, Color.white);
                text.supportRichText = true;
                text.text = $"<color={Hex(MidColor)}><b>!</b></color>  {Lang.F($"A good moment for it, before your message {turn.Number}:")}\n"
                    + $"<color=#ffdb8c>{Lang.T(report.CharacterName)}:</color> {WithActions(said ?? "")}\n"
                    + $"<color=#999999>{Lang.T("You")}:</color> {WithActions(turn.PlayerShown ?? turn.Player ?? Lang.T("(not stored)"))}";
                if (onTryAgain != null)
                    TryAgainButton(list, Lang.F($"Try message {turn.Number} again"), () => onTryAgain(turn));
                Spacer(list, 8);
            }
        }

        const int MaxMoments = 3;

        void Section(RectTransform parent, string title, string body)
        {
            Heading(parent, title);
            Text text = Label("Body", parent, 20, Color.white);
            text.supportRichText = true;
            text.text = string.IsNullOrEmpty(body) ? "<color=#999999>-</color>" : body;
            Spacer(parent, 8);
        }

        // ---------- Helpers ----------

        RectTransform ScrollList(RectTransform parent, bool flexible)
        {
            var viewportGo = new GameObject("Scroll", typeof(RectTransform), typeof(RectMask2D), typeof(ScrollRect));
            viewportGo.transform.SetParent(parent, false);
            var element = viewportGo.AddComponent<LayoutElement>();
            if (flexible)
                element.flexibleHeight = 1;
            // An invisible graphic so the scroll wheel works over empty space too.
            var hit = viewportGo.AddComponent<Image>();
            hit.color = new Color(0, 0, 0, 0);

            var listGo = new GameObject("List", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var list = listGo.GetComponent<RectTransform>();
            list.SetParent(viewportGo.transform, false);
            list.anchorMin = new Vector2(0, 1);
            list.anchorMax = new Vector2(1, 1);
            list.pivot = new Vector2(0.5f, 1);
            list.offsetMin = list.offsetMax = Vector2.zero;
            var layout = listGo.GetComponent<VerticalLayoutGroup>();
            layout.spacing = 6;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            listGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = viewportGo.GetComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30;
            scroll.viewport = (RectTransform)viewportGo.transform;
            scroll.content = list;
            return list;
        }

        void Heading(Transform parent, string text)
        {
            Text t = Label("Heading", parent, 22, AccentColor);
            t.fontStyle = FontStyle.Bold;
            t.text = Lang.T(text);
        }

        static void Spacer(Transform parent, float height)
        {
            var go = new GameObject("Spacer", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            go.AddComponent<LayoutElement>().preferredHeight = height;
        }

        string TagList(TurnRecord t)
        {
            if (t.Tags.Count == 0)
                return $"<color=#777777>{Lang.T("no labels")}</color>";
            return string.Join("  ·  ", t.Tags.Select(tag => $"<color={Hex(PolarityColor(tag, analysis))}>{Pretty(tag)}</color>"));
        }

        static Color PolarityColor(string tag, AnalysisDefinition analysis)
        {
            string polarity = analysis.FindBehaviour(tag)?.Polarity;
            return polarity == "positive" ? GoodColor : polarity == "negative" ? BadColor : NeutralColor;
        }

        string DescribeEnd()
        {
            string name = report.CharacterName;
            switch (report.EndReason)
            {
                case ConversationSession.EndTurnLimit: return Lang.T("Ran its full length");
                case ConversationSession.EndBoundaryStrikes: return Lang.F($"{name} ended it: too many boundaries crossed");
                case ConversationSession.EndRapportLost: return Lang.F($"{name} lost interest and left");
                case "player_left_early": return Lang.T("You left early");
                default: return Lang.T("You ended the conversation");
            }
        }

        string Bullets(List<string> items, Color color, string mark)
        {
            return items.Count == 0 ? null : string.Join("\n", items.Select(s => $"<color={Hex(color)}><b>{mark}</b></color>  {Escape(report.ForPlayer(s))}"));
        }

        static Color ScoreColor(float fraction)
        {
            return fraction < 0.4f ? BadColor : fraction < 0.7f ? MidColor : GoodColor;
        }

        static string Pretty(string id)
        {
            return Lang.T(id.Replace('_', ' '));
        }

        static string Hex(Color c)
        {
            return "#" + ColorUtility.ToHtmlStringRGB(c);
        }

        // Player and model text must not be read as rich-text tags.
        // *Actions* in italics, as in the chat.
        public static string WithActions(string s)
        {
            return string.Join(" ", ActionText.Split(s).Select(p => p.IsAction ? $"<i>{Escape(p.Text.Trim())}</i>" : Escape(p.Text.Trim())));
        }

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

        Text Label(string name, Transform parent, int size, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.color = color;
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
