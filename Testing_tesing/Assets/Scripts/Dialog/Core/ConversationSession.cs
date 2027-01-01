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

        // The player's line has been accepted; PlayerTurns counts it already.
        public event Action<string, VoiceReading> PlayerLineSent;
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
        readonly LineRecognizer recognizer;
        // Hidden notes are never stored here; they are added to each actor request only.
        readonly List<ChatMessage> transcript = new List<ChatMessage>();
        readonly List<TurnAnalysis> turns = new List<TurnAnalysis>();
        // Stories already told, questions already asked: left out of the next prompt.
        readonly ToldTracker told;
        ILlmCall actorCall;
        ILlmCall analyzerCall;

        // What the character remembers about the player, or null if they never met.
        public MemoryRecall Memory { get; }
        // What the player is practising, or null. The character does not know about it, but tells things that call
        // for it (Practice, null as well if there is no technique).
        public TechniqueDefinition Technique { get; }
        public PracticeMoments Practice { get; }

        readonly Random random;
        // When the character brings up what happened today, and how often it was asked for.
        readonly int todayTurn;
        int todayRequests;
        // What the next reply is about, and where the conversation stands.
        readonly ConversationAgenda agenda;
        ConversationStates states;
        // Replies in a row without anything of the character's own.
        int bare;
        readonly HashSet<InitiativeMove> usedMoves = new HashSet<InitiativeMove>();
        // What weighed on them in the reply the player is answering now.
        EmotionalCue openedUp;
        // Started telling it, but the player changed the subject: worth another try later, once.
        EmotionalCue skipped;
        int skippedTurn;
        readonly List<CuriosityAsk> offeredAsks = new List<CuriosityAsk>();
        readonly HashSet<EmotionalCue> returnedTo = new HashSet<EmotionalCue>();
        // Worries that came out by themselves, outside the state for it: they lead there once.
        readonly HashSet<EmotionalCue> showed = new HashSet<EmotionalCue>();
        // Tones of voice the character has already reacted to.
        readonly HashSet<string> noticedTones = new HashSet<string>();

        // What the latest reply was meant to be about ("question", "today", ...) and why, for the tests.
        public string Prompted { get; private set; }
        public string PromptedBecause => agenda.Reason;
        // Where the conversation stands ("tell 1/2").
        public string State { get; private set; }
        // The player said goodbye with their latest line. The conversation stays open until they really leave.
        public bool SaidGoodbye { get; private set; }
        // What the player did with their latest line (LineKind.Id); null = not recognised.
        public string Recognised { get; private set; }
        // What they want to know or have with it, as a full question; null = nothing.
        public string Wants { get; private set; }
        // Current vocal/emotional tone chosen by the Actor LLM (from <Voice><Tone> in character XML).
        public string ActiveTone { get; private set; }
        public event Action<string> ToneChanged;
        bool activeToneCaptured;

        // random: passed in to get the same conversation twice (ConversationTape).
        public ConversationSession(CharacterDefinition character, ScenarioDefinition scenario, GameData data, ILlmClient client,
            MemoryRecall memory = null, Random random = null, TechniqueDefinition technique = null)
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
            agenda = new ConversationAgenda(analysis.Agenda.With(character.Agenda), this.random);
            states = new ConversationStates(analysis.States.With(character.States));
            Rapport = new RapportModel(character, analysis, memory?.StartChange ?? 0);
            Technique = technique;
            analyzer = new TurnAnalyzer(client, data.Settings.Analyzer, character, analysis, memory) { Technique = technique };
            recognizer = new LineRecognizer(client, data.Settings.Analyzer, analysis, character.Name);

            string greeting = memory != null ? scenario?.ReturnGreeting(memory.Feeling) : null;
            transcript.Add(new ChatMessage("assistant", greeting ?? scenario?.Greeting ?? character.Greeting));
            told = new ToldTracker(character, memory?.Memory.Told);
            told.ReadReply(transcript[0].content);
            ActiveTone = character.Voice?.DefaultTone()?.Id;
            if (technique != null)
                Practice = new PracticeMoments(technique, character, analysis, told);
        }

        // Returns false if the message can't be sent right now (busy, analysing or over).
        // voice: how it sounded, if it was spoken.
        public bool SendPlayerMessage(string text, VoiceReading voice = null)
        {
            if (!CanSend || string.IsNullOrWhiteSpace(text))
                return false;

            PlayerTurns++;
            string before = LastNpcReply();
            transcript.Add(new ChatMessage("user", text.Trim()) { voice = voice });
            int playerIndex = transcript.Count - 1;
            Recognised = null;
            Wants = null;
            PlayerLineSent?.Invoke(text, voice);
            StartReply();

            // The analyzer reads this line only after the reply, so plain insults are recognised here.
            string spoken = ActionText.Spoken(text);
            bool insulted = ConversationAgenda.Insults(spoken);
            if (insulted || spoken.Length == 0 || !recognizer.Enabled)
                Answer(text, voice, playerIndex, insulted, null);
            else
                actorCall = recognizer.Recognize(before, text.Trim(), kind =>
                {
                    Recognised = kind?.Id;
                    Wants = recognizer.Wants;
                    Answer(text, voice, playerIndex, false, kind?.Thread, recognizer.Leaning?.Thread == ConversationAgenda.Hurts);
                }, JustHurt);
            return true;
        }

        // recognised: the thread that belongs to what the player did, or null.
        // maybeJab: it sounded hurtful, but not surely enough to react to it.
        void Answer(string text, VoiceReading voice, int playerIndex, bool insulted, string recognised, bool maybeJab = false)
        {
            bool lastTurn = TurnsLeft <= 0;
            ConversationStates statesBefore = states.Copy();
            int bareBefore = bare;
            string note = Rapport.MoodNote();
            string nudge = "";
            // "sorry for all the questions", "sorry, that must be hard": manners or sympathy, not an apology.
            bool onlyPolite = recognised == ConversationAgenda.Apology && !Wronged && !JustHurt;
            bool jabBefore = jab;
            jab = insulted || maybeJab || recognised == ConversationAgenda.Hurts;
            if (onlyPolite)
                recognised = null;
            wronged |= insulted || recognised == ConversationAgenda.Hurts;
            if (Memory != null && !insulted)
                note += Memory.NoteFor(text) + (nudge = ConversationAgenda.ComesFirst(recognised) ? "" : Memory.Nudge(PlayerTurns, Rapport.Band));
            VoiceTone tone = voice?.Tone == null ? null : analysis.Voice.Find(voice.Tone);
            note += AgendaNote(text, lastTurn, nudge != "", insulted, recognised, tone, out bool mayAsk);
            if (onlyPolite && !ConversationAgenda.Comforts(ActionText.Spoken(text)))
                note += " They also say sorry, but there is nothing to forgive: two or three words about that are enough.";
            // Small models turn into interviewers that end every reply with a question. Pacing is decided
            // here instead: one more question about an answer is interest, a third in a row is an interview.
            if (!mayAsk || QuestionsInARow() >= MaxQuestionsInARow)
                note += " Do not ask a question in this reply.";
            if (tone == null && Prompted != ConversationAgenda.Move && LastNpcReply() is string last && ConversationAgenda.DescribesThem.IsMatch(last))
                note += " No sentence about what they seem or sound like, or how they see things.";
            note += ActionNote(text);
            if (!string.IsNullOrEmpty(tone?.Hint))
                note += " " + tone.Hint;
            // Same for *actions*: without pacing every single reply gets one. When the player
            // acts, the character may always answer with a gesture.
            if (LastNpcReplyHadAction() && !ActionText.HasAction(text))
                note += " Speech only this time: no * characters in this reply.";
            if (states.Current.Text != null)
                note += " " + states.Current.Text;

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
                    jab = jabBefore;
                    states = statesBefore;
                    bare = bareBefore;
                });
        }

        // Whether there is anything they could be sorry for: something that hurt, not a change of subject.
        bool Wronged => wronged || Rapport.Strikes > 0 || Rapport.StartChange < 0 || turns.Any(t => !t.Failed && t.RapportDelta <= -analysis.Moods.StrongChange);
        bool wronged;
        // Their latest line was hurtful, or may have been. Being sorry for it right away settles that it was.
        bool JustHurt => jab;
        bool jab;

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
                    result.Noticed = jab;
                    told.NoteTriggers(result.Triggers);
                    Practice?.Correct(result, playerIndex > 0 ? transcript[playerIndex - 1].content : "");
                    Rapport.Apply(result);
                    NoteSkipped(result);
                }
                Practice?.Judge(result, Recognised == ConversationAgenda.Leaves || ConversationAgenda.SaysGoodbye.IsMatch(result.PlayerMessage));
                turns.Add(result);
                TurnAnalyzed?.Invoke(result);

                if (!IsOver && Rapport.StruckOut)
                    SayGoodbye(EndBoundaryStrikes);
                else if (!IsOver && Rapport.Lost)
                    SayGoodbye(EndRapportLost);
            });
        }

        // They had started to open up, and the player went on about something else.
        void NoteSkipped(TurnAnalysis result)
        {
            bool passedOver = result.Cue == "missed" || result.Behaviours.Any(b => b.Tag == "changes_subject");
            if (openedUp == null || !passedOver || told.LastFeeling != null || returnedTo.Contains(openedUp))
                return;
            skipped = openedUp;
            skippedTurn = PlayerTurns;
        }

        // Too many strikes or no rapport left: the character ends the conversation in their own words.
        void SayGoodbye(string reason)
        {
            StartReply();
            // There is no new player line, so a placeholder user turn carries the instruction.
            var cue = new ChatMessage("user", "(The other person is waiting for your reply.)");
            RequestActorReply(BuildActorMessages(analysis.Moods.Leave, cue),
                onDone: () => End(reason),
                onFailed: () => End(reason));
        }

        void StartReply()
        {
            IsActorBusy = true;
            activeToneCaptured = false;
            NpcReplyStarted?.Invoke();
        }

        void SetActiveTone(string toneId)
        {
            if (string.IsNullOrEmpty(toneId))
                return;
            activeToneCaptured = true;
            ActiveTone = toneId;
            ToneChanged?.Invoke(toneId);
        }

        static readonly Regex LeadingToneTag = new Regex(
            @"^\s*\[([a-zA-Z0-9_\- ]{1,24})\]\s*",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // Extracts and removes a leading [tone_id] tag if it matches one of the character's XML <Tone> ids.
        public static string StripLeadingToneTag(string text, VoiceProfile voice, out string toneId)
        {
            toneId = null;
            if (string.IsNullOrEmpty(text) || voice?.Tones == null || voice.Tones.Count == 0)
                return text;

            Match m = LeadingToneTag.Match(text);
            if (!m.Success)
                return text;

            string candidate = m.Groups[1].Value.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            SpeechTone match = voice.FindTone(candidate);
            if (match == null)
                return text;

            toneId = match.Id;
            return text.Substring(m.Length);
        }

        void RequestActorReply(List<ChatMessage> messages, Action onDone, Action onFailed)
        {
            bool hasTones = Character.Voice?.Tones != null && Character.Voice.Tones.Count > 0;
            bool headerResolved = !hasTones;
            var headerBuffer = new System.Text.StringBuilder();

            actorCall = client.Chat(new LlmRequest { Role = actor, Messages = messages },
                token =>
                {
                    if (headerResolved)
                    {
                        NpcToken?.Invoke(token);
                        return;
                    }
                    if (string.IsNullOrEmpty(token))
                        return;

                    headerBuffer.Append(token);
                    string buffered = headerBuffer.ToString();
                    string trimmedStart = buffered.TrimStart();
                    if (trimmedStart.Length == 0)
                        return;

                    if (trimmedStart[0] != '[')
                    {
                        headerResolved = true;
                        headerBuffer.Clear();
                        NpcToken?.Invoke(buffered);
                        return;
                    }

                    int closeBracket = buffered.IndexOf(']');
                    if (closeBracket >= 0)
                    {
                        string stripped = StripLeadingToneTag(buffered, Character.Voice, out string toneId);
                        headerResolved = true;
                        headerBuffer.Clear();
                        if (toneId != null)
                        {
                            SetActiveTone(toneId);
                            if (stripped.Length > 0)
                                NpcToken?.Invoke(stripped);
                        }
                        else
                        {
                            NpcToken?.Invoke(buffered);
                        }
                        return;
                    }

                    if (buffered.Length >= 32 || buffered.IndexOf('\n') >= 0)
                    {
                        headerResolved = true;
                        headerBuffer.Clear();
                        NpcToken?.Invoke(buffered);
                    }
                },
                reply =>
                {
                    actorCall = null;
                    IsActorBusy = false;
                    // Flush any leftover buffered text that never closed its bracket (only if it wasn't a valid tone tag).
                    if (!headerResolved && headerBuffer.Length > 0)
                    {
                        string remainder = headerBuffer.ToString();
                        headerBuffer.Clear();
                        headerResolved = true;
                        NpcToken?.Invoke(remainder);
                    }
                    reply = StripLeadingToneTag(reply, Character.Voice, out string toneId);
                    reply = CleanReply(reply);
                    // Handle rare case where the model puts its name before the tag: "Maya: [curious] ..."
                    string afterPrefix = StripLeadingToneTag(reply, Character.Voice, out string lateToneId);
                    if (lateToneId != null)
                    {
                        reply = afterPrefix;
                        if (toneId == null)
                            toneId = lateToneId;
                    }
                    if (toneId != null && !activeToneCaptured)
                        SetActiveTone(toneId);

                    transcript.Add(new ChatMessage("assistant", reply));
                    told.ReadReply(reply);
                    Practice?.ReadReply(reply, PlayerTurns, told.LastFeeling);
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
                    return i > 0 && ConversationAgenda.WantsAnAnswer(transcript[i].content); // the greeting doesn't count
            }
            return false;
        }

        const int MaxQuestionsInARow = 2;

        // How many of their latest replies asked something, one after the other; the greeting doesn't count.
        int QuestionsInARow()
        {
            return transcript.Skip(1).Where(m => m.role == "assistant").Reverse().TakeWhile(m => ConversationAgenda.WantsAnAnswer(m.content)).Count();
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

        // Moves the conversation to its next state and picks the one thing this reply is about (ConversationAgenda).
        // remembers: the reply already has its topic, something from the last conversation.
        // recognised: the thread that belongs to what the player did, or null.
        string AgendaNote(string playerMessage, bool lastTurn, bool remembers, bool insulted, string recognised, VoiceTone tone, out bool mayAsk)
        {
            mayAsk = false;
            string lastAbout = Prompted;
            Prompted = null;
            Practice?.Ask(null);
            openedUp = told.LastFeeling;
            if (skipped != null && openedUp == skipped)
                skipped = null; // it came up again by itself
            string spoken = ActionText.Spoken(playerMessage);
            string question = Wants ?? LineRecognizer.InTheirWords(spoken);
            bool leaves = recognised == ConversationAgenda.Leaves || ConversationAgenda.SaysGoodbye.IsMatch(playerMessage);
            SaidGoodbye = leaves;
            bool crowded = ConversationAgenda.CountOf(question) > 1;

            // ---------- what the character has left to tell ----------
            // Some characters are cold with everybody; what counts is that it did not get worse.
            bool willing = !lastTurn && Rapport.Strikes == 0 && (Rapport.Band != RapportModel.Cold || Rapport.Value >= Character.Rapport.Start);
            bool asksTheirDay = ConversationAgenda.AsksAboutTheirDay(spoken), asksForStory = ConversationAgenda.AsksForStory(spoken);
            IReadOnlyList<string> levels = PromptBuilder.UnlockedLevels(Rapport.Band);
            // While the player practises, what the character tells about themselves is chosen for that, and a row of
            // ordinary questions must not keep the next moment away.
            bool practising = Practice != null && Practice.HasMore(levels);
            bool overdue = Practice != null && !Practice.IsOpen && PlayerTurns > Practice.DueFrom;
            // Whoever goes past every moment slowly loses them, and is the one who needs the next one.
            bool patient = willing || !lastTurn && Rapport.Strikes == 0 && Rapport.Value >= Character.Rapport.Start - PracticeSlack;
            PracticeMoment moment = patient ? Practice?.Next(PlayerTurns, levels, asksTheirDay || asksForStory) : null;
            // "How was your day?" is the best moment for what happened today, however early.
            Disclosure today = willing && !practising && todayRequests < MaxTodayRequests && (asksTheirDay || asksForStory || PlayerTurns >= todayTurn) ? told.UntoldToday() : null;
            // With somebody they like, a worry comes out sooner.
            EmotionalCue cue = !lastTurn && Rapport.Band != RapportModel.Cold
                ? told.OverdueCue(PlayerTurns + (Rapport.Band == RapportModel.Warm ? SoonerWhenWarm : 0)) : null;
            bool story = !lastTurn && !practising && Rapport.Band != RapportModel.Cold
                && PromptBuilder.Untold(Character, Rapport.Band, told).Any(d => d.Level != PromptBuilder.Surface && !d.IsToday);

            // ---------- the state machine ----------
            var facts = new HashSet<string>();
            void Fact(string fact, bool isTrue)
            {
                if (isTrue)
                    facts.Add(fact);
            }
            Fact(ConversationStates.Last, lastTurn);
            Fact(ConversationStates.Hurt, insulted || Rapport.Hurt || recognised == ConversationAgenda.Hurts);
            Fact(ConversationStates.Leaves, leaves);
            Fact(ConversationStates.AsksWorry, ConversationAgenda.AsksWhatIsWrong(spoken));
            bool asksNews = asksTheirDay && (today != null || moment != null) || asksForStory && (story || today != null || moment != null);
            Fact(ConversationStates.AsksNews, asksNews);
            Fact(ConversationStates.Shares, ConversationAgenda.WordCount(spoken) >= ConversationAgenda.ShareWords && !ConversationAgenda.Asks(spoken));
            Fact(ConversationStates.Calm, !crowded);
            Fact(ConversationStates.Showed, told.LastFeeling != null && !OpensUp && told.Truth(told.LastFeeling).Any() && !told.Truth(told.LastFeeling).Any(told.IsTold)
                && showed.Add(told.LastFeeling));
            Fact(ConversationStates.Worry, cue != null || skipped != null && willing && PlayerTurns - skippedTurn >= ReturnAfter);
            Fact(ConversationStates.Moment, moment != null);
            Fact(ConversationStates.News, moment != null || today != null || story);
            Fact(ConversationStates.PassedOver, skipped != null && skippedTurn == PlayerTurns - 1);
            states.Step(facts);
            State = states.ToString();

            // ---------- what comes before anything else ----------
            if (insulted)
            {
                Prompted = "insult";
                return " " + agenda.Insult;
            }
            // An apology, an admission or an unkind remark gets its answer, whatever else is going on.
            if (ConversationAgenda.ComesFirst(recognised) && agenda.Thread(recognised) is AgendaItem first)
            {
                Prompted = first.Id;
                mayAsk = first.Asks;
                // "mostly people who cant sing, no?" does not want an answer.
                return " " + first.Text + (leaves ? " They are leaving as well, so say goodbye."
                    : recognised != ConversationAgenda.Hurts && question != null ? $" Then answer what they asked, in a few words: \"{question}\"" : "");
            }
            // Being hurt, or a goodbye, is all there is to talk about; the state waits until that is over.
            if (remembers || Rapport.Hurt)
                return "";
            if (leaves)
                return " " + agenda.Goodbye + (question != null ? $" But answer this first, in a few words: \"{question}\"" : "");
            if (tone != null && tone.Leads && noticedTones.Add(tone.Id))
            {
                Prompted = "voice";
                mayAsk = true;
                return " " + analysis.Voice.FirstTime;
            }

            // ---------- the one thing this reply is about ----------
            // Told to show what weighs on them, the model sometimes tells a funny story instead; then a laugh
            // is about that story. After a straight question it did tell, also in words the signs do not know.
            bool confided = told.LastFeeling != null || lastAbout == ConversationAgenda.Care || lastAbout == ConversationAgenda.AsksOn && !overdue;
            // Before it is out, and once all is told, only somebody who comes back to it hears more about it.
            if (!OpensUp || states.Told == 0)
                confided &= recognised == ConversationAgenda.Confided || ConversationAgenda.Comforts(spoken) || told.FeelingNamed(spoken) != null;
            string thread = ConversationAgenda.ThreadOf(playerMessage, LastNpcReplyAskedQuestion(), confided, recognised, Wants != null);
            // "are you thinking about leaving?" is about what weighs on them, even if they never said so.
            if ((thread == ConversationAgenda.Question || thread == ConversationAgenda.AnswerAndQuestion) && told.FeelingNamed(spoken) != null)
                thread = ConversationAgenda.AsksOn;
            // They had just told something of their own, and whoever has an ear for it has to notice that it arrived.
            // An offer is a question as well, but "no, I'm fine" is not all there is to say to it.
            bool afterMoment = Practice != null && Practice.IsOpen && Practice.Told != null;
            if (afterMoment && (ConversationAgenda.Offers(spoken) || thread == ConversationAgenda.Statement || thread == ConversationAgenda.Shares
                || thread == ConversationAgenda.Answer || thread == ConversationAgenda.Confided || thread == ConversationAgenda.Praise))
                thread = ConversationAgenda.Heard;
            // They picked one of several questions; if the signs did not recognise which, the first is used up.
            if (offeredAsks.Count > 0 && !offeredAsks.Any(told.IsAsked))
                told.NoteAsked(offeredAsks[0]);
            offeredAsks.Clear();

            // They asked something: that is answered first, whatever comes after it.
            bool asksUs = thread == ConversationAgenda.Question || thread == ConversationAgenda.AnswerAndQuestion || thread == ConversationAgenda.AsksOn;
            StateBeat beat = states.Beat;
            bool opensUp = OpensUp && beat != null && beat.Offers.Count == 0;
            // The worry did not show in the last reply, although it should have: then there is nothing yet to go on with.
            if (opensUp && states.Told == 1 && !confided && thread != ConversationAgenda.Care && cue != null)
            {
                states.GiveUp();
                State = states.ToString();
                beat = null;
                opensUp = false;
            }
            // A state with beats offers nothing between them.
            List<string> offers = beat != null ? beat.Offers : states.Current.Offers;
            Dictionary<string, int> own = OwnThings(offers, today, moment, cue, story, willing, asksNews, out InitiativeMove move, out List<CuriosityAsk> asks);
            // How was your day, a beer, and is that the singer? Three short answers are enough for one reply, but not
            // twice in a row: then the character has become a vending machine.
            bool full = crowded && !asksNews || agenda.IsFull(thread, ConversationAgenda.WordCount(spoken)) && !overdue;
            if (bare >= (crowded || beat != null ? MaxBareAnswers : MaxBareReplies))
                full = false;
            AgendaItem chosen = agenda.Choose(thread, PlayerTurns, own, full, beat != null);
            if (chosen == null)
                return "";
            bool tellsBeat = beat != null && (agenda.IsOwn(chosen) || !opensUp && !chosen.Holds && !full && beat.Offers.Count == 0
                || opensUp && (chosen.Id == ConversationAgenda.Care || chosen.Id == ConversationAgenda.AsksOn || chosen.Id == ConversationAgenda.Confided)
                || afterMoment && chosen.Id == ConversationAgenda.Heard);
            if (tellsBeat)
                states.Tell();
            else if (beat != null)
                states.Wait();
            // A story goes on: its own text instead of what the player's line would call for.
            if (tellsBeat && beat.Text != null && !opensUp && !agenda.IsOwn(chosen) && chosen.Id != ConversationAgenda.Heard)
                chosen = new AgendaItem { Id = ConversationAgenda.Beat, Asks = beat.Asks, Text = beat.Text };
            bare = agenda.IsOwn(chosen) || tellsBeat ? 0 : bare + 1;
            Prompted = chosen.Id;
            mayAsk = chosen.Asks;
            bool bringsUp = agenda.IsOwn(chosen) || chosen.Id == ConversationAgenda.Beat;
            string note = " " + (bringsUp ? agenda.Before(asksUs ? question : null) + " " : "") + chosen.Text;
            // Quoted, or the answer drifts to the topic in general ("since when?" - "It just feels wrong"),
            // to the text of this note, or to something nobody said. Ordinary talk needs no quote: the line is
            // right above the note, and the more the note said about it, the less the reply had to do with it.
            // "that's so sweet of you. what kind of soup is it?": with an answer about the soup alone, the first half
            // went unheard.
            if (afterMoment && asksUs && !bringsUp && question != null && ConversationAgenda.WordCount(spoken) >= ConversationAgenda.WordCount(question) + MinKindWords)
                note += $" But you had just told them: \"{Practice.Told}\" If they first say something about that which is kind or shows that they understood you, let them notice in a few words that it does you good, and only then answer.";
            string quoted = bringsUp && asksUs && question != null ? ""
                : asksUs && question != null ? $" They want to know: \"{question}\" Your reply has to contain the answer to {(ConversationAgenda.CountOf(question) > 1 ? "each of these, a few words are enough" : "that")}."
                : chosen.Id == ConversationAgenda.Heard ? $" You had told them: \"{Practice.Told}\" Their answer: \"{ConversationAgenda.Ending(spoken)}\""
                : spoken.Length > 0 && (bringsUp || asksUs || chosen.Id == ConversationAgenda.Confided) ? $" What they really said: \"{ConversationAgenda.Ending(spoken)}\" React to that first, without repeating their words." : "";
            switch (chosen.Id)
            {
                case ConversationAgenda.Today:
                    todayRequests++;
                    note += " " + today.Text;
                    break;
                case ConversationAgenda.Feeling:
                    told.NoteCueRequest(cue);
                    note += cue.Says.Count > 0 ? $" \"{cue.Says[random.Next(cue.Says.Count)]}\"" : " " + InFirstPerson(cue.Description);
                    break;
                case ConversationAgenda.Moment:
                    Practice.Ask(moment);
                    note += $" \"{moment.Text}\" {Technique.Opening}";
                    break;
                case ConversationAgenda.Move:
                    usedMoves.Add(move);
                    mayAsk = move.Asks;
                    note += " " + move.Text;
                    break;
                case ConversationAgenda.Ask:
                    offeredAsks.AddRange(asks);
                    mayAsk = true;
                    note += " " + string.Join(" ", asks.Select(a => a.Text));
                    break;
                case ConversationAgenda.Return:
                    note += " " + (told.Truth(skipped).Find(d => !told.IsTold(d) && IsOpen(d))?.Text ?? skipped.Description);
                    returnedTo.Add(skipped);
                    skipped = null;
                    break;
                case ConversationAgenda.Confided:
                    note += OneStepDeeper();
                    break;
                case ConversationAgenda.Care:
                    note += TruthFor(playerMessage, true);
                    break;
                case ConversationAgenda.AsksOn:
                    note += TruthFor(playerMessage, false);
                    break;
            }
            if (opensUp && tellsBeat && beat.Text != null)
                note += " " + beat.Text;

            note += quoted;
            List<string> labels = told.ToldLabels(spoken);
            if (labels.Count > 0 && (bringsUp || chosen.Id == ConversationAgenda.Question || chosen.Id == ConversationAgenda.AnswerAndQuestion))
                note += " You have already told them about: " + string.Join("; ", labels) + ". Do not bring any of it up again unless they ask about it.";
            return note;
        }

        // What the character could bring up in this state, with the number of turns each has been waiting.
        Dictionary<string, int> OwnThings(List<string> offers, Disclosure today, PracticeMoment moment, EmotionalCue cue, bool story,
            bool willing, bool asksNews, out InitiativeMove move, out List<CuriosityAsk> asks)
        {
            var own = new Dictionary<string, int>();
            int waited = agenda.TurnsOnThread(PlayerTurns);
            // One question about them at a time.
            bool mayAskBack = !LastNpcReplyAskedQuestion();
            move = willing && offers.Contains(ConversationAgenda.Move) ? NextMove(mayAskBack) : null;
            asks = willing && mayAskBack && offers.Contains(ConversationAgenda.Ask) ? NextAsks() : new List<CuriosityAsk>();
            if (moment != null)
                own[ConversationAgenda.Moment] = asksNews ? AskedForIt : PlayerTurns - Practice.DueFrom;
            if (today != null)
                own[ConversationAgenda.Today] = asksNews ? AskedForIt : PlayerTurns - todayTurn;
            if (cue != null)
                own[ConversationAgenda.Feeling] = Math.Max(0, PlayerTurns - cue.ByTurn);
            if (skipped != null && willing)
                own[ConversationAgenda.Return] = PlayerTurns - skippedTurn;
            if (story)
                own[ConversationAgenda.Story] = waited;
            if (move != null)
                own[ConversationAgenda.Move] = waited;
            if (asks.Count > 0)
                own[ConversationAgenda.Ask] = waited;
            foreach (string id in own.Keys.Where(id => !offers.Contains(id)).ToList())
                own.Remove(id);
            return own;
        }

        // "Your parents do not support your music" -> "My parents do not support my music". The model sometimes says
        // the sentence just as it stands in the note.
        static string InFirstPerson(string text)
        {
            foreach (KeyValuePair<string, string> word in new Dictionary<string, string>
                { ["you are"] = "I am", ["you were"] = "I was", ["yourself"] = "myself", ["yours"] = "mine", ["your"] = "my", ["you"] = "I" })
                text = Regex.Replace(text, @"\b" + word.Key + @"\b", m => char.IsUpper(m.Value[0]) ? char.ToUpperInvariant(word.Value[0]) + word.Value.Substring(1) : word.Value,
                    RegexOptions.IgnoreCase);
            return text;
        }

        // Whether the character is telling what weighs on them.
        bool OpensUp => states.Current.Beats.Any(b => b.Offers.Contains(ConversationAgenda.Feeling));

        // What is behind the feeling they ask about: the next detail they do not know yet. The first
        // one comes out as soon as the two are on speaking terms, the deeper ones as rapport allows and only
        // if they ask how the character is: "since when?" wants a date, not the next secret. The first time
        // the feeling itself comes along, because the prompt does not mention it (see PromptBuilder).
        string TruthFor(string playerMessage, bool deeper)
        {
            EmotionalCue cue = told.FeelingAskedAbout(playerMessage);
            if (cue == null)
                return "";
            List<Disclosure> truth = told.Truth(cue);
            if (Rapport.Band == RapportModel.Cold || truth.Count == 0)
                return " " + cue.Description;
            Disclosure next = truth.Find(d => !told.IsTold(d));
            if (next != null && (next == truth[0] || deeper && IsOpen(next)))
                return " " + (next == truth[0] ? cue.Description + " " : "") + next.Text;
            return " They already know this: " + truth.FindLast(told.IsTold)?.Text + " " + (deeper ? "Add how it feels, or one small thing you have not said yet." : "If they ask when, who or how, make up the concrete answer.");
        }

        // Someone who listens kindly gets the next part without having to ask for it: hint, truth, what is behind it.
        string OneStepDeeper()
        {
            EmotionalCue cue = told.LastFeeling;
            Disclosure next = cue == null || Rapport.Value < Character.Rapport.Start ? null : told.Truth(cue).Find(d => !told.IsTold(d));
            return next == null || !IsOpen(next) ? ""
                : " If they were kind about it, trust them with a little more, plainly: " + next.Text;
        }

        bool IsOpen(Disclosure d) => PromptBuilder.UnlockedLevels(Rapport.Band).Contains(d.Level);

        static readonly Regex QuotedLine = new Regex(@"^[ \t]*(\*[^*\n]*\*[.,]?[ \t]*)?(""[^""\n]*""[ \t]*)+\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
        // Words next to the question that can be a reaction to what the character told.
        const int MinKindWords = 4;
        // How far the rapport may sink below its start before a cold character keeps their moments to themselves.
        const int PracticeSlack = 18;
        const int MaxTodayRequests = 2;
        // So many turns before its time a worry comes out if they like the player, and after so many turns they come
        // back to one that was passed over.
        const int SoonerWhenWarm = 3, ReturnAfter = 3;
        // Counts like so many turns of waiting: the player asked how their day was, or for a story.
        const int AskedForIt = 10;
        // So many replies in a row without anything of the character's own: after several questions at once or while
        // they have something to tell, and otherwise after longer lines. Some players only write long lines.
        const int MaxBareAnswers = 1, MaxBareReplies = 2;

        // A move not used yet.
        InitiativeMove NextMove(bool mayAsk)
        {
            List<InitiativeMove> moves = Character.Initiative.Where(m => !usedMoves.Contains(m) && (mayAsk || !m.Asks)).ToList();
            return moves.Count == 0 ? null : moves[random.Next(moves.Count)];
        }

        // What they want to know about the player and have not asked, a few to choose from so that it can fit
        // the topic.
        List<CuriosityAsk> NextAsks()
        {
            IReadOnlyList<string> levels = PromptBuilder.UnlockedLevels(Rapport.Band);
            return Character.Curiosity.Where(a => levels.Contains(a.Level) && !told.IsAsked(a) && (a.UntilTurn == 0 || PlayerTurns <= a.UntilTurn)).Take(3).ToList();
        }

        bool LastNpcReplyHadAction() => ActionText.HasAction(LastNpcReply() ?? "");

        string LastNpcReply() => transcript.LastOrDefault(m => m.role == "assistant")?.content;

        void End(string reason)
        {
            if (IsOver)
                return;
            IsOver = true;
            EndReason = reason;
            EndedAt = DateTime.Now;
            Ended?.Invoke(reason);
        }

        // "Man, that stings.</blockquote>": now and then a piece of a web page slips out.
        static readonly Regex StrayTag = new Regex(@"</?[a-z][a-z0-9]*\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "Your name's [Customer Name], right?": what the model does not know it leaves open, like in a form letter.
        static readonly Regex Placeholder = new Regex(@"\[[^\]\n]{1,40}\]", RegexOptions.Compiled);
        // "Good to see you, [Name]!" is fine without the name; any other sentence with a gap goes.
        static readonly Regex CalledByIt = new Regex(@",\s*\[[^\]\n]{1,40}\](?=\s*[.!?,…]|\s*$)", RegexOptions.Compiled);
        static readonly Regex WithPlaceholder = new Regex(@"[^.!?…\n]*\[[^\]\n]{1,40}\][^.!?…\n]*[.!?…]*\s*", RegexOptions.Compiled);

        static string WithoutGaps(string reply)
        {
            if (!Placeholder.IsMatch(reply))
                return reply;
            string rest = WithPlaceholder.Replace(CalledByIt.Replace(reply, ""), "").Trim();
            return ActionText.Spoken(rest).Length > 0 ? rest : Placeholder.Replace(reply, "friend");
        }

        // Small models sometimes prefix their name or wrap the line in quotes.
        string CleanReply(string reply)
        {
            reply = WithoutGaps(StrayTag.Replace(reply, "")).Trim();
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
