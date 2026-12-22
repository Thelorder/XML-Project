using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // One conversation between the player and a character: the message history, the
    // turn limits from <ConversationRules>, the Actor LLM replies, and after every reply
    // the turn analysis that moves rapport. No Unity code, so the console harness can
    // run the exact same flow.
    //
    // Per turn: player message -> actor reply (streamed) -> analyzer labels the message
    // -> RapportModel updates -> next actor prompt carries the new mood.
    public class ConversationSession
    {
        public const string EndTurnLimit = "turn_limit";
        public const string EndBoundaryStrikes = "boundary_strikes";
        public const string EndRapportLost = "rapport_lost";

        public CharacterDefinition Character { get; }
        // Where the conversation takes place; null = no scenario, character greeting only.
        public ScenarioDefinition Scenario { get; }
        public RapportModel Rapport { get; }
        public DateTime StartedAt { get; } = DateTime.Now;
        public DateTime EndedAt { get; private set; }
        public int PlayerTurns { get; private set; }
        public bool IsActorBusy { get; private set; }
        public bool IsAnalyzing { get; private set; }
        public bool IsOver { get; private set; }
        public string EndReason { get; private set; }

        public bool CanSend => !IsOver && !IsActorBusy && !IsAnalyzing;
        public int TurnsLeft => Character.Rules.MaxTurns - PlayerTurns;
        public bool ReachedMinTurns => PlayerTurns >= Character.Rules.MinTurns;

        // What was actually said, without the system prompt or hidden notes.
        public IReadOnlyList<ChatMessage> Transcript => transcript;
        public IReadOnlyList<TurnAnalysis> Turns => turns;

        public event Action NpcReplyStarted;
        public event Action<string> NpcToken;
        public event Action<string> NpcReplyCompleted;
        public event Action<string> ReplyFailed;
        public event Action<TurnAnalysis> TurnAnalyzed;
        public event Action<string> Ended;

        readonly ILlmClient client;
        readonly ModelRole actor;
        readonly AnalysisDefinition analysis;
        readonly TurnAnalyzer analyzer;
        // Hidden notes are never stored here; they are added to each actor request only.
        readonly List<ChatMessage> transcript = new List<ChatMessage>();
        readonly List<TurnAnalysis> turns = new List<TurnAnalysis>();
        // Stories already told, questions already asked: left out of the next prompt.
        readonly ToldTracker told;
        ILlmCall actorCall;
        ILlmCall analyzerCall;

        // What the character remembers about the player, or null if they never met.
        public MemoryRecall Memory { get; }

        readonly Random random;
        // When the character brings up what happened today, and how often it was asked for.
        readonly int todayTurn;
        int todayRequests;
        // Turn of the last thing the character started, and the moves already used.
        int lastInitiative;
        // Turn in which an overdue feeling was last asked for: never twice in a row.
        int lastCue;
        readonly HashSet<InitiativeMove> usedMoves = new HashSet<InitiativeMove>();

        // What the hidden note asked for in the latest turn ("today", "cue", "move", "share" or null), for the tests.
        public string Prompted { get; private set; }

        // random: only the tests pass one, to get the same conversation twice.
        public ConversationSession(CharacterDefinition character, ScenarioDefinition scenario, GameData data, ILlmClient client,
            MemoryRecall memory = null, Random random = null)
        {
            this.random = random ?? new Random();
            character = character.ForToday(memory?.Memory.Told, this.random);
            todayTurn = this.random.Next(2, 5) + (memory != null ? 1 : 0); // a returning player is asked about themselves first
            Memory = memory;
            Character = character;
            Scenario = scenario;
            this.client = client;
            actor = data.Settings.Actor;
            analysis = data.Analysis;
            Rapport = new RapportModel(character, analysis, memory?.StartChange ?? 0);
            analyzer = new TurnAnalyzer(client, data.Settings.Analyzer, character, analysis, memory);

            string greeting = memory != null ? scenario?.ReturnGreeting(memory.Feeling) : null;
            transcript.Add(new ChatMessage("assistant", greeting ?? scenario?.Greeting ?? character.Greeting));
            told = new ToldTracker(character, memory?.Memory.Told);
            told.ReadReply(transcript[0].content);
        }

        // Returns false if the message can't be sent right now (busy, analysing or over).
        public bool SendPlayerMessage(string text)
        {
            if (!CanSend || string.IsNullOrWhiteSpace(text))
                return false;

            PlayerTurns++;
            bool lastTurn = TurnsLeft <= 0;
            transcript.Add(new ChatMessage("user", text.Trim()));
            int playerIndex = transcript.Count - 1;

            string note = Rapport.MoodNote() + StoryNote(text, lastTurn);
            if (Memory != null)
                note += Memory.NoteFor(text) + Memory.Nudge(PlayerTurns, Rapport.Band);
            // Small models turn into interviewers that end every reply with a question.
            // Pacing is decided here instead: never two question-endings in a row.
            if (LastNpcReplyAskedQuestion())
                note += " Do not ask a question in this reply: answer, and if you like add a new thought of your own.";
            note += ActionNote(text);
            // Same for *actions*: without pacing every single reply gets one. When the player
            // acts, the character may always answer with a gesture.
            if (LastNpcReplyHadAction() && !ActionText.HasAction(text))
                note += " Speech only this time: no * characters in this reply.";
            if (lastTurn)
                note += " This is the last exchange: reply, then bring the conversation to a natural close.";

            RequestActorReply(BuildActorMessages(note, null),
                onDone: () =>
                {
                    if (lastTurn)
                        End(EndTurnLimit);
                    AnalyzeTurn(playerIndex);
                },
                onFailed: () =>
                {
                    // Undo the turn so the player can simply try again.
                    PlayerTurns--;
                    transcript.RemoveAt(playerIndex);
                    Memory?.Undo();
                });
            return true;
        }

        // Stops everything; called when the player closes the conversation.
        public void Close(string reason)
        {
            // Left in the middle of a reply: the unanswered player line is not part of the conversation.
            if (actorCall != null && transcript.Count > 0 && transcript[transcript.Count - 1].role == "user")
            {
                transcript.RemoveAt(transcript.Count - 1);
                PlayerTurns--;
            }
            actorCall?.Abort();
            analyzerCall?.Abort();
            actorCall = analyzerCall = null;
            IsActorBusy = IsAnalyzing = false;
            End(reason);
        }

        void AnalyzeTurn(int playerIndex)
        {
            IsAnalyzing = true;
            int turnNumber = PlayerTurns;
            analyzerCall = analyzer.Analyze(transcript, playerIndex, turnNumber, result =>
            {
                analyzerCall = null;
                IsAnalyzing = false;

                if (result.Failed)
                    DialogLog.Warning($"[Analyzer] turn {turnNumber}: {result.Error}");
                else
                {
                    Rapport.Apply(result);
                    told.NoteTriggers(result.Triggers);
                }
                turns.Add(result);
                TurnAnalyzed?.Invoke(result);

                if (!IsOver && Rapport.StruckOut)
                    SayGoodbye(EndBoundaryStrikes);
                else if (!IsOver && Rapport.Lost)
                    SayGoodbye(EndRapportLost);
            });
        }

        // Too many strikes or no rapport left: the character ends the conversation in their own words.
        void SayGoodbye(string reason)
        {
            // There is no new player line, so a placeholder user turn carries the instruction.
            var cue = new ChatMessage("user", "(The other person is waiting for your reply.)");
            RequestActorReply(BuildActorMessages(analysis.Moods.Leave, cue),
                onDone: () => End(reason),
                onFailed: () => End(reason));
        }

        void RequestActorReply(List<ChatMessage> messages, Action onDone, Action onFailed)
        {
            IsActorBusy = true;
            NpcReplyStarted?.Invoke();
            actorCall = client.Chat(new LlmRequest { Role = actor, Messages = messages },
                token => NpcToken?.Invoke(token),
                reply =>
                {
                    actorCall = null;
                    IsActorBusy = false;
                    reply = CleanReply(reply);
                    transcript.Add(new ChatMessage("assistant", reply));
                    told.ReadReply(reply);
                    NpcReplyCompleted?.Invoke(reply);
                    onDone();
                },
                error =>
                {
                    actorCall = null;
                    IsActorBusy = false;
                    onFailed();
                    ReplyFailed?.Invoke(error);
                });
        }

        // System prompt + transcript, with the hidden note appended to the last user line
        // (Gemma has no mid-conversation system role). extraUser is a line that isn't in the transcript.
        List<ChatMessage> BuildActorMessages(string note, ChatMessage extraUser)
        {
            // Rebuilt every request: the details the character may share depend on current rapport.
            string system = PromptBuilder.BuildActorPrompt(Character, Scenario, Rapport.Band, Memory?.PromptText, told);
            var messages = new List<ChatMessage> { new ChatMessage("system", system) };
            messages.AddRange(transcript);
            if (extraUser != null)
                messages.Add(extraUser);

            int last = messages.Count - 1;
            messages[last] = new ChatMessage(messages[last].role,
                messages[last].content + "\n\n(Private stage direction: follow it, but never talk about this note itself. " + note + ")");
            return messages;
        }

        // transcript ends with the new player line, so the NPC's previous reply is just before it.
        bool LastNpcReplyAskedQuestion()
        {
            for (int i = transcript.Count - 1; i >= 0; i--)
            {
                if (transcript[i].role == "assistant")
                    return i > 0 && transcript[i].content.Contains("?"); // the greeting doesn't count
            }
            return false;
        }

        // Rules in the long system prompt fade; what matters for this very message is repeated here.
        string ActionNote(string playerMessage)
        {
            string note = "";
            List<string> actions = ActionText.Actions(playerMessage);
            if (actions.Any(a => ActionText.IsAbout(a, Character.Name)))
                note += " They wrote down something YOU supposedly did or felt. It did not happen and you have not moved; tell them so in your own way.";
            else if (actions.Count > 0)
                note += " React to what they just did as well as to what they said. Unwelcome touching or an insult must not be brushed over, however gentle the gesture. Words matter most: at most ONE gesture of your own, under 8 words, or none.";
            if (ActionText.HasCensoredWord(playerMessage))
                note += " The word with a star inside is a swear word; you understand it perfectly well.";
            return note;
        }

        // Keeps the character from running in circles: one new story at a time while there are any
        // left, then attention for the player instead of the old ones again.
        string StoryNote(string playerMessage, bool lastTurn)
        {
            string note = "";
            Prompted = null;
            // Nobody starts a new story while being hurt, or at the door.
            bool quiet = lastTurn || Rapport.Hurt || SaysGoodbye.IsMatch(playerMessage);
            // Some characters are cold with everybody; what counts is that it did not get worse.
            bool willing = !quiet && Rapport.Strikes == 0 && (Rapport.Band != RapportModel.Cold || Rapport.Value >= Character.Rapport.Start);

            Disclosure today = willing && PlayerTurns >= todayTurn && todayRequests < MaxTodayRequests ? told.UntoldToday() : null;
            EmotionalCue cue = today != null || quiet || Rapport.Band == RapportModel.Cold
                || PlayerTurns - lastCue < 2 || string.IsNullOrEmpty(analysis.Moods.ShowFeeling) ? null : told.OverdueCue(PlayerTurns);
            InitiativeMove move = today == null && cue == null && willing && PlayerTurns - lastInitiative >= InitiativeEvery ? NextMove() : null;
            if (today != null && !string.IsNullOrEmpty(analysis.Moods.TellToday))
            {
                todayRequests++;
                Prompted = "today";
                note += " " + analysis.Moods.TellToday + " " + today.Text;
            }
            if (move != null && !string.IsNullOrEmpty(analysis.Moods.TakeInitiative))
            {
                usedMoves.Add(move);
                Prompted = "move";
                note += " " + analysis.Moods.TakeInitiative + " " + move.Text;
            }
            if (cue != null)
            {
                Prompted = "cue";
                lastCue = PlayerTurns;
            }
            if (Prompted != null)
                lastInitiative = PlayerTurns;

            if (cue != null)
                note += " " + analysis.Moods.ShowFeeling + " " + cue.Description;

            // One thing at a time: a feeling that is overdue goes before a story.
            // Warm: every turn. Neutral: every other turn, so that someone who never asks the
            // "right" question still hears something real about them.
            bool share = Rapport.Band == RapportModel.Warm || (Rapport.Band == RapportModel.Neutral && PlayerTurns % 2 == 0);
            if (share && !quiet && Prompted == null)
            {
                bool somethingNew = !told.LastReplyToldSomething
                    && PromptBuilder.Untold(Character, Rapport.Band, told).Any(d => d.Level != PromptBuilder.Surface);
                string extra = somethingNew ? analysis.Moods.ShareDetail : analysis.Moods.StayWithThem;
                if (somethingNew)
                    Prompted = "share";
                if (!string.IsNullOrEmpty(extra))
                    note += " " + extra;
            }

            List<string> labels = told.ToldLabels();
            if (labels.Count > 0)
                note += " You have already told them about: " + string.Join("; ", labels) + ". Do not bring any of it up again unless they ask about it.";
            return note;
        }

        static readonly Regex QuotedLine = new Regex(@"^[ \t]*(\*[^*\n]*\*[.,]?[ \t]*)?(""[^""\n]*""[ \t]*)+\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
        const int MaxTodayRequests = 2;
        const int InitiativeEvery = 3;

        static readonly Regex SaysGoodbye = new Regex(@"\b(bye|goodbye|good ?night|see (you|ya)|take care|(got to|gotta|have to|need to) (go|run|leave|head|catch)|nice (talking|meeting)|(was|been) (nice|great|lovely|good) (talking|meeting))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // A move not used yet; one with a question only when the last reply had none.
        InitiativeMove NextMove()
        {
            bool mayAsk = !LastNpcReplyAskedQuestion();
            List<InitiativeMove> moves = Character.Initiative.Where(m => !usedMoves.Contains(m) && (mayAsk || !m.Asks)).ToList();
            return moves.Count == 0 ? null : moves[random.Next(moves.Count)];
        }

        bool LastNpcReplyHadAction()
        {
            for (int i = transcript.Count - 1; i >= 0; i--)
            {
                if (transcript[i].role == "assistant")
                    return ActionText.HasAction(transcript[i].content);
            }
            return false;
        }

        void End(string reason)
        {
            if (IsOver)
                return;
            IsOver = true;
            EndReason = reason;
            EndedAt = DateTime.Now;
            Ended?.Invoke(reason);
        }

        // Small models sometimes prefix their name or wrap the line in quotes.
        string CleanReply(string reply)
        {
            reply = reply.Trim();
            string prefix = Character.Name + ":";
            if (reply.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                reply = reply.Substring(prefix.Length).TrimStart();
            if (reply.Length > 1 && reply[0] == '"' && reply[reply.Length - 1] == '"')
                reply = reply.Substring(1, reply.Length - 2);
            // Or every sentence on its own, sometimes behind an *action*: *nods* "Sure." "Why not?"
            reply = QuotedLine.Replace(reply, m => m.Value.Replace("\"", ""));
            return ActionText.KeepFirstAction(reply);
        }
    }
}
