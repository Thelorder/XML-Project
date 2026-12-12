using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Dialog
{
    // What a character remembers about the player from earlier conversations, built from the
    // saved session reports (no extra storage). It becomes a hidden section of the actor
    // prompt; rapport itself still starts fresh, so scores stay comparable between sessions.
    public static class NpcMemory
    {
        // previous = this player's earlier sessions with this character, newest first.
        // Returns null when they have never met.
        public static string Build(CharacterDefinition c, AnalysisDefinition analysis,
            IReadOnlyList<SessionReport> previous, DateTime now)
        {
            if (previous == null || previous.Count == 0)
                return null;
            SessionReport last = previous[0];

            var sb = new StringBuilder();
            sb.AppendLine("## You have met this person before");
            string times = previous.Count == 1 ? "once" : $"{previous.Count} times";
            sb.AppendLine($"You have talked with them {times}. The last time was {Ago(last.Ended, now)}; {EndedHow(last.EndReason)}");
            sb.AppendLine($"By the end of it you felt {Feeling(last)} towards them.");

            List<string> good = Top(last, analysis, "positive");
            List<string> bad = Top(last, analysis, "negative");
            if (good.Count > 0 || bad.Count > 0)
            {
                sb.AppendLine("What you remember about how they talked to you:");
                foreach (string g in good)
                    sb.AppendLine("- (pleasant) " + g);
                foreach (string b in bad)
                    sb.AppendLine("- (unpleasant) " + b);
            }
            if (!string.IsNullOrEmpty(last.FirstBoundary()))
                sb.AppendLine($"- They crossed one of your boundaries last time: {Describe(c, last.FirstBoundary())}.");

            sb.AppendLine("Recognise them: they are not a stranger, even if the description of the scene says so. " +
                          "Let this memory colour how open you are at the start, but judge them by how they treat you now. " +
                          "Mention the earlier conversation only if it comes up naturally, and never quote these notes.");
            return sb.ToString();
        }

        static string Ago(DateTime then, DateTime now)
        {
            double days = (now.Date - then.Date).TotalDays;
            if (days < 1) return "earlier today";
            if (days < 2) return "yesterday";
            if (days < 14) return $"{days:0} days ago";
            return "a while ago";
        }

        static string EndedHow(string reason)
        {
            switch (reason)
            {
                case ConversationSession.EndBoundaryStrikes: return "you ended it because they kept crossing your boundaries.";
                case ConversationSession.EndRapportLost: return "you ended it because it was going badly.";
                case ConversationSession.EndTurnLimit: return "it came to a natural end.";
                default: return "they left the conversation themselves.";
            }
        }

        static string Feeling(SessionReport r)
        {
            if (r.FinalRapport >= r.WarmAbove) return "warm and open";
            if (r.FinalRapport < r.ColdBelow) return "cold and wary";
            return "neutral, neither close nor put off";
        }

        // The two most frequent behaviours of this polarity in that session, as descriptions.
        static List<string> Top(SessionReport r, AnalysisDefinition analysis, string polarity)
        {
            return r.TagCounts
                .Select(kv => (behaviour: analysis.FindBehaviour(kv.Key), count: kv.Value))
                .Where(x => x.behaviour != null && x.behaviour.Polarity == polarity)
                .OrderByDescending(x => x.count)
                .Take(2)
                .Select(x => x.behaviour.Description)
                .ToList();
        }

        static string Describe(CharacterDefinition c, string boundaryId)
        {
            Boundary b = c.Boundaries.Find(x => x.Id == boundaryId);
            return b != null ? b.Description.TrimEnd('.').ToLowerInvariant() : boundaryId.Replace('_', ' ');
        }

        // First boundary crossed in a session, or null.
        static string FirstBoundary(this SessionReport r)
        {
            return r.Turns.Select(t => t.Boundary).FirstOrDefault(b => !string.IsNullOrEmpty(b));
        }
    }
}
