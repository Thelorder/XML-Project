using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Dialog
{
    // One conversation's use of an NpcMemory. Small models repeat whatever their prompt keeps
    // offering and lose track of long lists, so the memory comes in three small portions:
    //   PromptText - from the start: how it ended, what matters most, open promises
    //   NoteFor    - when the player's message touches something remembered
    //   Nudge      - once, early on: a reason to bring up one thing unasked
    public class MemoryRecall
    {
        const int MaxPerMessage = 2;
        const int NudgeTurn = 2;

        public NpcMemory Memory { get; }
        // How the character felt when they parted: cold | neutral | warm.
        public string Feeling => Memory.Last.Feeling;
        // Added to the character's usual starting rapport.
        public int StartChange { get; }
        public string PromptText { get; }

        readonly CharacterDefinition character;
        readonly MemoryRules rules;
        readonly DateTime now;
        // Already brought back in this conversation.
        readonly HashSet<string> used = new HashSet<string>();
        // The part of it that belongs to the latest message.
        readonly List<string> lastUsed = new List<string>();

        MemoryRecall(NpcMemory memory, CharacterDefinition character, MemoryRules rules, DateTime now)
        {
            Memory = memory;
            this.character = character;
            this.rules = rules;
            this.now = now;
            StartChange = ChangeFrom(memory.Last);
            PromptText = BuildPrompt(now);
        }

        // null when the two have never met.
        public static MemoryRecall Create(NpcMemory memory, CharacterDefinition character, MemoryRules rules, DateTime now)
        {
            return memory?.Last == null ? null : new MemoryRecall(memory, character, rules, now);
        }

        // The same memory for the same conversation from its beginning, nothing brought up yet (ConversationTape).
        public MemoryRecall Again() => new MemoryRecall(Memory, character, rules, now);

        // Only the last conversation counts: whoever was rude once can make up for it.
        int ChangeFrom(MemoryMeeting last)
        {
            int max = rules.MaxStartChange;
            if (last.EndReason == ConversationSession.EndBoundaryStrikes || last.EndReason == ConversationSession.EndRapportLost)
                return -max;
            float gained = last.FinalRapport - character.Rapport.Start;
            int divisor = rules.StartChangeDivisor;
            // Some characters need several good conversations rather than one.
            if (gained > 0 && character.Rapport.MaxReturnBonus > 0)
                max = character.Rapport.MaxReturnBonus;
            if (gained > 0 && character.Rapport.ReturnDivisor > 0)
                divisor = character.Rapport.ReturnDivisor;
            return Math.Max(-max, Math.Min(max, (int)Math.Round(gained / Math.Max(1, divisor))));
        }

        // ---------- from the start ----------

        string BuildPrompt(DateTime now)
        {
            MemoryMeeting last = Memory.Last;
            var sb = new StringBuilder();
            sb.AppendLine("## You have met this person before");
            string times = Memory.MeetingCount == 1 ? "once" : $"{Memory.MeetingCount} times";
            sb.AppendLine($"You have talked with them {times}. The last time was {Ago(last.Ended, now)}; {EndedHow(last.EndReason)} You felt {FeltHow(last.Feeling)}.");
            if (!string.IsNullOrEmpty(last.Summary))
                sb.AppendLine("Last time: " + last.Summary);
            MemoryMeeting older = Memory.Meetings.Skip(1).FirstOrDefault(m => !string.IsNullOrEmpty(m.Summary));
            if (older != null)
                sb.AppendLine("Before that: " + older.Summary);
            if (!string.IsNullOrEmpty(last.Moment))
                sb.AppendLine($"Something they said {(last.MomentHurt ? "hurt you" : "did you good")}: \"{last.Moment}\"");
            if (last.Boundary != null && last.Feeling != RapportModel.Warm)
                sb.AppendLine($"They went too far for you: {BoundaryText(last.Boundary)}.");

            List<MemoryItem> care = Memory.Items.Where(rules.Keeps).ToList();
            List<MemoryItem> others = Memory.Items.Where(i => !rules.Keeps(i) && !i.Settled)
                .OrderByDescending(i => rules.Strength(i, Memory.MeetingCount)).Take(rules.PromptItems).ToList();
            if (care.Count + others.Count > 0)
            {
                sb.AppendLine("What you know about them:");
                foreach (MemoryItem i in care)
                    sb.AppendLine($"- {Sentence(i)} (Important: forgetting this would hurt or harm them. Show that you remember it when it matters, for example when it comes to food, and never suggest or joke about anything that goes against it.)");
                foreach (MemoryItem i in others)
                    sb.AppendLine("- " + Sentence(i));
            }

            List<string> stories = character.AllDetails.Where(d => Memory.Told.Contains(d.Id)).Select(d => d.Label).Distinct().ToList();
            if (stories.Count > 0)
                sb.AppendLine("Stories of yours they already know: " + string.Join("; ", stories) + ". Never tell them as if they were new.");

            sb.AppendLine("You recognise them: they are not a stranger, whatever the description of the scene says. Use what you know the way a friend does: in your own words and not by quoting them, one thing at a time, when it fits. " +
                          "Never recite this list and never invent other memories. If they mention something from before that is not written here, say honestly that you don't remember it.");
            sb.AppendLine(Feeling == RapportModel.Cold
                ? "You have not forgotten how it went, so you are reserved. If they say sorry and mean it, let them know it counts. But one sorry does not undo it: no \"it's cool\" and no \"let's start over\". You come round little by little, by how they treat you now."
                : "Judge them by how they treat you now.");
            return sb.ToString();
        }

        static string Sentence(MemoryItem i)
        {
            // Their own words hold details the short version lost ("... I have my big exam in january").
            string words = string.IsNullOrEmpty(i.Quote) || i.Text.Contains(i.Quote) ? "" : $" (they said: \"{i.Quote}\")";
            List<string> more = i.Keywords.Where(k => (i.Text + i.Quote).IndexOf(k, StringComparison.OrdinalIgnoreCase) < 0).ToList();
            if (more.Count > 0)
                words += $" (it is about: {string.Join(", ", more)})";
            return !i.IsPromise ? $"They {ForThey(i.Text)}{words}."
                : i.PromisedBy == MemoryItem.Npc ? $"You told them you would {i.Text}. That is still open."
                : $"They told you they would {i.Text}. You don't know yet whether they did.";
        }

        // "plays the saxophone" -> "play the saxophone", so that it fits behind "They".
        static string ForThey(string text)
        {
            int space = text.IndexOf(' ');
            string verb = space < 0 ? text : text.Substring(0, space), rest = space < 0 ? "" : text.Substring(space);
            switch (verb.ToLowerInvariant())
            {
                case "is":
                case "be": return "are" + rest;
                case "has": return "have" + rest;
                case "was": return "were" + rest;
                case "does": return "do" + rest;
                case "goes": return "go" + rest;
                case "doesn't": return "don't" + rest;
                case "isn't": return "aren't" + rest;
            }
            if (verb.EndsWith("ies") && verb.Length > 4) return verb.Substring(0, verb.Length - 3) + "y" + rest;
            if (verb.EndsWith("ches") || verb.EndsWith("shes") || verb.EndsWith("sses")) return verb.Substring(0, verb.Length - 2) + rest;
            return verb.EndsWith("s") && !verb.EndsWith("ss") && verb.Length > 3 ? verb.Substring(0, verb.Length - 1) + rest : text;
        }

        static string Ago(DateTime then, DateTime now)
        {
            double days = (now.Date - then.Date).TotalDays;
            if (days < 1) return "earlier today";
            if (days < 2) return "yesterday";
            if (days < 14) return $"{days:0} days ago";
            return "a while ago";
        }

        static string EndedHow(string reason)
        {
            switch (reason)
            {
                case ConversationSession.EndBoundaryStrikes: return "you ended it because they kept crossing your boundaries.";
                case ConversationSession.EndRapportLost: return "you ended it because it was going badly.";
                case ConversationSession.EndTurnLimit: return "it came to a natural end.";
                default: return "they left the conversation themselves.";
            }
        }

        static string FeltHow(string feeling)
        {
            return feeling == RapportModel.Warm ? "warm and open towards them"
                : feeling == RapportModel.Cold ? "cold and wary towards them"
                : "neutral about them, neither close nor put off";
        }

        string BoundaryText(string id)
        {
            return character.Boundaries.Find(b => b.Id == id)?.Description.TrimEnd('.') ?? id.Replace('_', ' ');
        }

        // ---------- during the conversation ----------

        // The reply did not come: what was about to be brought up can still be brought up.
        public void Undo()
        {
            used.ExceptWith(lastUsed);
            lastUsed.Clear();
        }

        bool Use(string id)
        {
            if (!used.Add(id))
                return false;
            lastUsed.Add(id);
            return true;
        }

        // "Do you remember why?" needs the whole list, not the one thing a keyword points to.
        static readonly Regex AsksToRemember = new Regex(@"\b(do|did|can|don['’]?t|didn['’]?t) (you|u)( \w+)? (remember|recall|forget)\b|\b(remember|recall)\b[^.!]*\?|\bforgot(ten)?\b[^.!]*\?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        bool asked;

        // What the player's message brings back to mind, as part of the hidden note ("" = nothing).
        public string NoteFor(string playerMessage)
        {
            lastUsed.Clear();
            asked = AsksToRemember.IsMatch(playerMessage ?? "");
            if (asked)
                return " They are asking what you remember. Go through everything you know about them and pick what answers THIS question, also from their own words. If nothing fits, admit that you don't remember.";
            var back = new List<string>();
            foreach (MemoryItem i in Memory.Items.Where(i => !i.Settled))
            {
                if (back.Count < MaxPerMessage && i.Keywords.Count > 0 && ToldTracker.Mentions(playerMessage, i.Keywords, null) && Use(i.Id))
                    back.Add(Sentence(i));
            }
            foreach (Disclosure d in character.AllDetails.Where(d => Memory.Told.Contains(d.Id)))
            {
                if (back.Count < MaxPerMessage && d.Signs.Count > 0 && ToldTracker.Mentions(playerMessage, d.Signs, null) && Use(d.Id))
                    back.Add($"They know this about you, you told them in an earlier conversation: {d.Text}");
            }
            return back.Count == 0 ? "" : " This reminds you of before. " + string.Join(" ", back) + " Let it show that you remember, in your own words.";
        }

        // A promise, or what matters most to them, is worth asking about once. Not when they parted
        // badly: then the player has to make the first step.
        public string Nudge(int turn, string band)
        {
            if (turn != NudgeTurn || asked || band == RapportModel.Cold || Feeling == RapportModel.Cold || used.Count > 0)
                return "";
            MemoryItem item = Memory.Items.Where(i => !i.Settled && !rules.Keeps(i))
                .OrderByDescending(i => rules.Strength(i, Memory.MeetingCount)).FirstOrDefault();
            if (item == null)
                return "";
            Use(item.Id);
            return $" First answer them. Then, if it fits, show in one short remark that you remember this from last time: {Sentence(item)}";
        }

        // ---------- did the player remember? ----------

        // What the character knows about the player (id, text). No feat to mention, but no change of subject either.
        public List<KeyValuePair<string, string>> KnownFacts()
        {
            return Memory.Items.Where(i => !i.IsPromise)
                .Select(i => new KeyValuePair<string, string>(i.Id, MemoryWriter.Describe(i, character.Name))).ToList();
        }

        // Things the character told the player in earlier conversations (id, text), for the analyzer.
        public List<KeyValuePair<string, string>> ToldBefore()
        {
            var things = character.AllDetails.Where(d => Memory.Told.Contains(d.Id))
                .Select(d => new KeyValuePair<string, string>(d.Id, d.Text)).ToList();
            things.AddRange(character.EmotionalCues.Where(c => Memory.Told.Contains(c.Id))
                .Select(c => new KeyValuePair<string, string>(c.Id, c.Description)));
            things.AddRange(Memory.Items.Where(i => i.IsPromise && !i.Settled)
                .Select(i => new KeyValuePair<string, string>(i.Id, MemoryWriter.Describe(i, character.Name))));
            return things;
        }

        // Whether this thing came up in these lines already: then it is no feat of memory to mention it.
        public bool CameUpIn(string id, IEnumerable<string> lines)
        {
            List<string> signs = character.AllDetails.FirstOrDefault(d => d.Id == id)?.Signs
                ?? character.EmotionalCues.Find(c => c.Id == id)?.Signs
                ?? Memory.Find(id)?.Keywords;
            return signs != null && signs.Count > 0 && lines.Any(l => ToldTracker.Mentions(l, signs, null));
        }
    }
}
