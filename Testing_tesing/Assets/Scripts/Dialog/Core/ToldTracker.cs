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
        const int MaxCueRequests = 3;

        readonly CharacterDefinition character;
        readonly HashSet<string> before;
        readonly HashSet<Disclosure> told = new HashSet<Disclosure>();
        readonly HashSet<CuriosityAsk> asked = new HashSet<CuriosityAsk>();
        readonly HashSet<EmotionalCue> hinted = new HashSet<EmotionalCue>();
        readonly HashSet<string> usedTriggers = new HashSet<string>();
        readonly Dictionary<EmotionalCue, int> cueRequests = new Dictionary<EmotionalCue, int>();

        // Whether the latest reply told something for the first time.
        public bool LastReplyToldSomething { get; private set; }

        // toldBefore: ids of details from earlier conversations (NpcMemory); they count as told.
        public ToldTracker(CharacterDefinition character, IEnumerable<string> toldBefore = null)
        {
            this.character = character;
            before = new HashSet<string>(toldBefore ?? Enumerable.Empty<string>());
        }

        public bool IsTold(Disclosure d) => told.Contains(d) || before.Contains(d.Id);
        public bool IsAsked(CuriosityAsk a) => asked.Contains(a);
        public bool IsHinted(EmotionalCue c) => hinted.Contains(c);
        public bool IsUsed(Trigger t) => usedTriggers.Contains(t.Id);

        // Ids of the details told and the feelings shown in this conversation, for the memory.
        public List<string> ToldIds()
        {
            return character.Disclosures.Where(told.Contains).Select(d => d.Id)
                .Concat(character.EmotionalCues.Where(hinted.Contains).Select(c => c.Id)).ToList();
        }

        // Short names of everything told so far, in the order of the XML.
        public List<string> ToldLabels()
        {
            return character.Disclosures.Where(told.Contains).Select(d => d.Label).Distinct().ToList();
        }

        public void ReadReply(string reply)
        {
            LastReplyToldSomething = false;
            foreach (Disclosure d in character.Disclosures)
            {
                if (Mentions(reply, d.Signs, d.Text) && told.Add(d))
                    LastReplyToldSomething = true;
            }
            foreach (EmotionalCue c in character.EmotionalCues)
            {
                if (Mentions(reply, c.Signs, c.Description))
                    hinted.Add(c);
            }
            string questions = string.Join(" ", Regex.Matches(reply ?? "", @"[^.!?]*\?").Cast<Match>().Select(m => m.Value));
            foreach (CuriosityAsk a in character.Curiosity)
            {
                if (Mentions(questions, a.Signs, a.Text))
                    asked.Add(a);
            }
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
            EmotionalCue cue = character.EmotionalCues.FirstOrDefault(c =>
                c.ByTurn > 0 && turn >= c.ByTurn && !hinted.Contains(c) && Requests(c) < MaxCueRequests);
            if (cue != null)
                cueRequests[cue] = Requests(cue) + 1;
            return cue;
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
