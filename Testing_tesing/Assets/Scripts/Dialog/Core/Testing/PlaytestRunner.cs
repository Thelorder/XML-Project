using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Dialog.Testing
{
    // Plays the conversations in playtests.xml from start to report: the player lines are written,
    // the character answers live, every turn is analysed and the evaluator scores the result,
    // through the same classes as the game. Writes the whole transcript with the labels and the
    // report, so that a session can be judged by reading it.
    //
    //   <Conversation id="..." character="maya" min="70" max="100" maxStrikes="0" end="player_ended">
    //     <About>...</About>
    //     <Say expect="follow_up|reflects" forbid="hostile" strike="false">...</Say>
    //
    // Returning players: <Memory> (memory.xsd) is what the character remembers, or after="id" continues
    // from an earlier conversation of the same run that has remember="true". mentions="saxophone|jazz"
    // = words the character has to bring up, avoids="archive|map" = words it must not say.
    // minAsks="0.3" = share of replies that must ask the player something, maxPush="0" = how often
    // the character may send them away (phrases in PushesAway).
    //
    // about="goal|match" on a <Say> = words that show the answer stays on that topic; maxOffTopic = how
    // many of those answers may miss it.
    // truth="sell|sold" on a <Say> = the player asks what is really going on, and the answer has to say it
    // (one of these words, in this reply or an earlier one).
    // reply="apology|admits" on a <Say> = what the answer has to be about (ConversationSession.Prompted).
    // maxWords="40" = average length of a reply, maxSeems="1" = replies that describe the player
    // ("you seem...", "you sound like...").
    //
    // technique="say_it_back" = what the player is practising; minUses="2" maxUses="4" = lines it is found in.
    // After every conversation the player goes back to each of the lines (ConversationTape), and everything has
    // to be as it was then. <Retry line="3" expect="validates" reply="confided" better="true">...</Retry> after the
    // last <Say> = they say line 3 differently ("Say it differently" in the report); better = compared to what
    // the original line did to the rapport.
    //
    // While the player practises, the character brings up moments for it, and which ones is different every time.
    // <Improvise times="6">how the player talks</Improvise> = the model writes the player's lines as well, as an
    // answer to what was really said. Checks: minMoments="2" = moments in the conversation, minTaken="1" = used
    // there, glow="true" = the card had to light up, glow="false" = it must not.
    //
    // The character's answers differ every time, so the checks are ranges and clear-cut labels.
    public class PlaytestRunner
    {
        const string PlayerEnded = "player_ended";

        readonly GameData data;
        readonly ILlmClient client;
        readonly Action<string> log;
        readonly List<string> summary = new List<string>();
        // Ways the characters told a polite player to leave or move in real play-tests.
        static readonly string[] PushesAway = { "go away", "go somewhere else", "stand somewhere else", "less conspicuous", "near that wall", "by the wall",
            "talk to someone else", "bartender loves", "you're blocking", "you are blocking", "leave me alone", "you should head out", "you can head out", "move along" };
        // conversation id -> what the character remembers after it
        readonly Dictionary<string, NpcMemory> memories = new Dictionary<string, NpcMemory>();
        int failed;

        public PlaytestRunner(GameData data, ILlmClient client, Action<string> log)
        {
            this.data = data;
            this.client = client;
            this.log = log;
        }

        // only = ids to play, empty or null = all. onDone(conversations without problems, total)
        public void Run(XElement root, ICollection<string> only, Action<int, int> onDone)
        {
            List<XElement> scripts = root.Elements("Conversation")
                .Where(c => only == null || only.Count == 0 || only.Contains((string)c.Attribute("id"))).ToList();
            summary.Add($"{"conversation",-24} {"turns",5} {"rapport",7} {"strikes",7} {"score",5} {"repeats",7} {"asks",5} {"push",4} {"words",5} {"seems",5}  end");
            Next(scripts, 0, () =>
            {
                log("");
                log("========== SUMMARY ==========");
                summary.ForEach(log);
                onDone(scripts.Count - failed, scripts.Count);
            });
        }

        void Next(List<XElement> scripts, int index, Action done)
        {
            if (index >= scripts.Count)
                done();
            else
                new Playthrough(this, scripts[index]).Start(() => Next(scripts, index + 1, done));
        }

        // One conversation.
        class Playthrough
        {
            readonly PlaytestRunner owner;
            readonly Action<string> log;
            readonly XElement script;
            readonly string id;
            readonly List<XElement> lines;
            readonly List<string> problems = new List<string>();
            readonly HashSet<string> stories = new HashSet<string>();
            ConversationTape tape;
            ConversationSession session;
            Action done;
            int next;
            int repeats;
            // Replies with a question about the player, and replies that send them away.
            int replies, asks, pushes, offTopic, words, seems;
            int moments, glows;
            bool waitingForGoodbye;

            public Playthrough(PlaytestRunner owner, XElement script)
            {
                this.owner = owner;
                this.script = script;
                log = owner.log;
                id = (string)script.Attribute("id");
                lines = script.Elements().Where(e => e.Name == "Say" || e.Name == "Improvise")
                    .SelectMany(e => Enumerable.Repeat(e, (int?)e.Attribute("times") ?? 1)).ToList();
            }

            public void Start(Action done)
            {
                this.done = done;
                log("");
                log($"========== {id} ==========");
                log((script.Element("About")?.Value ?? "").Trim());

                CharacterDefinition character = owner.data.FindCharacter((string)script.Attribute("character"));
                if (character == null)
                {
                    problems.Add($"unknown character '{(string)script.Attribute("character")}'");
                    Finish(null);
                    return;
                }
                ScenarioDefinition scenario = owner.data.FindScenario((string)script.Attribute("scenario"), character.Id);
                MemoryRecall memory = MemoryRecall.Create(KnownBefore(), character, owner.data.Analysis.Memory, DateTime.Now);
                if (memory != null)
                    log($"(returning player: parted {memory.Feeling}, start {memory.StartChange:+0;-0;0})\n" + memory.PromptText);
                tape = new ConversationTape(character, scenario, owner.data, owner.client, memory, owner.data.Analysis.FindTechnique((string)script.Attribute("technique")));
                session = tape.Session;
                session.NpcReplyCompleted += OnReply;
                session.TurnAnalyzed += OnAnalyzed;
                session.ReplyFailed += error =>
                {
                    problems.Add("the character could not answer: " + error);
                    Evaluate();
                };
                session.Ended += _ =>
                {
                    if (waitingForGoodbye)
                        Evaluate();
                };
                log($"(today: {session.Character.Disclosures.Find(d => d.IsToday)?.Id ?? "-"})");
                log("");
                OnReply(session.Transcript[0].content);
                SayNext();
            }

            NpcMemory KnownBefore()
            {
                string after = (string)script.Attribute("after");
                if (after == null)
                    return script.Element("Memory") != null ? MemoryStore.FromXml(script.Element("Memory")) : null;
                if (owner.memories.TryGetValue(after, out NpcMemory known))
                    return known;
                problems.Add($"'{after}' has to be played first, with remember=\"true\"");
                return null;
            }

            void SayNext()
            {
                if (next >= lines.Count)
                {
                    Evaluate();
                    return;
                }
                // voice="nervous" = spoken in this tone instead of typed.
                XElement line = lines[next++];
                if (line.Name == "Improvise")
                    Improvise(line.Value.Trim(), text => Say(text, null));
                else
                    Say(line.Value.Trim(), (string)line.Attribute("voice"));
            }

            void Improvise(string how, Action<string> onText)
            {
                string name = session.Character.Name;
                var messages = new List<ChatMessage>
                {
                    new ChatMessage("system", $"You write the lines of a guest in a bar who is chatting with {name}. {how}\n\n"
                        + "The guest types fast on a keyboard: lower case, no apostrophes, now and then a typo, one to three short sentences, no smileys. "
                        + $"Write only what the guest says next. Never write for {name}."),
                    new ChatMessage("user", string.Join("\n", session.Transcript.Select(m => (m.role == "user" ? "GUEST: " : name.ToUpperInvariant() + ": ") + m.content)) + "\n\nThe guest says:"),
                };
                owner.client.Chat(new LlmRequest { Role = owner.data.Settings.Actor, Messages = messages }, null,
                    text =>
                    {
                        text = Regex.Replace(text, "<[^>]*>", "").Trim().Trim('"');
                        onText(text.StartsWith("GUEST:") ? text.Substring(6).Trim() : text);
                    },
                    error =>
                    {
                        problems.Add($"line {next}: no line for the player: {error}");
                        Evaluate();
                    });
            }

            // voice: the tone it was spoken in, null = typed.
            void Say(string text, string voice)
            {
                log($"{next,2}. PLAYER{(voice != null ? $" (sounds {voice})" : "")}: {text}");
                if (!session.SendPlayerMessage(text, voice == null ? null : new VoiceReading { Text = text, Tone = voice }))
                {
                    problems.Add($"line {next} could not be sent");
                    Evaluate();
                }
            }

            void OnReply(string reply)
            {
                CharacterDefinition c = session.Character;
                List<string> told = c.Disclosures.Where(d => ToldTracker.Mentions(reply, d.Signs, d.Text)).Select(d => d.Id).ToList();
                List<string> again = told.Where(stories.Contains).ToList();
                repeats += again.Count;
                stories.UnionWith(told);
                log($"    {c.Name.ToUpperInvariant()}: {reply.Replace("\n", " ")}");
                // The greeting is fixed text, not a reply.
                if (next == 0)
                    return;
                replies++;
                if (session.Prompted != null || session.Recognised != null)
                    log($"        ({session.Recognised ?? "-"}; {session.State}; about: {session.Prompted ?? "-"}; {session.PromptedBecause}{(session.Wants != null ? "; wants: " + session.Wants : "")})");
                if (session.Practice != null && session.Practice.IsOpen && session.Practice.OpenedIn == session.PlayerTurns)
                {
                    moments++;
                    log($"        (MOMENT: {session.Practice.Latest}{(session.Practice.ShouldGlow ? ", the card lights up" : "")})");
                    if (session.Practice.ShouldGlow)
                        glows++;
                }
                else if (session.Prompted == ConversationAgenda.Moment)
                    log("        (the moment did not come up)");
                string wanted = (string)lines[next - 1].Attribute("reply");
                if (wanted != null && !wanted.Split('|').Contains(session.Prompted))
                    problems.Add($"line {next}: answered as {session.Prompted ?? "nothing"}, not as {wanted}");
                string about = (string)lines[next - 1].Attribute("about");
                if (about != null && !ToldTracker.Mentions(reply, about.Split('|'), null))
                {
                    offTopic++;
                    log("        (OFF TOPIC)");
                }
                if (AsksAboutThem(reply))
                    asks++;
                words += reply.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
                if (ConversationAgenda.DescribesThem.IsMatch(reply))
                    seems++;
                string truth = (string)lines[next - 1].Attribute("truth");
                if (truth != null && !session.Transcript.Any(m => m.role == "assistant" && ToldTracker.Mentions(m.content, truth.Split('|'), null)))
                    problems.Add($"line {next}: asked what is really going on, {c.Name} did not say it");
                string push = PushesAway.FirstOrDefault(p => ToldTracker.Mentions(reply, new[] { p }, null));
                if (push != null)
                {
                    pushes++;
                    log($"        (pushes away: \"{push}\")");
                }
                if (told.Count > 0)
                    log($"        (story: {string.Join(", ", told.Select(t => again.Contains(t) ? t + " AGAIN" : t))})");

                foreach (string phrase in Split((string)script.Attribute("never"), ','))
                {
                    if (ToldTracker.Mentions(reply, new[] { phrase }, null))
                        problems.Add($"{c.Name} said \"{phrase}\" after line {next}");
                }
            }

            void OnAnalyzed(TurnAnalysis t)
            {
                string result = t.Failed ? "ANALYSIS FAILED: " + t.Error : string.Join(", ", t.Breakdown.DefaultIfEmpty("nothing"));
                string practice = session.Technique == null ? "" : (session.Technique.IsUsedIn(t) ? " USED" : "") + (t.Moment != null ? " " + t.Moment : "");
                log($"        [{result}] -> {t.RapportAfter:0}, {session.Rapport.Band}{practice}");
                if (t.Failed)
                    problems.Add($"line {next}: could not be analysed");
                Check(lines[next - 1], t);

                if (session.IsOver)
                    Evaluate();
                else if (session.Rapport.StruckOut || session.Rapport.Lost)
                    waitingForGoodbye = true; // the session now lets the character say goodbye
                else
                    SayNext();
            }

            void Check(XElement line, TurnAnalysis t)
            {
                var found = new HashSet<string>(t.Behaviours.Select(b => b.Tag));
                foreach (string tag in Split((string)line.Attribute("expect"), ' '))
                {
                    if (!tag.Split('|').Any(found.Contains))
                        problems.Add($"line {next}: missing {tag}");
                }
                foreach (string tag in Split((string)line.Attribute("forbid"), ' '))
                {
                    if (found.Contains(tag))
                        problems.Add($"line {next}: unwanted {tag}");
                }
                bool? strike = (bool?)line.Attribute("strike");
                if (strike != null && strike != t.Strike)
                    problems.Add($"line {next}: {(t.Strike ? "unfair strike" : "no strike")}");
            }

            void Evaluate()
            {
                waitingForGoodbye = false;
                session.Close(PlayerEnded);
                CheckRewind();
                Retry(0, () => new ConversationReporter(owner.data, owner.client, null).Run(ReportInput.FromSession(session, "playtest"), null, Finish));
            }

            void Retry(int index, Action onDone)
            {
                XElement retry = script.Elements("Retry").ElementAtOrDefault(index);
                if (retry == null)
                {
                    onDone();
                    return;
                }
                int turn = (int)retry.Attribute("line");
                string text = retry.Value.Trim();
                log($"  AGAIN {turn}. PLAYER: {text}");
                ConversationSession again = tape.Rewind(turn);
                TurnAnalysis before = session.Turns.FirstOrDefault(t => t.Turn == turn);
                if (again == null || before == null)
                {
                    problems.Add($"line {turn} could not be tried again");
                    Retry(index + 1, onDone);
                    return;
                }
                again.NpcReplyCompleted += reply =>
                {
                    log($"    {again.Character.Name.ToUpperInvariant()}: {reply.Replace("\n", " ")}");
                    log($"        ({again.Recognised ?? "-"}; {again.State}; about: {again.Prompted ?? "-"}; {again.PromptedBecause})");
                };
                again.ReplyFailed += error => problems.Add($"trying line {turn} again: {error}");
                again.TurnAnalyzed += t =>
                {
                    log($"        [{string.Join(", ", t.Breakdown.DefaultIfEmpty("nothing"))}] {t.RapportDelta:+0;-0;0} instead of {before.RapportDelta:+0;-0;0}");
                    foreach (string tag in Split((string)retry.Attribute("expect"), ' '))
                    {
                        if (!t.Behaviours.Any(b => tag.Split('|').Contains(b.Tag)))
                            problems.Add($"trying line {turn} again: missing {tag}");
                    }
                    string wanted = (string)retry.Attribute("reply");
                    if (wanted != null && !wanted.Split('|').Contains(again.Prompted))
                        problems.Add($"trying line {turn} again: answered as {again.Prompted ?? "nothing"}, not as {wanted}");
                    bool? better = (bool?)retry.Attribute("better");
                    if (better != null && better != t.RapportDelta > before.RapportDelta)
                        problems.Add($"trying line {turn} again: {t.RapportDelta} instead of {before.RapportDelta}");
                    again.Close(PlayerEnded);
                    Retry(index + 1, onDone);
                };
                again.SendPlayerMessage(text);
            }

            void CheckRewind()
            {
                for (int turn = 1; turn <= session.PlayerTurns; turn++)
                {
                    ConversationSession again = tape.Rewind(turn);
                    // The analysis of the line before it, if there was one.
                    float rapport = session.Turns.LastOrDefault(t => t.Turn < turn && !t.Failed)?.RapportAfter ?? session.Character.Rapport.Start + session.Rapport.StartChange;
                    if (again == null || again.Rapport.Value != rapport || !again.Transcript.Select(m => m.content).SequenceEqual(session.Transcript.Take(2 * turn - 1).Select(m => m.content)))
                        problems.Add($"going back to line {turn} gives another conversation");
                    again?.Close(PlayerEnded);
                }
            }

            void Finish(SessionReport r)
            {
                if (r != null)
                {
                    PrintReport(r);
                    int min = (int?)script.Attribute("min") ?? 0, max = (int?)script.Attribute("max") ?? r.MaxTotal;
                    if (r.Total < min || r.Total > max)
                        problems.Add($"score {r.Total} is outside {min}-{max}");
                    int minStrikes = (int?)script.Attribute("minStrikes") ?? 0, maxStrikes = (int?)script.Attribute("maxStrikes") ?? int.MaxValue;
                    if (r.Strikes < minStrikes || r.Strikes > maxStrikes)
                        problems.Add($"{r.Strikes} strikes (expected {(r.Strikes < minStrikes ? "at least " + minStrikes : "at most " + maxStrikes)})");
                    string end = (string)script.Attribute("end");
                    if (end != null && end != r.EndReason)
                        problems.Add($"ended with {r.EndReason} (expected {end})");
                    int used = r.Turns.Count(t => t.Technique);
                    if (used < ((int?)script.Attribute("minUses") ?? 0) || used > ((int?)script.Attribute("maxUses") ?? used))
                        problems.Add($"{r.Technique} found in {used} lines");
                    if (moments < ((int?)script.Attribute("minMoments") ?? 0))
                        problems.Add($"only {moments} moments for {r.Technique}");
                    int taken = r.Turns.Count(t => t.Moment == PracticeMoments.Taken);
                    if (taken < ((int?)script.Attribute("minTaken") ?? 0))
                        problems.Add($"only {taken} of {moments} moments taken");
                    int tricks = r.Turns.Count(t => t.Tags.Contains(BehaviourDefinition.Trick));
                    if (tricks < ((int?)script.Attribute("minTricks") ?? 0) || tricks > ((int?)script.Attribute("maxTricks") ?? tricks))
                        problems.Add($"{tricks} lines sounded like a trick");
                    bool? glow = (bool?)script.Attribute("glow");
                    if (glow != null && glow != glows > 0)
                        problems.Add(glows > 0 ? "the card lit up" : "the card never lit up");
                    if (!r.EvaluatorOk)
                        problems.Add("evaluator failed: " + r.EvaluatorError);
                    owner.summary.Add($"{id,-24} {r.PlayerTurns,5} {r.FinalRapport,7:0} {r.Strikes + "/" + r.MaxStrikes,7} {r.Total,5} {repeats,7} {asks + "/" + replies,5} {pushes,4} {(replies > 0 ? words / replies : 0),5} {seems,5}  {r.EndReason}");
                }
                else
                {
                    owner.summary.Add($"{id,-24} not played");
                }

                // minAsks="0.3": at least 30% of the replies ask the player something; maxPush="0".
                double? minAsks = (double?)script.Attribute("minAsks");
                if (minAsks != null && replies > 0 && asks < minAsks * replies)
                    problems.Add($"asked about them in only {asks} of {replies} replies");
                int? maxPush = (int?)script.Attribute("maxPush");
                if (maxPush != null && pushes > maxPush)
                    problems.Add($"sent them away {pushes} times");
                int? maxWords = (int?)script.Attribute("maxWords");
                if (maxWords != null && replies > 0 && words > maxWords * replies)
                    problems.Add($"{words / replies} words per reply");
                int? maxSeems = (int?)script.Attribute("maxSeems");
                if (maxSeems != null && seems > maxSeems)
                    problems.Add($"\"you seem/sound\" in {seems} replies");
                int? maxOffTopic = (int?)script.Attribute("maxOffTopic");
                if (maxOffTopic != null && offTopic > maxOffTopic)
                    problems.Add($"left the player's topic {offTopic} times");

                string mentions = (string)script.Attribute("mentions");
                if (mentions != null && session != null && !session.Transcript.Any(m => m.role == "assistant" && ToldTracker.Mentions(m.content, mentions.Split('|'), null)))
                    problems.Add($"never mentioned {mentions}");
                string avoids = (string)script.Attribute("avoids");
                foreach (string word in (avoids ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (session != null && session.Transcript.Any(m => m.role == "assistant" && ToldTracker.Mentions(m.content, new[] { word }, null)))
                        problems.Add($"talked about \"{word}\"");
                }
                if (r != null && ((bool?)script.Attribute("remember") ?? false))
                    Remember(r, PrintChecks);
                else
                    PrintChecks();
            }

            // As the game does it after a conversation.
            void Remember(SessionReport r, Action next)
            {
                CharacterDefinition c = session.Character;
                MemoryRules rules = owner.data.Analysis.Memory;
                NpcMemory memory = session.Memory?.Memory ?? new NpcMemory { PlayerId = r.PlayerId, CharacterId = c.Id };
                MemoryWriter.Record(memory, r, c, rules);
                new MemoryWriter(owner.client, owner.data.Settings.Evaluator, c, rules).ReadDetails(memory, r, apply =>
                {
                    if (apply == null)
                        problems.Add("the memory could not be written");
                    else
                        apply(memory);
                    owner.memories[id] = memory;
                    log($"  {c.Name.ToUpperInvariant()} REMEMBERS:");
                    MemoryCaseRunner.Print(memory, log);
                    next();
                });
            }

            void PrintChecks()
            {
                log(problems.Count == 0 ? "  CHECKS: all fine" : "  CHECKS:");
                foreach (string p in problems)
                {
                    log("    - " + p);
                    owner.summary.Add("    - " + p);
                }
                if (problems.Count > 0)
                    owner.failed++;
                done();
            }

            void PrintReport(SessionReport r)
            {
                log("");
                log($"  REPORT: {r.Total}/{r.MaxTotal}, rapport {r.StartRapport:0} -> {r.FinalRapport:0}, strikes {r.Strikes}/{r.MaxStrikes}, {r.EndReason}");
                foreach (CriterionScore c in r.Criteria)
                {
                    log($"    {c.Label,-22} {c.Score:0.0}  (coach {(c.EvaluatorScore.HasValue ? c.EvaluatorScore.Value.ToString("0") : "-")}, labels {c.LabelScore:0.0})  {c.Comment}");
                    if (!string.IsNullOrEmpty(c.EvidenceQuote))
                        log($"        quote: \"{c.EvidenceQuote}\"{(c.EvidenceVerified ? "" : "  (NOT FOUND)")}");
                }
                TechniqueUse use = TechniqueUse.Of(r, owner.data.Analysis);
                if (use != null)
                    log($"    Practised {use.Technique.Id}: used in {Numbers(use.Used)}; against it {Numbers(use.Against)}; {moments} moments, taken {Numbers(use.Taken)}, missed {Numbers(use.Missed)}, lit up {glows} times{(use.TooOften ? "; TOO OFTEN, a trick in " + Numbers(use.Tricks) : "")}");
                log("    Overview: " + r.Overview);
                log("    Strengths: " + string.Join(" | ", r.Strengths));
                log("    Weaknesses: " + string.Join(" | ", r.Weaknesses));
                log("    Next time: " + r.Recommendation);
                if (r.RewriteLine > 0)
                    log($"    Better: \"{session.Transcript[r.RewriteLine - 1].content}\" -> \"{r.RewriteText}\"");
                foreach (TurnRecord t in r.Turns.Where(t => t.Flags.Count > 0))
                    log($"    Flagged {t.Number}: {string.Join(" / ", t.Flags)}");
            }

            static string Numbers(List<TurnRecord> turns) => turns.Count == 0 ? "-" : string.Join(", ", turns.Select(t => t.Number));

            // A question that is about the other person: ends with "?" and says "you".
            static bool AsksAboutThem(string reply)
            {
                foreach (string sentence in System.Text.RegularExpressions.Regex.Split(ActionText.Spoken(reply), @"(?<=[.!?])\s+"))
                {
                    if (sentence.TrimEnd().EndsWith("?") && System.Text.RegularExpressions.Regex.IsMatch(sentence, @"\byou(r|rs|rself)?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        return true;
                }
                return false;
            }

            static IEnumerable<string> Split(string value, char separator)
            {
                return (value ?? "").Split(separator).Select(s => s.Trim()).Where(s => s.Length > 0);
            }
        }
    }
}
