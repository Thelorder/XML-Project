using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dialog
{
    // Setup problems found at startup (StartupChecks), in a panel in the top-right corner.
    // It sits above the login screen so problems are seen before playing, never blocks
    // input, and F1 shows or hides it at any time.
    public class StartupUI : MonoBehaviour
    {
        static readonly Color PanelColor = new Color(0.08f, 0.08f, 0.1f, 0.94f);
        static readonly Color ErrorColor = new Color(0.95f, 0.42f, 0.38f);
        static readonly Color WarningColor = new Color(1f, 0.75f, 0.35f);
        static readonly Color InfoColor = new Color(0.65f, 0.67f, 0.72f);

        GameObject panel;
        Text title;
        Text body;
        bool checking = true;
        readonly List<StartupIssue> issues = new List<StartupIssue>();

        void Awake()
        {
            Build();
            Refresh();
        }

        void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.f1Key.wasPressedThisFrame)
                panel.SetActive(!panel.activeSelf);
        }

        public void Add(IEnumerable<StartupIssue> more, bool finished)
        {
            issues.AddRange(more);
            checking = !finished;
            Refresh();
            // Stays open by itself only when something needs fixing; info lines wait for F1.
            if (issues.Any(i => i.Level != IssueLevel.Info))
                panel.SetActive(true);
            else if (finished)
                panel.SetActive(false);
        }

        // Until something new needs fixing, or F1.
        public void Hide()
        {
            panel.SetActive(false);
        }

        void Refresh()
        {
            int errors = issues.Count(i => i.Level == IssueLevel.Error);
            int warnings = issues.Count(i => i.Level == IssueLevel.Warning);
            if (checking)
                title.text = "Checking setup...";
            else if (errors + warnings == 0)
                title.text = "Setup OK";
            else
                title.text = $"Setup: {errors} problem(s), {warnings} warning(s)";
            title.color = errors > 0 ? ErrorColor : warnings > 0 ? WarningColor : InfoColor;

            var sb = new StringBuilder();
            foreach (StartupIssue issue in issues.OrderByDescending(i => i.Level))
            {
                Color c = issue.Level == IssueLevel.Error ? ErrorColor : issue.Level == IssueLevel.Warning ? WarningColor : InfoColor;
                string mark = issue.Level == IssueLevel.Error ? "x" : issue.Level == IssueLevel.Warning ? "!" : "i";
                sb.Append($"<color=#{ColorUtility.ToHtmlStringRGB(c)}>{mark}</color>  {Escape(issue.Text)}\n");
            }
            sb.Append("\n<i>F1 shows or hides this panel.</i>");
            body.text = sb.ToString();
        }

        void Build()
        {
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvasGo = new GameObject("Startup Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 110; // above the login screen (100)
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            panel = new GameObject("Startup Panel", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            panel.transform.SetParent(canvasGo.transform, false);
            panel.GetComponent<Image>().color = PanelColor;
            panel.GetComponent<Image>().raycastTarget = false;
            var rect = (RectTransform)panel.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 1f);
            rect.anchoredPosition = new Vector2(-20f, -20f);
            rect.sizeDelta = new Vector2(620f, 0f);
            var layout = panel.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(18, 18, 14, 14);
            layout.spacing = 8f;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandHeight = false;
            panel.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            title = Label(panel.transform, font, 22, FontStyle.Bold);
            body = Label(panel.transform, font, 17, FontStyle.Normal);
            body.supportRichText = true;
            body.color = new Color(0.88f, 0.88f, 0.9f);
        }

        static Text Label(Transform parent, Font font, int size, FontStyle style)
        {
            var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.fontStyle = style;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        // Rich text is on: keep XML error messages from opening tags.
        static string Escape(string s)
        {
            return s.Replace("<", "‹").Replace(">", "›");
        }
    }
}
