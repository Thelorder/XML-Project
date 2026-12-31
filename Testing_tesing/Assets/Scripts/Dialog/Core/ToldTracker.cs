using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Remembers which details a character has already told in this conversation, which
    // questions they asked and which feelings they hinted at. PromptBuilder leaves used ones
    // out, so a character runs out of a story instead of telling it again.
    //
    // Every NPC reply is compared with the signs="..." from the character's XML. Without signs,
    // a reply that shares enough distinctive words with the text counts as well.
    public class ToldTracker
    {
        const int MinSharedWords = 3;
        const float MinSharedPart = 0.35f;
        const int MaxCueRequests = 2;

        readonly CharacterDefinition character;
        readonly HashSet<string> before;
        readonly HashSet<Disclosure> told = new HashSet<Disclosure>();
        readonly HashSet<CuriosityAsk> asked = new HashSet<CuriosityAsk>();
        readonly HashSet<EmotionalCue> hinted = new HashSet<EmotionalCue>();
        readonly HashSet<PracticeMoment> moments = new HashSet<PracticeMoment>();
        readonly HashSet<string> usedTriggers = new HashSet<string>();
        readonly Dictionary<EmotionalCue, int> cueRequests = new Dictionary<EmotionalCue, int>();

        // Told or taken up again in the latest reply: what the two are talking about right now.
        readonly HashSet<Disclosure> current = new HashSet<Disclosure>();

        // What weighs on them, if the latest reply was about that; otherwise null.
        public EmotionalCue LastFeeling { get; private set; }

        // toldBefore: ids of details from earlier conversations (NpcMemory); they count as told.
        public ToldTracker(CharacterDefinition character, IEnumerable<string> toldBefore = null)
        {
            this.character = character;
            before = new HashSet<string>(toldBefore ?? Enumerable.Empty<string>());
        }

        public bool IsTold(Disclosure d) => told.Contains(d) || before.Contains(d.Id);
        public bool IsTold(PracticeMoment m) => moments.Contains(m) || before.Contains(m.Id);
        public bool IsAsked(CuriosityAsk a) => asked.Contains(a);
        public bool IsHinted(EmotionalCue c) => hinted.Contains(c);
        public bool IsUsed(Trigger t) => usedTriggers.Contains(t.Id);

        // Ids of the details and moments told and the feelings shown in this conversation, for the memory.
        public List<string> ToldIds()
        {
            return character.Disclosures.Where(told.Contains).Select(d => d.Id)
                .Concat(character.EmotionalCues.Where(hinted.Contains).Select(c => c.Id))
                .Concat(character.Moments.Where(moments.Contains).Select(m => m.Id)).ToList();
        }

        // Short names of everything told so far, in the order of the XML; without what the player's line is
        // about, because a character who may not mention chess cannot answer a remark about chess.
        public List<string> ToldLabels(string playerMessage)
        {
            return character.Disclosures.Where(d => told.Contains(d) && !current.Contains(d)
                    && !Mentions(playerMessage, d.Signs.Concat(d.Topic.Split(',')).Where(s => s.Trim().Length > 0).ToList(), null))
                .Select(d => d.Label).Distinct().ToList();
        }

        public void ReadReply(string reply)
        {
            current.Clear();
            foreach (Disclosure d in character.Disclosures.Where(d => Mentions(reply, d.Signs, d.Text)))
            {
                told.Add(d);
                current.Add(d);
            }
            moments.UnionWith(character.Moments.Where(m => Mentions(reply, m.Signs, m.Text)));
            LastFeeling = null;
            // "What do you usually get nervous about?" is about the player.
            string aboutThemselves = Regex.Replace(reply ?? "", @"[^.!?]*\?", m => AsksThePlayer(m.Value) ? " " : m.Value);
            foreach (EmotionalCue c in character.EmotionalCues)
            {
                bool shown = Mentions(aboutThemselves, c.Signs, c.Description) || c.Says.Any(s => Mentions(aboutThemselves, null, s));
                if (shown)
                    hinted.Add(c);
                // Before they have shown it, only the truth itself counts: "my aunt's old songs" is about songs,
                // although the aunt belongs to the trouble with the parents.
                if (shown || Truth(c).Where((d, i) => i == 0 || hinted.Contains(c)).Any(d => Mentions(reply, d.Signs, d.Text)))
                    LastFeeling = LastFeeling ?? c;
            }
            string questions = string.Join(" ", Regex.Matches(reply ?? "", @"[^.!?]*\?").Cast<Match>().Select(m => m.Value));
            foreach (CuriosityAsk a in character.Curiosity)
            {
                if (Mentions(questions, a.Signs, a.Text))
                    asked.Add(a);
            }
        }

        static bool AsksThePlayer(string question)
        {
            return Regex.IsMatch(question, @"\byou(r|rs)?\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(question, @"\b(I|me|my|mine)\b", RegexOptions.IgnoreCase);
        }

        // The player talked about a topic the character reacts strongly to.
        public void NoteTriggers(IEnumerable<TriggerHit> hits)
        {
            foreach (TriggerHit hit in hits)
                usedTriggers.Add(hit.Id);
        }

        // A feeling that should have shown by now (<Cue byTurn="4">) but has not; null if none.
        // The rubric asks whether the player noticed it, so it has to come up.
        public EmotionalCue OverdueCue(int turn)
        {
            return character.EmotionalCues.FirstOrDefault(c =>
                c.ByTurn > 0 && turn >= c.ByTurn && !hinted.Contains(c) && !Truth(c).Any(told.Contains) && Requests(c) < MaxCueRequests);
        }

        // Asked for by the game: counts as asked even if the signs do not recognise the wording.
        public void NoteAsked(CuriosityAsk a) => asked.Add(a);

        // The feeling the player's words name ("will you lose your job?"); null if none.
        public EmotionalCue FeelingNamed(string playerMessage)
        {
            return character.EmotionalCues.FirstOrDefault(c => c.Signs.Count + c.Named.Count > 0 && Mentions(playerMessage, c.Signs.Concat(c.Named).ToList(), null));
        }

        public void NoteCueRequest(EmotionalCue c)
        {
            cueRequests[c] = Requests(c) + 1;
        }

        // What the player means with "you look worried": the feeling their words name, the one the
        // character just showed, one shown earlier, or the first that is still a secret.
        public EmotionalCue FeelingAskedAbout(string playerMessage)
        {
            return FeelingNamed(playerMessage)
                ?? LastFeeling
                ?? character.EmotionalCues.FirstOrDefault(c => hinted.Contains(c) && Truth(c).Any(d => !IsTold(d)))
                ?? character.EmotionalCues.OrderBy(c => c.ByTurn).FirstOrDefault(c => Truth(c).Any(d => !IsTold(d)))
                ?? character.EmotionalCues.FirstOrDefault();
        }

        // The details behind a feeling, in the order they come out.
        public List<Disclosure> Truth(EmotionalCue c)
        {
            return c.Reveals.Select(id => character.Disclosures.Find(d => d.Id == id)).Where(d => d != null).ToList();
        }

        // What happened to them today, as long as it has not come up; null if there is nothing.
        public Disclosure UntoldToday()
        {
            return character.Disclosures.FirstOrDefault(d => d.IsToday && !IsTold(d));
        }

        int Requests(EmotionalCue c)
        {
            return cueRequests.TryGetValue(c, out int n) ? n : 0;
        }

        // Whether the text contains one of the signs, or (no signs given) clearly retells the source.
        public static bool Mentions(string text, IReadOnlyList<string> signs, string source)
        {
            string normalized = Normalize(text);
            if (signs != null && signs.Count > 0)
                return signs.Any(s => Regex.IsMatch(normalized, @"(^| )" + Regex.Escape(Normalize(s)) + @"(s|es)?( |$)"));

            HashSet<string> words = Stems(normalized);
            HashSet<string> wanted = Stems(Normalize(source));
            int shared = wanted.Count(words.Contains);
            return shared >= MinSharedWords && shared >= wanted.Count * MinSharedPart;
        }

        // Lower case words with single spaces; "Double-A" and "couldn't" become "double a", "couldnt".
        static string Normalize(string text)
        {
            text = (text ?? "").ToLowerInvariant().Replace("'", "").Replace("’", "");
            return Regex.Replace(text, @"[^\p{L}\p{N}]+", " ").Trim();
        }

        static readonly HashSet<string> Common = new HashSet<string>
        {
            "about", "after", "always", "because", "every", "first", "never", "other", "person", "really", "still",
            "their", "there", "these", "thing", "things", "where", "which", "while", "would", "years",
        };

        // The longer words, cut to five letters so that "sings" and "singing" count as the same.
        static HashSet<string> Stems(string normalized)
        {
            return new HashSet<string>(normalized.Split(' ')
                .Where(w => w.Length >= 5 && !Common.Contains(w))
                .Select(w => w.Substring(0, 5)));
        }
    }
}
