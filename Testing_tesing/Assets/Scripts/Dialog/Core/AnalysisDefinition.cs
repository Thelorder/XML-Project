using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // In-memory form of analysis.xml (see Schemas/analysis.xsd): the behaviours the
    // turn analyzer may report and how many rapport points each finding is worth.
    public class AnalysisDefinition
    {
        public List<BehaviourDefinition> Behaviours = new List<BehaviourDefinition>();
        public AnalysisScoring Scoring;
        public MoodNotes Moods;
        public ReportRules Report = new ReportRules();
        // How spoken words and *actions* combine, in order (see ActionRules).
        public List<ActionRule> ActionRules = new List<ActionRule>();

        // Behaviours the LLM may choose; word-count and rule-only ones are decided by the game alone.
        public IEnumerable<BehaviourDefinition> LlmBehaviours => Behaviours.Where(b => b.AutoMaxWords <= 0 && !b.RuleOnly);

        public BehaviourDefinition FindBehaviour(string id)
        {
            return Behaviours.FirstOrDefault(b => b.Id == id);
        }
    }

    public class BehaviourDefinition
    {
        public string Id;
        public string Polarity; // positive | negative | neutral
        public int Rapport;
        public string Criterion;
        // > 0: messages of at most this many words (and not questions) get this behaviour from the game itself.
        public int AutoMaxWords;
        // Dropped by the game when the message has no question mark.
        public bool RequiresQuestion;
        // Only added by <ActionRules>, never offered to the LLM.
        public bool RuleOnly;
        // Always counts as a strike, whatever the character's boundaries.
        public bool Strike;
        public string Description;
        public List<string> Examples = new List<string>();
    }

    public class AnalysisScoring
    {
        public int MaxTurnChange;
        public int TriggerWell;
        public int TriggerRepeatWell;
        public int TriggerBadly;
        public int BoundaryLow;
        public int BoundaryMedium;
        public int BoundaryHigh;
        public int CueNoticed;
        public int CueMissed;
        // Rubric criterion each kind of finding counts towards in the report (null = none).
        public string TriggerCriterion;
        public string BoundaryCriterion;
        public string CueCriterion;
    }

    // <Report> in analysis.xml: how the end-of-conversation scores are computed.
    public class ReportRules
    {
        public float EvaluatorWeight = 0.5f;
        public float NeutralScore = 3f;
        public float CleanScore = 4f;
        public int PointsPerStep = 2;
        public int PatternSessions = 5;
        public int PatternMinSessions = 2;
    }

    public class MoodNotes
    {
        public string Cold;
        public string Neutral;
        public string Warm;
        public string LastWarning;
        public string Leave;
    }
}
