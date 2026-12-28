using System;
using System.Collections.Generic;

namespace Dialog
{
    // The result of one conversation: shown as the report screen and saved as
    // history/{player}/session-*.xml (see Schemas/session.xsd). Built by ConversationReporter.
    public class SessionReport
    {
        public string Id;
        // Anonymous id from the login (never a name), or "guest".
        public string PlayerId;
        public string CharacterId;
        public string CharacterName;
        public string ScenarioId;
        public string Difficulty;
        // What the player had chosen to practise (TechniqueDefinition.Id); null = just a talk.
        public string Technique;
        public DateTime Started;
        public DateTime Ended;
        public string EndReason;
        public int PlayerTurns;
        public int MinTurns;
        public int MaxTurns;
        // Reached the character's minTurns, so it counts as a full conversation.
        public bool Complete => PlayerTurns >= MinTurns;

        public float StartRapport;
        // Part of StartRapport that comes from the last conversation with this character (memory).
        public int StartChange;
        public float FinalRapport;
        public int Strikes;
        public int MaxStrikes;
        public int ColdBelow;
        public int WarmAbove;

        // Scores, 0..MaxTotal.
        public int Total;
        public int MaxTotal;
        public List<CriterionScore> Criteria = new List<CriterionScore>();

        // Evaluator LLM feedback. When it failed, scores come from the labels only.
        public bool EvaluatorOk;
        public string EvaluatorError;
        public string Overview;
        public List<string> Strengths = new List<string>();
        public List<string> Weaknesses = new List<string>();
        public string Recommendation;
        // A better version of one player line (RewriteLine = 1-based transcript line, 0 = none).
        public int RewriteLine;
        public string RewriteText;

        // Negative behaviours that keep coming back across this player's previous sessions.
        public List<PatternInfo> Patterns = new List<PatternInfo>();

        // The opening line of the character (transcript line 1).
        public string Opening;
        public List<TurnRecord> Turns = new List<TurnRecord>();
        // behaviour id -> times it was found in this conversation
        public Dictionary<string, int> TagCounts = new Dictionary<string, int>();

        // Not saved: the total of the previous session with the same character, if any.
        public int? PreviousTotal;
        // Not saved: false when the file was written without transcripts.
        public bool HasTranscript = true;
        // Not saved: English text of this report -> what a Bulgarian player reads (ReportTranslator).
        public Dictionary<string, string> Translations = new Dictionary<string, string>();
        // Not saved: the translator did not answer for some of them.
        public bool PartlyEnglish;

        public string ForPlayer(string english)
        {
            return english != null && Translations.TryGetValue(english, out string translated) ? translated : english;
        }
    }

    public class CriterionScore
    {
        public string Id;
        public string Label;
        public float Weight;
        // 1..5 from the Evaluator LLM, or null if it failed.
        public float? EvaluatorScore;
        // 1..5 computed from the per-turn labels.
        public float LabelScore;
        // The blended 1..5 score that is shown and counts towards the total.
        public float Score;
        public string Comment;
        // 1-based transcript line the evaluator cited (0 = none).
        public int EvidenceLine;
        public string EvidenceQuote;
        // The quote really occurs in that player line.
        public bool EvidenceVerified;
    }

    public class TurnRecord
    {
        public int Number;
        // 1-based transcript line of the player message.
        public int Line;
        public string Player;
        // What the player wrote and read when that was not English; null = the same.
        public string PlayerShown;
        public string NpcShown;
        // Spoken instead of typed: how it sounded.
        public VoiceReading Voice;
        // The character's reply to it (null if there was none).
        public string Npc;
        public float RapportAfter;
        public int Delta;
        public bool Strike;
        public string Cue = "none";
        public string Boundary;
        public bool AnalysisFailed;
        public List<string> Tags = new List<string>();
        public List<TriggerHit> Triggers = new List<TriggerHit>();
        // The technique the player was practising is in this line.
        public bool Technique;
        // The character had just told something that called for it (PracticeMoments): taken, missed, or null.
        public string Moment;
        // Problems the evaluator pointed out in this line.
        public List<string> Flags = new List<string>();
        // Shown with a "!" in the report: negative labels, a strike or an evaluator flag.
        public bool Flagged;
    }

    public class PatternInfo
    {
        public string Behaviour;
        // In how many of the previous sessions it appeared...
        public int Sessions;
        // ...out of this many.
        public int OutOf;
        // Whether it happened again in this conversation.
        public bool Repeated;
    }
}
