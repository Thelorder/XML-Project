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
        // The character hinted at a feeling, and the player went past it.
        public List<TurnRecord> Missed = new List<TurnRecord>();

        // null when nothing was practised, or the technique is no longer in analysis.xml.
        public static TechniqueUse Of(SessionReport report, AnalysisDefinition analysis)
        {
            TechniqueDefinition technique = analysis.FindTechnique(report.Technique);
            if (technique == null)
                return null;
            return new TechniqueUse
            {
                Technique = technique,
                Used = report.Turns.Where(t => t.Technique).ToList(),
                Against = report.Turns.Where(t => t.Tags.Any(technique.Against.Contains)).ToList(),
                Missed = technique.HearsFeelings ? report.Turns.Where(t => t.Cue == "missed").ToList() : new List<TurnRecord>(),
            };
        }
    }
}
