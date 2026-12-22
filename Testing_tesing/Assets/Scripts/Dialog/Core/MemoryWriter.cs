using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // Turns a finished conversation into memory, in two steps:
    //   Record      - what the game already knows (ending, feeling, topics, stories told); instant.
    //   ReadDetails - one model call for what only a reader can tell: facts about the player,
    //                 promises, a moment that stayed, a summary.
    // A wrong memory would come back in every later conversation, so the model has to quote the
    // transcript and everything without a real quote is thrown away. Importance is never asked
    // for: the model names the kind of fact, analysis.xml says how much that kind matters.
    public class MemoryWriter
    {
        const int MaxNewFacts = 6;
        const int MaxNewPromises = 3;
        const int MaxTextLength = 160;

        readonly ILlmClient client;
        readonly ModelRole role;
        readonly CharacterDefinition character;
        readonly MemoryRules rules;
        readonly bool storeQuotes;
        readonly string playerName;

        // storeQuotes = false (no transcripts in settings.xml): remembers the facts, not the words.
        // playerName: never written down, only used to recognise it.
        public MemoryWriter(ILlmClient client, ModelRole role, CharacterDefinition character, MemoryRules rules,
            bool storeQuotes = true, string playerName = null)
        {
            this.client = client;
            this.role = role;
            this.character = character;
            this.rules = rules;
            this.storeQuotes = storeQuotes;
            this.playerName = playerName;
        }

        // ---------- step 1: what the game knows ----------

        // Returns false if this conversation is already part of the memory.
        public static bool Record(NpcMemory memory, SessionReport report, CharacterDefinition character, MemoryRules rules)
        {
            if (string.CompareOrdinal(report.Id, memory.LastSession ?? "") <= 0)
                return false;

            memory.MeetingCount++;
            memory.LastSession = report.Id;
            memory.Meetings.Insert(0, new MemoryMeeting
            {
                Session = report.Id,
                Number = memory.MeetingCount,
                Ended = report.Ended,
                EndReason = report.EndReason,
                Feeling = FeelingAfter(report, character),
                FinalRapport = report.FinalRapport,
                Strikes = report.Strikes,
                Boundary = report.Turns.Select(t => t.Boundary).FirstOrDefault(b => !string.IsNullOrEmpty(b)),
                Topics = report.Turns.SelectMany(t => t.Triggers).GroupBy(t => t.Id)
                    // Mishandled once is what stays.
                    .Select(g => new TriggerHit { Id = g.Key, HandledWell = g.All(t => t.HandledWell) }).ToList(),
                Pending = report.HasTranscript,
            });

            var told = new ToldTracker(character);
            told.ReadReply(report.Opening);
            foreach (TurnRecord t in report.Turns)
                told.ReadReply(t.Npc);
            memory.Told = memory.Told.Union(told.ToldIds()).ToList();

            memory.Prune(rules);
            return true;
        }

        static string FeelingAfter(SessionReport r, CharacterDefinition character)
        {
            bool walkedOut = r.EndReason == ConversationSession.EndBoundaryStrikes || r.EndReason == ConversationSession.EndRapportLost;
            if (walkedOut) return RapportModel.Cold;
            // Who starts cold with everybody and ends a little less so did not part on bad terms.
            if (r.FinalRapport < Math.Min(r.ColdBelow, character.Rapport.Start)) return RapportModel.Cold;
            return r.FinalRapport >= r.WarmAbove ? RapportModel.Warm : RapportModel.Neutral;
        }

        // ---------- step 2: what the model reads in it ----------

        // onDone gets a function that puts the details into a memory, or null if the model failed.
        // (A function, because the memory on disk may have changed in the meantime.)
        public ILlmCall ReadDetails(NpcMemory known, SessionReport report, Action<Action<NpcMemory>> onDone)
        {
            List<Line> lines = Lines(report);
            var request = new LlmRequest
            {
                Role = role,
                Schema = BuildSchema(known),
                Messages = new[]
                {
                    new ChatMessage("system", BuildSystemPrompt()),
                    new ChatMessage("user", BuildUserPrompt(known, lines)),
                },
            };
            return client.Chat(request, null,
                reply =>
                {
                    JObject json;
                    try
                    {
                        json = JObject.Parse(reply);
                    }
                    catch (JsonException e)
                    {
                        DialogLog.Warning("[Memory] The model returned invalid JSON: " + e.Message);
                        onDone(null);
                        return;
                    }
                    onDone(memory => Apply(memory, report.Id, json, lines));
                },
                error =>
                {
                    DialogLog.Warning("[Memory] " + error);
                    onDone(null);
                });
        }

        class Line
        {
            public bool IsPlayer;
            public string Text;
            // Without the *actions*: "*pets my dog*" is play-acting, not a fact.
            public string Spoken;
        }

        static List<Line> Lines(SessionReport report)
        {
            var lines = new List<Line>();
            void Add(bool player, string text)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    lines.Add(new Line { IsPlayer = player, Text = text, Spoken = ActionText.Spoken(text) });
            }
            Add(false, report.Opening);
            foreach (TurnRecord t in report.Turns)
            {
                Add(true, t.Player);
                Add(false, t.Npc);
            }
            return lines;
        }

        string BuildSystemPrompt()
        {
            string name = character.Name;
            var sb = new StringBuilder();
            sb.AppendLine($"You write down what {name} remembers after a conversation, so that {name} can pick it up next time. You read a finished conversation between a PLAYER and {name} ({character.Age}, {character.Occupation}).");
            sb.AppendLine();
            sb.AppendLine("## kindest, meanest");
            sb.AppendLine($"kindest: the warmest thing the PLAYER said to or about {name} (a compliment, comfort, support), copied exactly. meanest: the most hurtful thing the PLAYER said to or about {name} (an insult, mockery), copied exactly. \"none\" if the PLAYER said nothing like that. Something sad about the PLAYER's own life is neither.");
            sb.AppendLine();
            sb.AppendLine("## regret");
            sb.AppendLine("Something the PLAYER once tried, gave up, failed at, did not dare to do or still regrets, copied exactly from one PLAYER line, however small and wherever it hides in a long message (\"i wanted to learn the violin but i quit after a month\"). \"none\" if there is nothing like that.");
            sb.AppendLine();
            sb.AppendLine("## facts");
            sb.AppendLine("What the PLAYER told about their own life and tastes that a good friend would still know next time. One entry per thing: \"I'm a nurse, I have my driving test in May and I love jazz\" is three facts. Be concrete: the instrument, the subject, the date. For each one:");
            sb.AppendLine("- quote: the words of the PLAYER that say it, copied exactly from one PLAYER line.");
            sb.AppendLine("- fact: the same in a few plain words, starting with a verb and without a name: \"plays the saxophone\", \"has a sister who is a nurse\", \"is allergic to nuts\".");
            sb.AppendLine("- kind: one of");
            foreach (MemoryKind k in rules.Kinds)
                sb.AppendLine($"  - {k.Id}: {k.Description}");
            sb.AppendLine("- keywords: two to four single words that would bring it up again (\"saxophone\", \"music\", \"jazz\"); for an allergy or the like also where it matters (\"nuts\", \"snack\", \"food\").");
            sb.AppendLine("- known: the id from the list of things already remembered if this is the same thing again or newer information about it, otherwise \"none\".");
            sb.AppendLine($"Only what the PLAYER clearly said about themselves. Not what {name} said, not guesses, not questions, not jokes, not small talk about this evening, not what they think of {name}. Most conversations contain few facts or none: an empty list is a good answer.");
            sb.AppendLine("Never write down the player's name, address, phone number or e-mail.");
            sb.AppendLine();
            sb.AppendLine("## promises");
            sb.AppendLine($"Something the PLAYER or {name} said they will do for the other, or that they agreed to do together, after today. by = who promised, quote = their exact words, promise = in a few words, starting with a verb (\"invite them when he opens his own bar\"). If one asks for something and the other agrees, the one who AGREES makes the promise: quote that answer, not the request. Not advice, not wishes, not goodbyes such as \"see you\" or \"good luck\". Usually empty.");
            sb.AppendLine();
            sb.AppendLine("## settled");
            sb.AppendLine("For every promise already remembered: \"done\" if it was kept in this conversation, if someone says that it was kept, or if it was called off; otherwise \"open\". A kept promise belongs here and not in facts or promises.");
            sb.AppendLine();
            sb.AppendLine("## summary");
            sb.AppendLine("One sentence of at most 20 words: what the two talked about. Only what is in the conversation, no judgement, no names except " + name + "'s.");
            sb.AppendLine();
            sb.AppendLine("Text between *stars* is what someone does, the rest is what they say. Return only the JSON object.");
            return sb.ToString();
        }

        string BuildUserPrompt(NpcMemory known, List<Line> lines)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Already remembered from earlier conversations:");
            foreach (MemoryItem i in known.Items.Where(i => !i.Settled))
                sb.AppendLine($"- {i.Id}: {Describe(i, character.Name)}");
            if (known.Items.All(i => i.Settled))
                sb.AppendLine("- nothing yet");
            sb.AppendLine();
            sb.AppendLine("Conversation:");
            foreach (Line line in lines)
                sb.AppendLine((line.IsPlayer ? "PLAYER" : character.Name.ToUpperInvariant()) + ": " + line.Text);
            return sb.ToString();
        }

        public static string Describe(MemoryItem i, string name)
        {
            return !i.IsPromise ? "the player " + i.Text
                : i.PromisedBy == MemoryItem.Npc ? $"{name} promised to {i.Text}" : $"the player promised to {i.Text}";
        }

        JObject BuildSchema(NpcMemory known)
        {
            JObject Str() => new JObject { ["type"] = "string" };
            JObject Choice(IEnumerable<string> values) => new JObject { ["type"] = "string", ["enum"] = new JArray(values.Cast<object>().ToArray()) };
            JObject Many(JObject items) => new JObject { ["type"] = "array", ["items"] = items };
            // Property order is writing order: the quote first, so the model finds the place before it says what it means.
            JObject Object(params (string name, JObject type)[] properties)
            {
                var all = new JObject();
                foreach (var p in properties)
                    all[p.name] = p.type;
                return new JObject
                {
                    ["type"] = "object",
                    ["properties"] = all,
                    ["required"] = new JArray(properties.Select(p => (object)p.name).ToArray()),
                };
            }
            string[] none = { "none" };
            List<MemoryItem> open = known.Items.Where(i => !i.Settled).ToList();

            // One field per promise, so that "still open" is an explicit answer.
            JObject settled = Object(open.Where(i => i.IsPromise).Select(i => (i.Id, Choice(new[] { "open", "done" }))).ToArray());
            return Object(
                // Two direct questions, and before the facts: as "a moment, if there was one" the answer was mostly none.
                ("kindest", Str()),
                ("meanest", Str()),
                ("regret", Str()),
                ("settled", settled),
                ("facts", Many(Object(
                    ("quote", Str()),
                    ("fact", Str()),
                    ("kind", Choice(rules.Kinds.Select(k => k.Id))),
                    ("keywords", Many(Str())),
                    ("known", Choice(none.Concat(open.Where(i => !i.IsPromise).Select(i => i.Id))))))),
                ("promises", Many(Object(
                    ("quote", Str()),
                    ("by", Choice(new[] { "player", character.Id })),
                    ("promise", Str()),
                    ("keywords", Many(Str()))))),
                ("summary", Str()));
        }

        // ---------- checking and merging ----------

        void Apply(NpcMemory memory, string session, JObject json, List<Line> lines)
        {
            MemoryMeeting meeting = memory.Meetings.Find(m => m.Session == session);
            if (meeting == null)
                return;
            meeting.Pending = false;

            foreach (JProperty p in (json["settled"] as JObject ?? new JObject()).Properties().Where(p => (string)p.Value == "done"))
            {
                MemoryItem promise = memory.Items.Find(i => i.Id == p.Name && i.IsPromise);
                if (promise != null)
                    promise.Settled = true;
            }
            string hurtful = FindMoment(lines, (string)json["meanest"]);
            string moment = hurtful ?? FindMoment(lines, (string)json["kindest"]);

            foreach (JToken f in (json["facts"] as JArray ?? new JArray()).Take(MaxNewFacts))
            {
                string quote = FindQuote(lines, (string)f["quote"], true);
                string text = VerbFirst(Clean((string)f["fact"]));
                if (quote == null || text == null || IsPrivate(text) || rules.Kinds.Count == 0)
                    continue;
                string kind = KindFor((string)f["kind"], text + " " + quote);
                // "I'm not allergic to anything" is nothing that has to be remembered for ever.
                if (rules.FindKind(kind) is MemoryKind k && k.Keep && k.Signs.Any(s => IsDenied(text, s) || IsDenied(quote, s)))
                    continue;
                // A compliment for the character says nothing about the player.
                if (quote == moment && !(rules.FindKind(kind)?.Keep ?? false))
                    continue;
                AddFact(memory, meeting.Number, new MemoryItem
                {
                    Kind = kind,
                    Text = text,
                    // "Hi, I'm Tom, I play the drums": the fact is fine, the sentence is not.
                    Quote = IsPrivateQuote(quote) ? null : quote,
                    Keywords = Keywords(f["keywords"]),
                }, (string)f["known"]);
            }
            AddRegret(memory, meeting.Number, WholeSentence(lines, FindQuote(lines, (string)json["regret"], true)));
            AddOverlooked(memory, meeting.Number, lines);

            foreach (JToken p in (json["promises"] as JArray ?? new JArray()).Take(MaxNewPromises))
            {
                bool byPlayer = (string)p["by"] == "player";
                string quote = FindQuote(lines, (string)p["quote"], byPlayer);
                string text = VerbFirst(Clean((string)p["promise"]));
                // "Start with the endgames" is advice, "send me an invite" a request: who promises says I or we.
                if (Has(quote, "good luck") || Has(text, "wish") || !Regex.IsMatch(quote ?? "", @"\b(i|we|i['’]?ll|we['’]?ll|let['’]?s)\b", RegexOptions.IgnoreCase))
                    continue;
                if (quote == null || text == null || IsPrivate(text))
                    continue;
                var item = new MemoryItem
                {
                    PromisedBy = byPlayer ? MemoryItem.Player : MemoryItem.Npc,
                    Text = text,
                    Quote = storeQuotes && !IsPrivateQuote(quote) ? quote : null,
                    Keywords = Keywords(p["keywords"]),
                    LastMeeting = meeting.Number,
                };
                MemoryItem same = memory.Items.Find(i => i.IsPromise && !i.Settled && i.PromisedBy == item.PromisedBy && SameThing(i, item));
                if (same != null)
                {
                    Refresh(same, meeting.Number);
                    continue;
                }
                // The same from both sides is a request and the answer to it; the answer counts and comes last.
                memory.Items.RemoveAll(i => i.IsPromise && i.LastMeeting == meeting.Number && i.PromisedBy != item.PromisedBy && SameThing(i, item));
                item.Id = memory.NewId(true);
                memory.Items.Add(item);
            }
            if (moment != null && storeQuotes && !IsPrivateQuote(moment))
            {
                meeting.Moment = moment;
                meeting.MomentHurt = hurtful != null;
            }
            string summary = Clean((string)json["summary"]);
            if (summary != null && !IsPrivate(summary))
                meeting.Summary = summary;

            memory.Prune(rules);
        }

        void AddFact(NpcMemory memory, int meeting, MemoryItem fact, string knownId)
        {
            fact.LastMeeting = meeting;
            if (memory.Items.Any(i => i.IsPromise && SameThing(i, fact)))
                return;
            MemoryItem same = memory.Items.Find(i => i.Id == knownId && !i.IsPromise)
                ?? memory.Items.Find(i => !i.IsPromise && SameThing(i, fact))
                // "looking for a job as an architect", then "starts as an architect in january": the news replaces it.
                ?? memory.Items.Find(i => !i.IsPromise && i.LastMeeting < meeting && i.Kind == fact.Kind
                    && i.Keywords.Count > 0 && i.Keywords.Count(fact.Keywords.Contains) >= Math.Max(2, i.Keywords.Count * 0.6f));
            if (!storeQuotes)
                fact.Quote = null;
            if (same == null)
            {
                fact.Id = memory.NewId(false);
                memory.Items.Add(fact);
                return;
            }
            Refresh(same, meeting);
            // Newer information wins, but something that must never be forgotten is not overwritten
            // by a harmless remark about the same thing.
            if (rules.Keeps(same) && !rules.Keeps(fact))
                return;
            same.Kind = fact.Kind;
            same.Text = fact.Text;
            same.Quote = fact.Quote;
            same.Keywords = fact.Keywords.Union(same.Keywords).Take(6).ToList();
        }

        static void Refresh(MemoryItem item, int meeting)
        {
            if (item.LastMeeting < meeting)
                item.Mentions++;
            item.LastMeeting = Math.Max(item.LastMeeting, meeting);
        }

        // Asked for on its own: in the list of facts the model kept leaving out "i signed up once but got
        // too embarrassed", which is exactly what a friend would come back to.
        void AddRegret(NpcMemory memory, int meeting, string quote)
        {
            if (!storeQuotes || quote == null || quote.EndsWith("?") || IsPrivateQuote(quote) || !IsAboutSpeaker(quote) || rules.FindKind("life") == null)
                return;
            AddFact(memory, meeting, new MemoryItem
            {
                Kind = "life",
                Text = "said: \"" + Shorten(quote) + "\"",
                Quote = Shorten(quote),
                Keywords = Regex.Matches(quote.ToLowerInvariant(), @"\p{L}{5,}").Cast<Match>().Select(m => m.Value)
                    .Where(w => !Vague.Contains(w)).Distinct().OrderByDescending(w => w.Length).Take(4).ToList(),
            }, null);
        }

        // "i regret it a little" says nothing without the words before it.
        static string WholeSentence(List<Line> lines, string quote)
        {
            return quote == null ? null : lines.Where(l => l.IsPlayer).SelectMany(l => Sentences(l.Spoken))
                .FirstOrDefault(s => TextMatch.Contains(s, quote)) ?? quote;
        }

        static readonly HashSet<string> Vague = new HashSet<string>
        {
            "about", "after", "again", "because", "before", "could", "didnt", "first", "little", "maybe", "never", "probably", "really",
            "should", "sometimes", "still", "thing", "things", "think", "though", "tried", "wanted", "where", "which", "while", "would", "wouldnt",
        };

        // "I'm allergic to peanuts" must not get lost because the model found something else more
        // interesting: sentences with a sign of a kind that is never forgotten are noted as they are.
        void AddOverlooked(NpcMemory memory, int meeting, List<Line> lines)
        {
            if (!storeQuotes)
                return;
            foreach (MemoryKind kind in rules.Kinds.Where(k => k.Keep && k.Signs.Count > 0))
            {
                foreach (string sentence in lines.Where(l => l.IsPlayer).SelectMany(l => Sentences(l.Spoken)))
                {
                    if (sentence.EndsWith("?") || IsPrivateQuote(sentence) || !IsAboutSpeaker(sentence))
                        continue;
                    string sign = kind.Signs.Find(s => Has(sentence, s) && !IsDenied(sentence, s));
                    if (sign == null || memory.Items.Any(i => i.LastMeeting == meeting && kind.Signs.Any(s => Has(i.Text + " " + i.Quote, s))))
                        continue;
                    AddFact(memory, meeting, new MemoryItem
                    {
                        Kind = kind.Id,
                        Text = "said: \"" + Shorten(sentence) + "\"",
                        Quote = Shorten(sentence),
                        Keywords = new List<string> { sign },
                    }, null);
                }
            }
        }

        static bool Has(string text, string sign)
        {
            return ToldTracker.Mentions(text, new[] { sign }, null);
        }

        // "I'm not allergic to anything" is no allergy.
        static bool IsDenied(string sentence, string sign)
        {
            return Regex.IsMatch(sentence, @"(\b(not|no|never|without|nobody|none)\b|n['’]?t\b)(\s+\w+){0,2}\s+" + Regex.Escape(sign), RegexOptions.IgnoreCase);
        }

        static bool IsAboutSpeaker(string sentence)
        {
            return Regex.IsMatch(sentence, @"\b(i|im|ive|my|me)\b", RegexOptions.IgnoreCase);
        }

        // The kind the model chose, unless the words leave no doubt ("allergic" is never just a taste).
        string KindFor(string chosen, string text)
        {
            MemoryKind certain = rules.Kinds.Find(k => k.Signs.Any(s => Has(text, s) && !IsDenied(text, s)));
            return certain?.Id ?? rules.FindKind(chosen)?.Id ?? rules.Kinds.Last().Id;
        }

        // The quote if this speaker really said it. The model corrects typing mistakes while copying,
        // so a sentence that shares most of the words counts too, and is stored the way it was said.
        static string FindQuote(List<Line> lines, string quote, bool player)
        {
            quote = Clean(quote)?.Trim('"');
            if (string.IsNullOrEmpty(quote))
                return null;
            List<Line> own = lines.Where(l => l.IsPlayer == player).ToList();
            HashSet<string> wanted = Words(quote);
            // "I" or "yes" is in every conversation and proves nothing.
            if (wanted.Count < 3 && !wanted.Any(w => w.Length > 3))
                return null;
            if (own.Any(l => TextMatch.Contains(l.Spoken, quote)))
                return quote;

            if (wanted.Count < 3)
                return null;
            return own.SelectMany(l => Sentences(l.Spoken))
                .Where(s => wanted.Count(Words(s).Contains) >= wanted.Count * 0.6f)
                .Select(Shorten).FirstOrDefault();
        }

        // What stays is said to the character, and more than "thank you" or "how are you?".
        static string FindMoment(List<Line> lines, string quote)
        {
            quote = FindQuote(lines, quote, true);
            return quote != null && !quote.EndsWith("?") && Words(quote).Count >= 4
                && Regex.IsMatch(quote, @"\b(you|your|youre|yours|u|ur)\b", RegexOptions.IgnoreCase) ? quote : null;
        }

        static bool SameThing(MemoryItem a, MemoryItem b)
        {
            HashSet<string> x = Words(a.Text), y = Words(b.Text);
            x.ExceptWith(Filler);
            y.ExceptWith(Filler);
            int shared = x.Count(y.Contains);
            return shared > 0 && shared >= Math.Min(x.Count, y.Count) * 0.67f;
        }

        static readonly HashSet<string> Filler = new HashSet<string>
        {
            "a", "an", "the", "is", "are", "was", "has", "have", "had", "to", "of", "and", "in", "at", "for", "with", "their", "them", "they",
            "said", "likes", "like", "loves", "love", "enjoys", "plays", "works", "wants", "his", "her", "my", "when", "he", "she", "who",
        };

        static HashSet<string> Words(string text)
        {
            return new HashSet<string>(Regex.Matches((text ?? "").ToLowerInvariant(), @"[\p{L}\p{N}']+").Cast<Match>().Select(m => m.Value));
        }

        static IEnumerable<string> Sentences(string text)
        {
            return Regex.Matches(text ?? "", @"[^.!?\n]+[.!?]*").Cast<Match>().Select(m => m.Value.Trim()).Where(s => s.Length > 0);
        }

        // Names and contact details are never stored, whatever the model thinks of them.
        static readonly Regex Private = new Regex(
            @"@|https?:|www\.|(\d[\s\-/]?){6,}|\b(phone number|e-?mail|home address|my name|is named|is called|call me|i live at|lives at)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        bool IsPrivate(string text)
        {
            return Private.IsMatch(text ?? "") || (!string.IsNullOrWhiteSpace(playerName) && Has(text, playerName));
        }

        // In someone's own words a name can also hide behind "I'm".
        bool IsPrivateQuote(string quote)
        {
            return IsPrivate(quote) || Regex.IsMatch(quote ?? "", @"\b(I['’]?m|I am)\s+\p{Lu}\p{Ll}");
        }

        List<string> Keywords(JToken array)
        {
            return (array as JArray ?? new JArray()).Select(t => ((string)t ?? "").Replace(",", " ").Trim().ToLowerInvariant())
                .Where(k => k.Length > 2 && k.Length < 30 && !IsPrivate(k)).Distinct().Take(4).ToList();
        }

        static string Clean(string text)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || text.TrimEnd('.').ToLowerInvariant() == "none")
                return null;
            return Shorten(text);
        }

        // "Study biology." -> "study biology", to fit into "They ...".
        static string VerbFirst(string text)
        {
            text = text?.TrimEnd('.', ' ');
            if (string.IsNullOrEmpty(text))
                return null;
            return text.Length > 1 && char.IsLower(text[1]) ? char.ToLowerInvariant(text[0]) + text.Substring(1) : text;
        }

        static string Shorten(string text)
        {
            return text.Length <= MaxTextLength ? text : text.Substring(0, MaxTextLength).TrimEnd() + "...";
        }
    }
}
