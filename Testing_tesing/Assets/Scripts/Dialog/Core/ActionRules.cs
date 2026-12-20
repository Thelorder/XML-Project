using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // How the analyzer read a message that contains an *action*: the spoken words and the
    // action are judged separately, so that they can contradict each other.
    public class ActionReading
    {
        public string Words = "neutral";  // none | kind | neutral | hostile
        public string Action = "neutral"; // warm | neutral | mocking | hostile | violent
        public string Touch = "none";     // none | polite | intimate
        public bool ControlsCharacter;    // the player wrote what the character does or feels
    }

    // One <Rule> of <ActionRules> in analysis.xml. Empty conditions always match.
    public class ActionRule
    {
        public string Id;
        public List<string> Words = new List<string>();
        public List<string> Action = new List<string>();
        public List<string> Touch = new List<string>();
        public List<string> Mood = new List<string>();
        public bool? Controls;

        // Behaviour added when the rule matches (null = none)...
        public string Tag;
        // ...unless one of these was already found ("any_positive" = any positive behaviour).
        public List<string> Unless = new List<string>();
        // Behaviours taken back because the reading contradicts them.
        public List<string> Drop = new List<string>();
        // Everything the message would have earned is cancelled.
        public bool DropPositive;

        public bool Matches(ActionReading r, string mood)
        {
            return Fits(Words, r.Words) && Fits(Action, r.Action) && Fits(Touch, r.Touch) && Fits(Mood, mood)
                && (Controls == null || Controls == r.ControlsCharacter);
        }

        static bool Fits(List<string> allowed, string value)
        {
            return allowed.Count == 0 || allowed.Contains(value);
        }
    }

    // Settles what a message with an action is worth. The LLM only describes the two halves;
    // the rules in analysis.xml decide the outcome, so "*looks at you gently* F*ck you" ends
    // the same way every time.
    public static class ActionRules
    {
        public const string AnyPositive = "any_positive";

        // mood = the character's rapport band before this message.
        // seenGestures = gestures already used in this conversation; updated here.
        public static void Apply(TurnAnalysis turn, string mood, AnalysisDefinition analysis, ISet<string> seenGestures)
        {
            List<string> actions = ActionText.Actions(turn.PlayerMessage);
            if (turn.Failed || actions.Count == 0)
                return;

            ActionReading reading = turn.Reading ?? new ActionReading();
            bool positiveBlocked = false;
            foreach (ActionRule rule in analysis.ActionRules)
            {
                if (!rule.Matches(reading, mood))
                    continue;
                turn.Behaviours.RemoveAll(h => rule.Drop.Contains(h.Tag));
                if (rule.DropPositive)
                {
                    DropPositive(turn, analysis);
                    positiveBlocked = true;
                }

                BehaviourDefinition behaviour = rule.Tag == null ? null : analysis.FindBehaviour(rule.Tag);
                if (behaviour == null || (behaviour.Polarity == "positive" && positiveBlocked) || Blocked(rule, turn, analysis))
                    continue;
                turn.Behaviours.Add(new BehaviourHit { Tag = behaviour.Id, Evidence = string.Join(" / ", actions), EvidenceFound = true });
            }

            // A gesture earns points once: "*smiles*" every turn is not a strategy.
            List<string> gestures = actions.Select(ActionText.Gesture).ToList();
            if (gestures.All(seenGestures.Contains))
            {
                turn.Behaviours.RemoveAll(h => IsPositive(h.Tag, analysis) &&
                    (reading.Words == "none" || actions.Any(a => TextMatch.Contains(a, h.Evidence) || TextMatch.Contains(h.Evidence, a))));
            }
            foreach (string g in gestures)
                seenGestures.Add(g);
        }

        static bool Blocked(ActionRule rule, TurnAnalysis turn, AnalysisDefinition analysis)
        {
            return turn.Behaviours.Any(h => h.Tag == rule.Tag || rule.Unless.Contains(h.Tag)
                || (rule.Unless.Contains(AnyPositive) && IsPositive(h.Tag, analysis)));
        }

        static void DropPositive(TurnAnalysis turn, AnalysisDefinition analysis)
        {
            turn.Behaviours.RemoveAll(h => IsPositive(h.Tag, analysis));
            turn.Triggers.RemoveAll(t => t.HandledWell);
            if (turn.Cue == "noticed")
                turn.Cue = "none";
        }

        // By points, so that a friendly joke (neutral, but worth something) is covered too.
        static bool IsPositive(string tag, AnalysisDefinition analysis)
        {
            BehaviourDefinition b = analysis.FindBehaviour(tag);
            return b != null && b.Polarity != "negative" && b.Rapport > 0;
        }
    }
}
