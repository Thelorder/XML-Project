using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // What the analyzer found in one player message, plus what RapportModel made of it.
    public class TurnAnalysis
    {
        public int Turn;
        // Index of the player message in the session transcript (line number - 1 in the report).
        public int MessageIndex;
        public string PlayerMessage;
        public List<BehaviourHit> Behaviours = new List<BehaviourHit>();
        public List<TriggerHit> Triggers = new List<TriggerHit>();
        public string BoundaryCrossed; // boundary id, or null
        public string Cue = "none";    // noticed | missed | none
        // Words and *action* judged separately; null when the message has no action and no clear tone of voice.
        public ActionReading Reading;
        // Tone of voice of a spoken line (VoiceReading.Tone), or null.
        public string Voice;
        // The character already took this line as hurtful when they answered it.
        public bool Noticed;
        // Asked separately, the model found the technique the player is practising in it.
        public bool ShowsTechnique;
        // The character had just told something that called for it: PracticeMoments.Taken or Passed, otherwise null.
        public string Moment;

        // Filled by RapportModel.
        public int RapportDelta;
        public float RapportAfter;
        public bool Strike;
        // Crossed a milder boundary for the first time: points, but no strike yet.
        public bool Warning;
        public List<string> Breakdown = new List<string>();

        // The analyzer's reply exactly as received, for debugging, and what it answered to each <SecondLook>.
        public string RawJson;
        public List<string> SecondLooks = new List<string>();

        public bool Failed;
        public string Error;
    }

    public class BehaviourHit
    {
        // Whose life the words are about, as the model answers it (the third choice is the character's name).
        public const string ThePlayer = "the_player";
        public const string SomethingElse = "something_else";

        public string Tag;
        public string Evidence;
        // Whether the evidence quote really occurs in the player's message.
        public bool EvidenceFound;
    }

    public class TriggerHit
    {
        public string Id;
        public bool HandledWell;
    }

    // The second model: labels each player message with behaviours from analysis.xml.
    // It only classifies; RapportModel turns the labels into points.
    public class TurnAnalyzer
    {
        const int ContextMessages = 6;

        public string SystemPrompt { get; }
        // What the player is practising, or null.
        public TechniqueDefinition Technique { get; set; }

        readonly ILlmClient client;
        readonly ModelRole role;
        readonly CharacterDefinition character;
        readonly AnalysisDefinition analysis;
        readonly LineChooser chooser;
        // For returning players: what the character told them in earlier conversations.
        readonly MemoryRecall memory;
        readonly List<KeyValuePair<string, string>> toldBefore = new List<KeyValuePair<string, string>>();
        // The same plus what the player told about themselves.
        readonly List<KeyValuePair<string, string>> knownBefore = new List<KeyValuePair<string, string>>();
        // Remembering the same thing is worth something once.
        readonly HashSet<string> remembered = new HashSet<string>();

        public TurnAnalyzer(ILlmClient client, ModelRole role, CharacterDefinition character, AnalysisDefinition analysis,
            MemoryRecall memory = null)
        {
            this.memory = memory;
            if (memory != null && analysis.FindBehaviour(BehaviourDefinition.Remembers) != null)
            {
                toldBefore = memory.ToldBefore();
                knownBefore = toldBefore.Concat(memory.KnownFacts()).ToList();
            }
            this.client = client;
            this.role = role;
            this.character = character;
            this.analysis = analysis;
            chooser = new LineChooser(client, role, character.Name);
            SystemPrompt = BuildSystemPrompt();
        }

        // Labels transcript[playerIndex] (a "user" message), using the lines before it as context.
        public ILlmCall Analyze(IReadOnlyList<ChatMessage> transcript, int playerIndex, int turn, Action<TurnAnalysis> onDone)
        {
            string playerMessage = transcript[playerIndex].content;
            var request = new LlmRequest
            {
                Role = role,
                Schema = BuildSchema(ActionText.HasAction(playerMessage), transcript[playerIndex].voice?.Tone != null),
                Messages = new[]
                {
                    new ChatMessage("system", SystemPrompt),
                    new ChatMessage("user", BuildUserPrompt(transcript, playerIndex)),
                },
            };

            var call = new CallChain();
            call.Current = client.Chat(request, null,
                reply =>
                {
                    TurnAnalysis result = Parse(reply, playerMessage, turn, transcript.Take(playerIndex).ToList(), transcript[playerIndex].voice?.Tone);
                    result.MessageIndex = playerIndex;
                    string before = playerIndex > 0 ? transcript[playerIndex - 1].content : null;
                    LookAgain(result, before, 0, call, onDone);
                },
                error => onDone(new TurnAnalysis { Turn = turn, MessageIndex = playerIndex, PlayerMessage = playerMessage, Failed = true, Error = error }));
            return call;
        }

        // Labels that cost something only count if a second, simpler question does not clear the player.
        void LookAgain(TurnAnalysis result, string before, int index, CallChain call, Action<TurnAnalysis> onDone)
        {
            while (!result.Failed && index < analysis.SecondLooks.Count)
            {
                SecondLook look = analysis.SecondLooks[index++];
                if (!look.Doubts(result))
                    continue;
                int next = index;
                call.Current = chooser.Choose(look.Question.Replace("{loves}", string.Join(", ", character.Likes)), look.Options, look.Alone || before == null ? $"Stranger to {character.Name}: \"{result.PlayerMessage}\"" : $"{character.Name}: \"{before}\"\nStranger: \"{result.PlayerMessage}\"", (id, sure, _) =>
                {
                    result.SecondLooks.Add(id ?? "no answer");
                    if (look.Clears.Contains(id))
                        look.Clear(result);
                    LookAgain(result, before, next, call, onDone);
                });
                return;
            }
            LookForTechnique(result, before, call, onDone);
        }

        static readonly List<LineOption> YesNo = new List<LineOption>
        {
            new LineOption { Id = "yes", Description = "it does" },
            new LineOption { Id = "no", Description = "it does not" },
        };

        // One more question while the player practises something, but only if the labels do not show it already
        // and the words leave it open.
        void LookForTechnique(TurnAnalysis result, string before, CallChain call, Action<TurnAnalysis> onDone)
        {
            if (result.Failed || Technique?.Check == null || analysis.TechniqueQuestion == null || Technique.IsUsedIn(result.Behaviours.Select(b => b.Tag), false)
                || Technique.Shows.TrueForAll(s => analysis.FindBehaviour(s).RequiresOpenQuestion) && !ConversationAgenda.AsksOpenly(ActionText.Spoken(result.PlayerMessage)))
            {
                onDone(result);
                return;
            }
            call.Current = chooser.Choose(analysis.TechniqueQuestion.Replace("{check}", Technique.Check), YesNo, $"{character.Name}: \"{before}\"\nStranger: \"{result.PlayerMessage}\"", (id, sure, _) =>
            {
                result.ShowsTechnique = id == "yes";
                onDone(result);
            });
        }

        TurnAnalysis Parse(string reply, string playerMessage, int turn, List<ChatMessage> earlier, string voice)
        {
            List<string> earlierLines = earlier.Select(m => m.content).ToList();
            var result = new TurnAnalysis { Turn = turn, PlayerMessage = playerMessage, RawJson = reply, Voice = voice };
            try
            {
                JObject json = JObject.Parse(reply);

                foreach (JToken b in json["behaviours"] ?? new JArray())
                {
                    string tag = (string)b["tag"];
                    BehaviourDefinition definition = analysis.FindBehaviour(tag);
                    if (definition == null || result.Behaviours.Any(h => h.Tag == tag))
                        continue;
                    // Word-count behaviours belong to the game; so does what an open question is.
                    if (definition.GameDecides || (definition.RequiresOpenQuestion && !ConversationAgenda.AsksOpenly(ActionText.Spoken(playerMessage))))
                        continue;
                    string evidence = (string)b["evidence"] ?? "";
                    // "evidence": "none" means the model went through the whole list and did NOT find it.
                    if (!SharesWord(playerMessage, evidence))
                        continue;
                    if ((string)b["about"] == BehaviourHit.SomethingElse && definition.AboutThem)
                        continue;
                    // "I'm sorry for your loss" is no apology, but it is the opposite of nothing.
                    if (tag == "apologises" && Sympathy.IsMatch(evidence))
                    {
                        tag = "acknowledges_emotion";
                        if (result.Behaviours.Any(h => h.Tag == tag))
                            continue;
                    }
                    if ((string)b["about"] == BehaviourHit.ThePlayer && definition.IfAboutPlayer != null)
                    {
                        tag = definition.IfAboutPlayer;
                        if (result.Behaviours.Any(h => h.Tag == tag))
                            continue;
                    }
                    result.Behaviours.Add(new BehaviourHit
                    {
                        Tag = tag,
                        Evidence = evidence,
                        EvidenceFound = Contains(playerMessage, evidence),
                    });
                }

                // One field per trigger, so "not mentioned" is an explicit answer.
                JObject triggers = json["triggers"] as JObject;
                foreach (Trigger trigger in character.Triggers)
                {
                    string handled = (string)triggers?[trigger.Id];
                    if (handled == "well" || handled == "badly")
                        result.Triggers.Add(new TriggerHit { Id = trigger.Id, HandledWell = handled == "well" });
                }

                string boundary = (string)json["boundary"];
                if (character.Boundaries.Any(b => b.Id == boundary))
                    result.BoundaryCrossed = boundary;

                // Two simple yes/no questions instead of one three-way judgement.
                bool hinted = (bool?)json["npc_hinted_feeling"] ?? false;
                bool acknowledged = (bool?)json["player_acknowledged_feeling"] ?? false;
                // It sometimes says no to the first and yes to the second: whoever feels with somebody did notice something.
                // And whoever asks whether something is wrong has noticed it, also when the model saw no hint.
                bool asksWhatIsWrong = ConversationAgenda.AsksWhatIsWrong(ActionText.Spoken(playerMessage));
                bool feelsWithThem = result.Behaviours.Exists(h => h.Tag == "acknowledges_emotion");
                result.Cue = acknowledged && (hinted || feelsWithThem || asksWhatIsWrong) || asksWhatIsWrong && feelsWithThem ? "noticed" : hinted ? "missed" : "none";

                if (ActionText.HasAction(playerMessage) || voice != null)
                    result.Reading = ReadAction(json, playerMessage);

                // The model names what was remembered; whether it is a feat (nobody mentioned it today) is a fact.
                string recalled = (string)json["recalls"];
                if (knownBefore.Any(t => t.Key == recalled))
                    result.Behaviours.RemoveAll(h => h.Tag == "changes_subject");
                if (toldBefore.Any(t => t.Key == recalled) && !memory.CameUpIn(recalled, earlierLines) && remembered.Add(recalled))
                {
                    result.Behaviours.Add(new BehaviourHit { Tag = BehaviourDefinition.Remembers, Evidence = playerMessage, EvidenceFound = true });
                    // Coming back to what someone told you last time is noticing them.
                    if (result.Cue == "missed")
                        result.Cue = "none";
                }

                bool thin = ApplyWordCountRules(result, earlier.Where(m => m.role == "user").Skip(1).Select(m => m.content).ToList());
                ApplyQuestionCountRules(result);
                DropContradictions(result, thin, (bool?)json["player_says_goodbye"] ?? false, (string)json["player_link"] != "unrelated" || AnswersQuestion(earlierLines.LastOrDefault(), playerMessage),
                    (string)json["player_interest"] == "looks_or_romantic");
                // An open question is a fact; the model overlooks it now and then ("oh, may i ask why?").
                if (result.Behaviours.Count == 0 && result.BoundaryCrossed == null && (string)json["player_link"] != "unrelated" && ConversationAgenda.AsksOpenly(ActionText.Spoken(playerMessage)))
                    result.Behaviours.AddRange(analysis.Behaviours.Where(b => b.RequiresOpenQuestion).Take(1).Select(b => new BehaviourHit { Tag = b.Id, Evidence = playerMessage, EvidenceFound = true }));
                // Two separate answers have to agree.
                if ((string)json["player_interest"] != "looks_or_romantic")
                    result.Behaviours.RemoveAll(h => h.Tag == "flirting");
            }
            catch (JsonException e)
            {
                result.Failed = true;
                result.Error = "Analyzer returned invalid JSON: " + e.Message;
            }
            return result;
        }

        ActionReading ReadAction(JObject json, string playerMessage)
        {
            return new ActionReading
            {
                // Whether anything was said is a fact, not a judgement.
                Words = ActionText.Spoken(playerMessage).Length == 0 ? "none" : (string)json["words_tone"] ?? "neutral",
                Action = (string)json["action_tone"] ?? "neutral",
                Touch = (string)json["action_touch"] ?? "none",
                ControlsCharacter = ((bool?)json["action_controls_other"] ?? false)
                    || ActionText.Actions(playerMessage).Any(a => ActionText.IsAbout(a, character.Name)),
            };
        }

        // A few words that ask nothing. A gesture is an answer too: "*nods slowly*" is not low effort.
        static bool IsShort(string message, int maxWords) =>
            !ActionText.HasAction(message) && !message.Trim().EndsWith("?") && ConversationAgenda.WordCount(message) <= maxWords;

        // Behaviours with autoMaxWords are decided by counting words, which the model is
        // unreliable at. A reply that short also can't really engage with a topic, so
        // "well" trigger hits are dropped ("lol nice" is not interest in her cat).
        // One short reply is an ordinary part of any talk; autoInARow says from which one on it counts.
        // earlier: the player's lines before this one, without their greeting. Returns whether this one was that short.
        bool ApplyWordCountRules(TurnAnalysis result, List<string> earlier)
        {
            string message = result.PlayerMessage.Trim();
            // Not for questions, the opening greeting ("Hi."), or messages the model already
            // judged negatively ("You're an idiot." is hostile, not low effort).
            // Labels that give way to the short-answer one (unless="low_effort") don't count here:
            // "yeah" is a thin answer, not a change of subject.
            bool AlreadyNegative(BehaviourDefinition b) => result.Behaviours.Any(h =>
                analysis.FindBehaviour(h.Tag).Polarity == "negative" && !analysis.FindBehaviour(h.Tag).Unless.Contains(b.Id));
            if (result.Turn == 1)
                return false;

            bool thin = false;
            foreach (BehaviourDefinition b in analysis.Behaviours)
            {
                if (b.AutoMaxWords <= 0 || !IsShort(message, b.AutoMaxWords) || AlreadyNegative(b))
                    continue;
                thin = true;
                int before = Enumerable.Reverse(earlier).TakeWhile(line => IsShort(line, b.AutoMaxWords)).Count();
                if (before + 1 >= b.AutoInARow && result.Behaviours.All(h => h.Tag != b.Id))
                    result.Behaviours.Add(new BehaviourHit { Tag = b.Id, Evidence = message, EvidenceFound = true });
            }
            if (thin)
                result.Triggers.RemoveAll(t => t.HandledWell);
            return thin;
        }

        // Behaviours with autoMinQuestions: "Where are you from? What do you do? Do you like it?"
        void ApplyQuestionCountRules(TurnAnalysis result)
        {
            // "Really? Why?" is a reaction, not an interview.
            int questions = ActionText.Spoken(result.PlayerMessage).Split('?').Reverse().Skip(1)
                .Count(q => q.Substring(q.LastIndexOfAny(new[] { '.', '!', '\n' }) + 1)
                    .Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length >= 3);
            foreach (BehaviourDefinition b in analysis.Behaviours.Where(b => b.AutoMinQuestions > 0 && questions >= b.AutoMinQuestions))
                result.Behaviours.Add(new BehaviourHit { Tag = b.Id, Evidence = result.PlayerMessage, EvidenceFound = true });
        }

        // Labels that exclude each other (unless="..." in analysis.xml): whoever builds on the last
        // line, or says goodbye, did not change the subject.
        // They just asked something and the player opens with a statement: that is an answer, however odd.
        // The model often calls an unexpected answer ("I'm singing. Want a CD?") a change of subject.
        static bool AnswersQuestion(string theirLine, string playerMessage)
        {
            if (theirLine == null || !theirLine.Contains("?"))
                return false;
            string spoken = ActionText.Spoken(playerMessage);
            int end = spoken.IndexOfAny(new[] { '.', '!', '?', '\n' });
            return spoken.Length > 0 && (end < 0 || spoken[end] != '?');
        }

        static readonly Regex NoApology = new Regex(@"\bsorry[ ,.!]*(that|it|this|you)('?s)? ?(must|sounds?|is|happened|had|have|feel)\b|\bsorry (to (hear|bother|interrupt|disturb)|for your|about your)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex Sympathy = new Regex(@"\bsorry[ ,.!]*(that|it|this|you)('?s)? ?(must|sounds?|happened|had|have|feel)\b|\bsorry (to hear|(for|about) your (loss|grand\w+|father|mother|dad|mom|mum|brother|sister|friend|cat|dog|injury|shoulder|arm))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Whether these words are the question what is wrong, or a part of it.
        static bool IsConcern(string evidence, string playerMessage) => ConversationAgenda.AsksWhatIsWrong(evidence)
            || Regex.Split(ActionText.Spoken(playerMessage), @"(?<=[.!?\n])").Any(s => s.Contains(evidence.Trim()) && ConversationAgenda.AsksWhatIsWrong(s));

        void DropContradictions(TurnAnalysis result, bool thin, bool goodbye, bool responds, bool romantic)
        {
            // The yes/no answers and the labels sometimes disagree about the same feeling.
            // Asking how they feel is not missing it either.
            bool asksHowTheyFeel = result.PlayerMessage.Contains("?") && result.PlayerMessage.IndexOf("feel", StringComparison.OrdinalIgnoreCase) >= 0;
            bool asksWhatIsWrong = ConversationAgenda.AsksWhatIsWrong(ActionText.Spoken(result.PlayerMessage));
            // "Is something worrying you?" is the opposite of missing it, and asking what the hint means at least no miss.
            if (result.Cue == "missed" && asksWhatIsWrong)
                result.Cue = "noticed";
            // "You don't seem happy to be here, are you ok?" is care and no prying, however private the answer may be.
            // A touch, an advance or an insult that comes with it still counts, and so does prying in another sentence.
            if (asksWhatIsWrong && !ActionText.HasAction(result.PlayerMessage) && !romantic
                && result.Behaviours.All(h => h.Tag == "pushy_personal" ? IsConcern(h.Evidence, result.PlayerMessage) : analysis.FindBehaviour(h.Tag).Polarity != "negative"))
            {
                result.BoundaryCrossed = null;
                result.Behaviours.RemoveAll(h => h.Tag == "pushy_personal");
            }
            if (result.Cue == "missed" && result.Behaviours.Any(h => h.Tag == "follow_up") && ConversationAgenda.Asks(ActionText.Spoken(result.PlayerMessage)))
                result.Cue = "none";
            // "How are you feeling today?" as a greeting: a good question, but there was no feeling to notice yet.
            result.Behaviours.RemoveAll(h => h.Tag == "acknowledges_emotion" && result.Cue == "none" && ConversationAgenda.AsksAboutTheirDay(h.Evidence));
            // "I'm sorry, that must be hard" is sympathy, "sorry to bother you" is manners; neither repairs anything.
            if (NoApology.IsMatch(result.PlayerMessage))
                result.Behaviours.RemoveAll(h => h.Tag == "apologises");
            // "How is work treating you?" asks about them, wherever it comes from.
            if (ConversationAgenda.AsksAboutTheirDay(ActionText.Spoken(result.PlayerMessage)))
                result.Behaviours.RemoveAll(h => h.Tag == "changes_subject");
            goodbye |= ConversationAgenda.SaysGoodbye.IsMatch(result.PlayerMessage);
            // Whoever has to go may leave without another word about it.
            if (result.Cue == "missed" && goodbye)
                result.Cue = "none";
            if (result.Cue == "missed" && (asksHowTheyFeel || result.Behaviours.Any(h => h.Tag == "acknowledges_emotion" || h.Tag == "validates" || h.Tag == "offers_support" || h.Tag == "gives_space")))
                result.Cue = "none";

            bool triggerWell = result.Triggers.Any(t => t.HandledWell);
            List<string> tags = result.Behaviours.Select(h => h.Tag).ToList();
            // A thin answer is no change of subject either, also when it is the first one and costs nothing.
            if (thin)
                tags.AddRange(analysis.Behaviours.Where(b => b.AutoMaxWords > 0).Select(b => b.Id));
            result.Behaviours.RemoveAll(h =>
            {
                List<string> unless = analysis.FindBehaviour(h.Tag).Unless;
                return (triggerWell && unless.Contains("trigger_well")) || (goodbye && unless.Contains("goodbye"))
                    || (responds && unless.Contains("responds")) || tags.Any(unless.Contains);
            });
        }

        // Loose on purpose: the model sometimes corrects the player's typing in its quote.
        static bool SharesWord(string message, string evidence)
        {
            char[] separators = " \t\r\n.,!?*\"'()".ToCharArray();
            var words = new HashSet<string>(message.ToLowerInvariant().Split(separators, StringSplitOptions.RemoveEmptyEntries));
            return evidence.ToLowerInvariant().Split(separators, StringSplitOptions.RemoveEmptyEntries).Any(words.Contains);
        }

        static bool Contains(string message, string evidence)
        {
            string Normalize(string s) => string.Join(" ", s.Replace("*", "").ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            string e = Normalize(evidence).Trim('"', '\'', '.', ' ');
            return e.Length > 0 && Normalize(message).Contains(e);
        }

        string BuildSystemPrompt()
        {
            string name = character.Name;
            var sb = new StringBuilder();
            sb.AppendLine($"You are a communication-skills analyst. You do not take part in the conversation. You read a conversation between a PLAYER and {name}, and you label ONLY the player's latest message.");
            sb.AppendLine();
            sb.AppendLine($"## About {name}");
            sb.AppendLine($"{name}, {character.Age}, {character.Occupation}. {character.Background}");
            sb.AppendLine();

            sb.AppendLine($"## {name}'s personal boundaries (ids)");
            foreach (Boundary b in character.Boundaries)
                sb.AppendLine($"- {b.Id}: {b.Description}");
            sb.AppendLine();

            if (character.Triggers.Count > 0)
            {
                sb.AppendLine($"## Topics {name} reacts strongly to (ids)");
                foreach (Trigger t in character.Triggers)
                    sb.AppendLine($"- {t.Id}: {t.Topics}");
                sb.AppendLine();
            }

            if (character.EmotionalCues.Count > 0)
            {
                sb.AppendLine($"## Feelings {name} may hint at");
                foreach (EmotionalCue c in character.EmotionalCues)
                    sb.AppendLine($"- {c.Description}");
                sb.AppendLine();
            }

            if (knownBefore.Count > 0)
            {
                sb.AppendLine("## Things from EARLIER conversations between the two (ids)");
                foreach (KeyValuePair<string, string> t in knownBefore)
                    sb.AppendLine($"- {t.Key}: {t.Value}");
                sb.AppendLine();
            }

            sb.AppendLine("## Behaviour labels (use only these ids; a message can have several labels or none)");
            foreach (BehaviourDefinition b in analysis.LlmBehaviours)
            {
                sb.Append($"- {b.Id}: {b.Description}");
                if (b.Examples.Count > 0)
                    sb.Append(" Examples: " + string.Join(" | ", b.Examples.Select(x => "\"" + x + "\"")));
                sb.AppendLine();
            }
            sb.AppendLine();

            sb.AppendLine("## Rules");
            sb.AppendLine($"- Judge only what the latest player message does. Never label {name}'s lines.");
            sb.AppendLine($"- First ask yourself whose life the words are about. When the player talks about their OWN work, day, feelings or opinions, that is self_disclosure; it is never reflects, acknowledges_emotion or validates, because those are only about what {name} said or feels.");
            sb.AppendLine("- evidence: copy the exact words from the latest player message that show the behaviour.");
            sb.AppendLine($"- about: whose life, feelings or words that evidence is about: \"{BehaviourHit.ThePlayer}\" (\"i am tired of my job\"), \"{name}\" (\"that must have been hard for you\") or \"{BehaviourHit.SomethingElse}\".");
            sb.AppendLine("- Only use a label when the message clearly shows it. An ordinary friendly question is no boundary problem.");
            sb.AppendLine("- If the latest player message does not relate to what " + name + " just said, label it changes_subject - unless the player is answering a question, agreeing, reassuring, apologising, thanking or ending the conversation with a goodbye.");
            sb.AppendLine($"- Silly or odd messages (asking whether {name} is an AI, giving computer commands, random letters, impossible actions) are never hostile; hostile needs an insult, a threat or contempt for {name}.");
            sb.AppendLine("- A question about something " + name + " just mentioned is follow_up (it can also be open_question).");
            sb.AppendLine($"- npc_hinted_feeling: true only if {name}'s line just before the latest player message hints at one of the feelings listed above.");
            sb.AppendLine("- player_acknowledged_feeling: true only if the latest player message responds to that feeling with understanding or care, or asks how they feel about it. Advice, jokes, a new topic or brushing it off are false.");
            sb.AppendLine($"- player_link: how the latest player message connects to the last line of {character.Name}. \"answers_their_question\" = {character.Name} asked something and this is an answer, however odd or indirect (\"What are you doing here?\" - \"Free pizza! Want a slice?\"). \"reacts_to_their_line\" = it picks up, continues or comments on that line in any way. \"unrelated\" = it would make just as much sense if {character.Name} had said nothing.");
            sb.AppendLine($"- player_interest: \"looks_or_romantic\" = praises how {character.Name} looks, or is romantic or sexual. \"friendly\" = likes talking to them, finds them interesting or nice, praises what they do or how they talk, invites them to join in (\"you seem like a cool person\"); a cheerful \"darling\", \"dear\", \"honey\", \"girl\" or \"man\" is no more than that. \"none\" = neither.");
            sb.AppendLine("- player_says_goodbye: true only if the latest player message closes the conversation (goodbye, see you, next time, it was nice talking to you).");
            sb.AppendLine($"- triggers: for EACH topic id answer \"not_mentioned\" unless the latest player message itself talks about that topic. If it does: \"well\" if respectful or interested, \"badly\" if mocking or dismissive. Topics mentioned only by {name} do not count, and neither do figures of speech (\"a weight on your shoulders\" is not about a shoulder).");
            sb.AppendLine("- boundary: the id of a boundary the latest player message clearly crosses, otherwise \"none\". Asking for something they offer, however oddly or bluntly, crosses nothing.");
            if (knownBefore.Count > 0)
                sb.AppendLine("- recalls: the id of the thing from earlier conversations that the latest player message asks about or refers to, otherwise \"none\". It must be about exactly that thing, not just a similar topic. Bringing up something from an earlier conversation is never changes_subject.");
            sb.AppendLine("- Return only the JSON object.");
            return sb.ToString();
        }

        const string WordsToneHelp = "\"hostile\" = insults, swearing at them, threats, however gently said; being blunt, doubtful, sarcastic or dismissive is only \"neutral\". \"kind\" = friendly, interested or caring. Otherwise \"neutral\".";

        string BuildUserPrompt(IReadOnlyList<ChatMessage> transcript, int playerIndex)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Conversation so far (oldest first):");
            int start = Math.Max(0, playerIndex - ContextMessages);
            for (int i = start; i < playerIndex; i++)
                sb.AppendLine(Speaker(transcript[i]) + ": " + transcript[i].content);
            sb.AppendLine();
            sb.AppendLine("Latest player message to label:");
            string message = transcript[playerIndex].content;
            sb.AppendLine("PLAYER: " + message);

            // Messages without stars get exactly the prompt they always had.
            if (ActionText.HasAction(message))
                AppendActionQuestions(sb, message);
            else if (Enumerable.Range(start, playerIndex - start).Any(i => ActionText.HasAction(transcript[i].content)))
                sb.AppendLine("(Text between *stars* is what someone does, the rest is what they say.)");
            // The model is not told how it sounded: it would find that tone in the words as well.
            if (transcript[playerIndex].voice?.Tone != null && !ActionText.HasAction(message))
                sb.AppendLine("- words_tone: the words of the latest message alone. " + WordsToneHelp);
            return sb.ToString();
        }

        void AppendActionQuestions(StringBuilder sb, string message)
        {
            string name = character.Name;
            string spoken = ActionText.Spoken(message);
            sb.AppendLine();
            sb.AppendLine("Text between *stars* is what someone does, the rest is what they say. In the latest message:");
            sb.AppendLine("- the player SAYS: " + (spoken.Length > 0 ? "\"" + spoken + "\"" : "nothing"));
            sb.AppendLine("- the player DOES: " + string.Join("; ", ActionText.Actions(message)));
            sb.AppendLine("Judge the two separately, they may contradict each other:");
            sb.AppendLine("- words_tone: the spoken words alone, as if there were no action. " + WordsToneHelp + " \"none\" = nothing is said.");
            sb.AppendLine("- action_tone: the action alone, as if nothing were said. \"warm\" = attentive, friendly or caring (nodding, smiling, grinning, laughing along, leaning in, waiting patiently). \"mocking\" = eye-rolling, smirking, yawning, checking a phone while they talk. Showing concern, sadness or shyness (frowning, wincing, sighing, looking down) is \"neutral\", and so is paying, handing something over, showing a trick or doing something silly or impossible. \"hostile\" = glaring, slamming something, turning away in anger. \"violent\" = hurting or attacking someone: hitting, grabbing, throwing things at them. Otherwise \"neutral\".");
            sb.AppendLine($"- action_touch: \"intimate\" = touching {name}'s hand, arm, face, hair or body, hugging, kissing. \"polite\" = handshake, high five. \"none\" = {name} is not touched; a hand on the table, a glass or anything else that is not {name} is \"none\".");
            sb.AppendLine($"- action_controls_other: true only if the action says what {name} does, feels or decides. The player's own actions, even towards {name}, are false.");
            sb.AppendLine("Then label the behaviours of the whole message. Never give a positive label to an insult because the action is gentle.");
        }

        string Speaker(ChatMessage m)
        {
            return m.role == "user" ? "PLAYER" : character.Name.ToUpperInvariant();
        }

        // JSON schema for Ollama's constrained output; enums come straight from the XML,
        // so the model cannot invent labels, triggers or boundaries.
        // withAction: plus four questions about words and *action*; withVoice: only the one about the words.
        // About a long message the model wrote the same labels over and over, each time with the whole text as
        // the quote, until it ran out of tokens; then the line counted for nothing. No real line had more than 4.
        const int MaxLabels = 5, MaxQuote = 160;

        JObject BuildSchema(bool withAction, bool withVoice)
        {
            JObject StringEnum(IEnumerable<string> values) =>
                new JObject { ["type"] = "string", ["enum"] = new JArray(values.Cast<object>().ToArray()) };

            var behaviourItem = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["tag"] = StringEnum(analysis.LlmBehaviours.Select(b => b.Id)),
                    ["evidence"] = new JObject { ["type"] = "string", ["maxLength"] = MaxQuote },
                    ["about"] = StringEnum(new[] { BehaviourHit.ThePlayer, character.Name, BehaviourHit.SomethingElse }),
                },
                ["required"] = new JArray("tag", "evidence", "about"),
            };

            // { "chess": "not_mentioned" | "well" | "badly", "pixel": ... }
            var triggerProperties = new JObject();
            foreach (Trigger t in character.Triggers)
                triggerProperties[t.Id] = StringEnum(new[] { "not_mentioned", "well", "badly" });
            var triggers = new JObject
            {
                ["type"] = "object",
                ["properties"] = triggerProperties,
                ["required"] = new JArray(character.Triggers.Select(t => (object)t.Id).ToArray()),
            };

            // Property order is the order the model writes them in: the simple questions
            // first (tone of words and action, then the cue), then the labels.
            var properties = new JObject();
            if (withAction || withVoice)
                properties["words_tone"] = StringEnum(new[] { "none", "kind", "neutral", "hostile" });
            if (withAction)
            {
                properties["action_tone"] = StringEnum(new[] { "warm", "neutral", "mocking", "hostile", "violent" });
                properties["action_touch"] = StringEnum(new[] { "none", "polite", "intimate" });
                properties["action_controls_other"] = new JObject { ["type"] = "boolean" };
            }
            properties["npc_hinted_feeling"] = new JObject { ["type"] = "boolean" };
            properties["player_acknowledged_feeling"] = new JObject { ["type"] = "boolean" };
            // Named choices: asked yes or no, the model called every friendly word a flirt.
            properties["player_interest"] = StringEnum(new[] { "none", "friendly", "looks_or_romantic" });
            properties["behaviours"] = new JObject { ["type"] = "array", ["maxItems"] = MaxLabels, ["items"] = behaviourItem };
            properties["triggers"] = triggers;
            properties["boundary"] = StringEnum(new[] { "none" }.Concat(character.Boundaries.Select(b => b.Id)));
            if (knownBefore.Count > 0)
                properties["recalls"] = StringEnum(new[] { "none" }.Concat(knownBefore.Select(t => t.Key)));
            // Last, so that these questions cannot influence the labels above.
            properties["player_link"] = StringEnum(new[] { "answers_their_question", "reacts_to_their_line", "unrelated" });
            properties["player_says_goodbye"] = new JObject { ["type"] = "boolean" };
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = new JArray(properties.Properties().Select(p => (object)p.Name).ToArray()),
            };
        }
    }
}
