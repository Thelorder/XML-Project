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
        public MemoryRules Memory = new MemoryRules();
        // How spoken words and *actions* combine, in order (see ActionRules).
        public List<ActionRule> ActionRules = new List<ActionRule>();

        // Behaviours the LLM may choose; word-count and rule-only ones are decided by the game alone.
        public IEnumerable<BehaviourDefinition> LlmBehaviours => Behaviours.Where(b => !b.GameDecides);

        public BehaviourDefinition FindBehaviour(string id)
        {
            return Behaviours.FirstOrDefault(b => b.Id == id);
        }
    }

    public class BehaviourDefinition
    {
        // Added by the game when the player brings up something from an earlier conversation.
        public const string Remembers = "remembers";

        public string Id;
        public string Polarity; // positive | negative | neutral
        public int Rapport;
        public string Criterion;
        // > 0: messages of at most this many words (and not questions) get this behaviour from the game itself.
        public int AutoMaxWords;
        // > 0: messages with at least this many questions get this behaviour from the game itself.
        public int AutoMinQuestions;
        // Only the first time in a conversation is worth points.
        public bool Once;
        // Dropped by the game when the message has no question mark.
        public bool RequiresQuestion;
        // Dropped when one of these was found in the same message (also "trigger_well", "goodbye").
        public List<string> Unless = new List<string>();
        // Only added by the game (<ActionRules>, memory), never offered to the LLM.
        public bool RuleOnly;
        // Always counts as a strike, whatever the character's boundaries.
        public bool Strike;
        // Never offered to the LLM.
        public bool GameDecides => AutoMaxWords > 0 || AutoMinQuestions > 0 || RuleOnly;
        // Written for the LLM...
        public string Description;
        // ...and for the player, in the report (may be empty).
        public string Explain;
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
        // Severities whose first crossing in a conversation costs points but no strike.
        public List<string> WarnFirst = new List<string>();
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
        public float CleanScore = 5f;
        // criterion -> starting label score, replacing neutralScore/cleanScore
        public Dictionary<string, float> StartScores = new Dictionary<string, float>();
        public int PointsPerStep = 2;
        // How much each strike lowers the best boundaries score the evaluator may give.
        public float StrikePenalty = 2f;
        public int PatternSessions = 5;
        public int PatternMinSessions = 2;
    }

    public class MoodNotes
    {
        public string Cold;
        public string Neutral;
        public string Warm;
        // Added to Warm: ShareDetail while there is something new to tell, otherwise StayWithThem.
        public string ShareDetail;
        public string StayWithThem;
        // Right after a line that moved the character by at least StrongChange points.
        public int StrongChange = 5;
        public string Hurt;
        public string Touched;
        // Introductions to a <Today> event and to an <Initiative> move.
        public string TellToday;
        public string ShowFeeling;
        public string TakeInitiative;
        public string Warning;
        public string LastWarning;
        public string Leave;
    }
}
