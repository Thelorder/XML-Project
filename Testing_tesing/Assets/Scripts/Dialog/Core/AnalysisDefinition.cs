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
        // What a player can do with a line, recognised before the reply (see LineRecognizer).
        public List<LineKind> Kinds = new List<LineKind>();
        // Questions that have to confirm a costly label before it counts.
        public List<SecondLook> SecondLooks = new List<SecondLook>();
        // For the model: how to write down what the player wants to know or have. null = not asked.
        public string Wants;
        // For the model: when there is something to write down at all.
        public string Asks;
        // What the next reply is about (see ConversationAgenda).
        public AgendaRules Agenda = new AgendaRules();
        // Where the conversation stands, and what comes next (see ConversationStates).
        public StateRules States = new StateRules();
        public ReportRules Report = new ReportRules();
        public MemoryRules Memory = new MemoryRules();
        // How spoken words and *actions* combine, in order (see ActionRules).
        public List<ActionRule> ActionRules = new List<ActionRule>();
        // Tones of voice, for lines that are spoken into the microphone.
        public VoiceRules Voice = new VoiceRules();

        // What the player can choose to practise, in the order of the XML, and how the model is asked about it.
        public List<TechniqueDefinition> Techniques = new List<TechniqueDefinition>();
        public string TechniqueQuestion;
        // When the characters make room for it.
        public PracticeRules Practice = new PracticeRules();

        // Behaviours the LLM may choose; word-count and rule-only ones are decided by the game alone.
        public IEnumerable<BehaviourDefinition> LlmBehaviours => Behaviours.Where(b => !b.GameDecides);

        public BehaviourDefinition FindBehaviour(string id)
        {
            return Behaviours.FirstOrDefault(b => b.Id == id);
        }

        public TechniqueDefinition FindTechnique(string id)
        {
            return Techniques.FirstOrDefault(t => t.Id == id);
        }
    }

    // <Technique> in analysis.xml: a way of talking from real life that the player can practise. Mostly the
    // labels of a line already say whether it was used.
    public class TechniqueDefinition
    {
        public string Id;
        public string Name;
        // Heading it stands under when the player chooses.
        public string Group;
        // For the player: what to do, and what it can sound like.
        public string Tip;
        public string Example;
        public List<string> Shows = new List<string>();
        public List<string> Against = new List<string>();
        // For the model: what a line has to do. Asked when no label shows the technique, because a phrase gets
        // only one label ("how does a song start for you?" is a follow_up and no open_question). null = not asked.
        public string Check;
        // For the character: how to tell something so that it calls for this.
        public string Opening;
        // A feeling the character lets show by themselves is a moment for it as well.
        public bool HearsFeelings;
        // Good once or twice; in every second line it sounds like a trick.
        public bool Sparing;

        // checkedYes: the model's answer to Check. A line that does the opposite as well is no good example.
        public bool IsUsedIn(IEnumerable<string> tags, bool checkedYes)
        {
            return (checkedYes || tags.Any(Shows.Contains)) && !tags.Any(Against.Contains);
        }

        public bool IsUsedIn(TurnAnalysis turn)
        {
            return !turn.Failed && IsUsedIn(turn.Behaviours.Select(b => b.Tag), turn.ShowsTechnique);
        }
    }

    // <SecondLook> in analysis.xml: labelling a whole message at once, a small model accuses too easily
    // ("give yourself some credit" was one_ups, talked_down_to and a mocked song). Asked only how the line
    // treats the character, it gets that right.
    public class SecondLook
    {
        public string Question;
        public List<string> For = new List<string>();
        // Also crossed boundaries and topics handled badly.
        public bool Boundaries;
        // Without the character's line before it.
        public bool Alone;
        public List<LineOption> Options = new List<LineOption>();
        // Answers that mean the labels were a mistake.
        public List<string> Clears = new List<string>();

        // A boundary with the same id as one of the behaviours ("flirting") is the same accusation.
        public bool Doubts(TurnAnalysis turn)
        {
            return turn.Behaviours.Exists(h => For.Contains(h.Tag)) || For.Contains(turn.BoundaryCrossed)
                || Boundaries && (turn.BoundaryCrossed != null || turn.Triggers.Exists(t => !t.HandledWell));
        }

        public void Clear(TurnAnalysis turn)
        {
            turn.Behaviours.RemoveAll(h => For.Contains(h.Tag));
            if (For.Contains(turn.BoundaryCrossed))
                turn.BoundaryCrossed = null;
            if (!Boundaries)
                return;
            turn.BoundaryCrossed = null;
            turn.Triggers.RemoveAll(t => !t.HandledWell);
        }
    }

    public class BehaviourDefinition
    {
        // Added by the game when the player brings up something from an earlier conversation.
        public const string Remembers = "remembers";
        // Added by the game when the player uses the technique they practise all the time.
        public const string Trick = "sounds_like_a_trick";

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
        // How many short messages in a row it takes; one "okay" in between is no crime.
        public int AutoInARow = 1;
        // Dropped by the game when nothing in the message asks for more than a yes, a no or a single fact.
        public bool RequiresOpenQuestion;
        // Dropped when one of these was found in the same message (also "trigger_well", "goodbye").
        public List<string> Unless = new List<string>();
        // Only added by the game (<ActionRules>, memory), never offered to the LLM.
        public bool RuleOnly;
        // Always counts as a strike, whatever the character's boundaries.
        public bool Strike;
        // The behaviour it is instead when its words are about the player's own life; null = stays what it is.
        public string IfAboutPlayer;
        // Only counts when its words are about the character, not about something else in the world.
        public bool AboutThem;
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
        // What a gain is worth while the character is on guard, and once they are close; in between it counts in full.
        public float ColdGain = 1f;
        public float WarmGain = 1f;
        // What is left of a warm gain at rapport 100; above warmAbove gains shrink evenly towards it.
        public float TopGain = 1f;
        public int TriggerWell;
        public int TriggerRepeatWell;
        public int TriggerBadly;
        // The first careless word about a topic costs nothing, unless the message was unkind.
        public bool TriggerForgiveFirst;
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
        // Right after a line that moved the character by at least StrongChange points.
        public int StrongChange = 5;
        public string Hurt;
        public string Touched;
        public string Warning;
        public string LastWarning;
        // After an insult, until they have made up for it.
        public string Wary;
        public string Leave;
    }
}
