using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // In-memory form of a character XML file (see Schemas/character.xsd).
    // Plain data only: filled by CharacterLoader, read by PromptBuilder and the evaluators.
    public class CharacterDefinition
    {
        public string Id;
        public string Language;
        public string Difficulty;
        public string SourceFile;

        public string Name;
        public int Age;
        public string Occupation;
        public string Background;

        public Ocean Ocean;
        public string PersonalityDescription;

        public CommunicationStyle Style;
        public VoiceProfile Voice = new VoiceProfile();

        public List<string> Likes = new List<string>();
        public List<string> Dislikes = new List<string>();
        public List<Boundary> Boundaries = new List<Boundary>();
        public List<Trigger> Triggers = new List<Trigger>();
        public List<EmotionalCue> EmotionalCues = new List<EmotionalCue>();
        public List<Disclosure> Disclosures = new List<Disclosure>();
        public List<CuriosityAsk> Curiosity = new List<CuriosityAsk>();
        // What may have happened to them today; one per conversation (see ForToday).
        public List<Disclosure> Today = new List<Disclosure>();
        // What they start on their own.
        public List<InitiativeMove> Initiative = new List<InitiativeMove>();
        // What they tell a player who is practising a technique (PracticeMoments).
        public List<PracticeMoment> Moments = new List<PracticeMoment>();

        public string SecretGoal;
        // Why the character is glad of this conversation; null = not given.
        public string Incentive;
        // Where their priorities differ from <Agenda> in analysis.xml; null = nowhere.
        public AgendaChanges Agenda;
        // What they say differently in a state of <States> in analysis.xml.
        public List<StateChange> States = new List<StateChange>();
        public string Greeting;
        public ConversationRules Rules;
        public RapportRules Rapport;
        // How this character shows being cold, neutral or warm; null or empty = the one from analysis.xml.
        public MoodNotes Moods;
        // What someone says -> what the character answers; they set the tone.
        public List<KeyValuePair<string, string>> VoiceSamples = new List<KeyValuePair<string, string>>();
        // behaviour id -> rapport points, replacing the default from analysis.xml
        public Dictionary<string, int> BehaviourOverrides = new Dictionary<string, int>();
        public EvaluationRubric Rubric;

        // Everything they could ever have told someone.
        public IEnumerable<Disclosure> AllDetails => Disclosures.Concat(Today);

        // The character as they are in one conversation: with one event of today (or none) among
        // their stories, and those in a new order, so that a replay does not run on rails.
        public CharacterDefinition ForToday(ICollection<string> alreadyTold, Random random)
        {
            var copy = (CharacterDefinition)MemberwiseClone();
            List<Disclosure> events = Today.Where(e => alreadyTold == null || !alreadyTold.Contains(e.Id)).ToList();
            copy.Disclosures = Disclosures.OrderBy(_ => random.Next()).ToList();
            copy.Curiosity = Curiosity.OrderBy(_ => random.Next()).ToList();
            if (events.Count > 0)
                copy.Disclosures.Insert(0, events[random.Next(events.Count)]);
            copy.Moments = Moments.OrderBy(_ => random.Next()).ToList();
            return copy;
        }
    }

    // <Move> in <Initiative>.
    public class InitiativeMove
    {
        public string Text;
        // Contains a question to the player.
        public bool Asks;
    }

    public class RapportRules
    {
        public int Start;
        public int LeaveBelow;
        public int ColdBelow;
        public int WarmAbove;
        // Points won are multiplied by this; points lost are not. Below 1 = hard to win over.
        public float Gain = 1f;
        // How the next conversation starts after a good one; 0 = as in analysis.xml <Memory>.
        public int MaxReturnBonus;
        public int ReturnDivisor;
    }

    // Big Five traits, each 0..1.
    public struct Ocean
    {
        public float Openness;
        public float Conscientiousness;
        public float Extraversion;
        public float Agreeableness;
        public float Neuroticism;
    }

    public class CommunicationStyle
    {
        public string Directness; // low | medium | high
        public string Humor;      // low | medium | high
        public string Verbosity;  // low | medium | high
        public string BoundaryStrictness; // relaxed | normal | strict
        // Likes to guess things about people; the others leave that alone.
        public bool Guesses;
        public string Description;
    }

    public class VoiceProfile
    {
        public List<string> PreferredVoices = new List<string>();
        public string Gender = "neutral"; // female | male | neutral
        public int Rate;    // -10..10
        public int Pitch;   // -10..10
        public int Volume = 100; // 0..100
        public string KokoroVoice; // Kokoro-82M v1.0 voice name, e.g. bf_alice
        public float Speed = 1f;   // 0.5..2.0
        // Named emotional delivery profiles (<Tone> in <Voice>) that the Actor LLM can pick per reply.
        public List<SpeechTone> Tones = new List<SpeechTone>();

        public SpeechTone FindTone(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || Tones == null)
                return null;
            string clean = id.Trim();
            return Tones.FirstOrDefault(t => string.Equals(t.Id, clean, StringComparison.OrdinalIgnoreCase));
        }

        public SpeechTone DefaultTone()
        {
            if (Tones == null || Tones.Count == 0)
                return null;
            return Tones.FirstOrDefault(t => t.IsDefault) ?? Tones[0];
        }
    }

    // One character-specific emotional tonality (<Tone> inside <Voice>).
    public class SpeechTone
    {
        public string Id;
        public bool IsDefault;
        public string Description;
        public float Speed = 1f;
        public float PitchSemitones;    // -3..+3
        public float WarmthDb;          // -6..+6
        public float PresenceDb;        // -6..+6
        public int VolumePercent = 100; // 50..115
        public float PauseSeconds;      // 0..1
        public string BlendVoice;       // optional secondary Kokoro voice id (e.g. "bf_isabella")
        public float BlendWeight;       // 0..0.5
        public string Posture = "composed";
    }

    public class Boundary
    {
        public string Id;
        // Touching it once, kindly, is fine; only coming back to it crosses the line.
        public bool OnceIsFine;
        public string Severity;
        public string Description;
    }

    public class Trigger
    {
        public string Id;
        public string Kind;   // interest | sensitive
        public string Effect; // warm | cold
        public int Strength;  // 1..3
        public string Topics;
        public string Reaction;
    }

    public class EmotionalCue
    {
        public string Id;
        public string Topic;
        public string Description;
        // How it slips out, in their own words (<Says>); empty = the model finds words for the description.
        public List<string> Says = new List<string>();
        // Words in a reply that show the feeling has come up (see ToldTracker).
        public List<string> Signs = new List<string>();
        // Words with which the player names it. In a reply they may mean anything: "I get tired of waiting".
        public List<string> Named = new List<string>();
        // If it has not come up by this turn, the game asks for it; 0 = never.
        public int ByTurn;
        // Details that are the truth behind it, told one after the other when the player asks.
        public List<string> Reveals = new List<string>();
    }

    // Something the character can share; Level (surface | personal | private) says how
    // close the player must be first.
    public class Disclosure
    {
        public string Id;
        public string Level;
        public string Topic;
        public string Text;
        // Words in a reply that show it has been told. The first one doubles as its short name.
        public List<string> Signs = new List<string>();

        // It happened today: told as news, not when a topic fits.
        public bool IsToday;

        public string Label => Signs.Count > 0 ? Signs[0] : Topic;
    }

    public class CuriosityAsk
    {
        public string Level;
        public string Text;
        // "What brings you here?" is odd after ten minutes; 0 = any time.
        public int UntilTurn;
        // Words that show the question has been asked.
        public List<string> Signs = new List<string>();
    }

    public class ConversationRules
    {
        public int MinTurns;
        public int MaxTurns;
        public int MaxBoundaryStrikes;
    }

    public class EvaluationRubric
    {
        public int TotalScore;
        public List<Criterion> Criteria = new List<Criterion>();
    }

    public class Criterion
    {
        public string Id;
        public string Label;
        public float Weight;
        public string Scale;
        public string Description;
    }
}
