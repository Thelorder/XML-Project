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
        // So often that it no longer sounds like a conversation.
        public bool TooOften;

        // A short talk with three good lines is no trick yet.
        const int NeverTooOften = 3;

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
            };
            use.TooOften = technique.Sparing && use.Used.Count > NeverTooOften
                && use.Used.Count > report.Turns.Count * analysis.Practice.TooOften;
            return use;
        }
    }
}
