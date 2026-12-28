using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // The coach writes in English; for a Bulgarian player its feedback is translated before it is shown.
    // The saved session keeps the English, because the characters' memory and the next report read it.
    public static class ReportTranslator
    {
        // Fills report.Translations. What cannot be translated stays English.
        public static ILlmCall Translate(ITranslator translator, SessionReport report, Action onDone)
        {
            var texts = new List<string> { report.Overview, report.Recommendation, report.RewriteText };
            texts.AddRange(report.Strengths);
            texts.AddRange(report.Weaknesses);
            texts.AddRange(report.Criteria.Select(c => c.Comment));
            texts.AddRange(report.Turns.SelectMany(t => t.Flags));
            // Left while the last reply was still being translated.
            texts.AddRange(report.Turns.Where(t => t.NpcShown == null).Select(t => t.Npc));

            var groups = new Queue<List<string>>(InGroups(texts.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct()));
            var call = new Call();
            void Next()
            {
                if (call.Aborted)
                    return;
                if (groups.Count == 0)
                {
                    onDone();
                    return;
                }
                List<string> group = groups.Dequeue();
                call.Current = translator.TranslateWithRetry(group, TranslatedChat.Game, TranslatedChat.Player, results =>
                {
                    for (int i = 0; i < group.Count; i++)
                        report.Translations[group[i]] = results[i];
                    Next();
                }, error =>
                {
                    DialogLog.Warning("[Translator] Part of the report stays English: " + error);
                    report.PartlyEnglish = true;
                    Next();
                });
            }
            Next();
            return call;
        }

        static IEnumerable<List<string>> InGroups(IEnumerable<string> texts)
        {
            var group = new List<string>();
            foreach (string text in texts)
            {
                if (group.Count == GoogleTranslateProtocol.MaxTexts || group.Count > 0 && group.Sum(t => t.Length) + text.Length > GoogleTranslateProtocol.MaxCharacters)
                {
                    yield return group;
                    group = new List<string>();
                }
                group.Add(text);
            }
            if (group.Count > 0)
                yield return group;
        }

        class Call : ILlmCall
        {
            public ILlmCall Current;
            public bool Aborted { get; private set; }

            public void Abort()
            {
                Aborted = true;
                Current?.Abort();
            }
        }
    }
}
