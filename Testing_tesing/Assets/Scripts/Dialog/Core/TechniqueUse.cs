using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // How a conversation went for the technique the player had chosen to practise.
    public class TechniqueUse
    {
        public TechniqueDefinition Technique;
        public List<TurnRecord> Used = new List<TurnRecord>();
        // Did the opposite.
        public List<TurnRecord> Against = new List<TurnRecord>();
        // The character had just told something that called for it (PracticeMoments): used there, or went past it.
        public List<TurnRecord> Taken = new List<TurnRecord>();
        public List<TurnRecord> Missed = new List<TurnRecord>();
        // So often that it no longer sounds like a conversation, and the lines that cost rapport for it.
        public bool TooOften;
        public List<TurnRecord> Tricks = new List<TurnRecord>();

        // A short talk with three good lines is no trick yet.
        const int NeverTooOften = 3;

        public static bool IsTooOften(TechniqueDefinition technique, int uses, int lines, PracticeRules rules)
        {
            return technique.Sparing && uses > NeverTooOften && uses > lines * rules.TooOften;
        }

        // null when nothing was practised, or the technique is no longer in analysis.xml.
        public static TechniqueUse Of(SessionReport report, AnalysisDefinition analysis)
        {
            TechniqueDefinition technique = analysis.FindTechnique(report.Technique);
            if (technique == null)
                return null;
            var use = new TechniqueUse
            {
                Technique = technique,
                Used = report.Turns.Where(t => t.Technique).ToList(),
                Against = report.Turns.Where(t => t.Tags.Any(technique.Against.Contains)).ToList(),
                Taken = report.Turns.Where(t => t.Moment == PracticeMoments.Taken).ToList(),
                Missed = report.Turns.Where(t => t.Moment == PracticeMoments.Passed).ToList(),
                Tricks = report.Turns.Where(t => t.Tags.Contains(BehaviourDefinition.Trick)).ToList(),
            };
            use.TooOften = use.Tricks.Count > 0 || IsTooOften(technique, use.Used.Count, report.Turns.Count, analysis.Practice);
            return use;
        }
    }
}
