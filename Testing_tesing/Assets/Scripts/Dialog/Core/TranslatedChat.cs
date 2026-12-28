using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // Stands between a conversation and the screen. Without a translator everything passes straight
    // through. With one, the player writes and reads Bulgarian, while the conversation, the analyzer, the
    // evaluator and the memory only ever see English:
    //
    //   player line -> English -> ConversationSession -> reply -> Bulgarian, sentence by sentence -> screen
    //
    // The events are those of ConversationSession, in the same order, only a little later.
    public class TranslatedChat
    {
        public const string Player = "bg";
        public const string Game = "en";

        public event Action ReplyStarted;
        public event Action<string> Token;
        public event Action<string> ReplyCompleted;
        public event Action<string> ReplyFailed;
        public event Action<TurnAnalysis> TurnAnalyzed;
        public event Action<string> Ended;

        // The player's line or a part of the reply is still being translated.
        public bool IsBusy => sending || steps.Any(s => !s.IsReady);

        readonly ConversationSession session;
        readonly ITranslator translator;
        readonly SpeechTextChunker chunker;
        // Everything the screen will be told, in order. What is not translated yet holds up what comes after it.
        readonly Queue<Step> steps = new Queue<Step>();
        // The sentences of the current reply.
        readonly Dictionary<string, Sentence> sentences = new Dictionary<string, Sentence>();
        readonly List<ILlmCall> calls = new List<ILlmCall>();
        bool sending;
        // "... is thinking" is already on the screen: it starts with the translation of the player's line.
        bool announced;
        bool closed;

        // Which reply is being written; a failed one takes back what was not shown yet.
        int reply;

        class Step
        {
            public Func<bool> Ready;
            public Action Run;
            public int PartOf;
            public bool IsReady => Ready == null || Ready();
        }

        class Sentence
        {
            public string Bulgarian; // null = not there yet
        }

        // translator: null = English.
        public TranslatedChat(ConversationSession session, ITranslator translator)
        {
            this.session = session;
            this.translator = translator;
            chunker = new SpeechTextChunker(session.Character.Name, keepActions: true);
            if (translator != null)
            {
                foreach (ChatMessage m in session.Transcript.Where(m => m.shown == null))
                    m.shown = Lang.T(m.content); // the greeting is a fixed text
            }
            session.NpcReplyStarted += OnReplyStarted;
            session.NpcToken += OnToken;
            session.NpcReplyCompleted += OnReplyCompleted;
            session.ReplyFailed += OnReplyFailed;
            session.TurnAnalyzed += OnTurnAnalyzed;
            session.Ended += OnEnded;
        }

        public void Close()
        {
            closed = true;
            session.NpcReplyStarted -= OnReplyStarted;
            session.NpcToken -= OnToken;
            session.NpcReplyCompleted -= OnReplyCompleted;
            session.ReplyFailed -= OnReplyFailed;
            session.TurnAnalyzed -= OnTurnAnalyzed;
            session.Ended -= OnEnded;
            foreach (ILlmCall call in calls)
                call.Abort();
            calls.Clear();
            steps.Clear();
            sending = false;
        }

        // Like ConversationSession.SendPlayerMessage: false if it cannot be sent now.
        public bool Send(string text, VoiceReading voice = null)
        {
            // They have had enough and are about to say goodbye.
            if (session.Rapport.StruckOut || session.Rapport.Lost)
                return false;
            if (translator == null || LatinBulgarian.IsEnglish(text))
                return !IsBusy && session.SendPlayerMessage(text, voice);
            if (IsBusy || !session.CanSend || string.IsNullOrWhiteSpace(text))
                return false;

            sending = announced = true;
            ReplyStarted?.Invoke();
            Translate(LatinBulgarian.ToCyrillic(text), Player, Game, english =>
            {
                sending = false;
                DialogLog.Info($"[Translator] {text}\n-> {english}");
                if (session.SendPlayerMessage(english, voice))
                    session.Transcript.Last(m => m.role == "user").shown = text.Trim();
                else
                    Fail("the conversation is not ready");
            }, error => Fail(Lang.F($"the translation did not work ({error})")));
            return true;
        }

        void Fail(string error)
        {
            sending = announced = false;
            ReplyFailed?.Invoke(error);
        }

        void OnReplyStarted()
        {
            reply++;
            sentences.Clear();
            chunker.Reset();
            if (announced)
                announced = false;
            else
                Then(() => ReplyStarted?.Invoke());
        }

        void OnToken(string token)
        {
            if (translator == null)
            {
                Token?.Invoke(token);
                return;
            }
            foreach (string part in chunker.Append(token))
            {
                Sentence s = Find(part);
                Then(() => Token?.Invoke(s.Bulgarian + " "), () => s.Bulgarian != null, reply);
            }
        }

        // The finished reply can differ from what was streamed: a second *action*, for example, is cut.
        void OnReplyCompleted(string english)
        {
            if (translator == null)
            {
                ReplyCompleted?.Invoke(english);
                return;
            }
            ChatMessage message = session.Transcript[session.Transcript.Count - 1];
            var whole = new SpeechTextChunker(session.Character.Name, keepActions: true);
            List<string> parts = whole.Append(english);
            string rest = whole.Finish(english);
            if (!string.IsNullOrWhiteSpace(rest))
                parts.Add(rest);
            List<Sentence> all = parts.Select(Find).ToList();
            Then(() =>
            {
                message.shown = string.Join(" ", all.Select(s => s.Bulgarian));
                DialogLog.Info($"[Translator] {english}\n-> {message.shown}");
                ReplyCompleted?.Invoke(message.shown);
            }, () => all.All(s => s.Bulgarian != null));
        }

        void OnReplyFailed(string error)
        {
            Step[] left = steps.Where(s => s.PartOf != reply).ToArray();
            steps.Clear();
            foreach (Step step in left)
                steps.Enqueue(step);
            Then(() => ReplyFailed?.Invoke(error));
        }

        void OnTurnAnalyzed(TurnAnalysis turn) => Then(() => TurnAnalyzed?.Invoke(turn));

        void OnEnded(string reason) => Then(() => Ended?.Invoke(reason));

        Sentence Find(string english)
        {
            english = english.Trim();
            if (sentences.TryGetValue(english, out Sentence known))
                return known;
            var sentence = sentences[english] = new Sentence();
            Translate(english, Game, Player, bulgarian =>
            {
                sentence.Bulgarian = bulgarian;
                Flush();
            }, error =>
            {
                // The character did say it; better in English than not at all.
                DialogLog.Warning("[Translator] A reply stays English: " + error);
                sentence.Bulgarian = english;
                Flush();
            });
            return sentence;
        }

        void Translate(string text, string from, string to, Action<string> onDone, Action<string> onError)
        {
            calls.Add(translator.TranslateLine(text, from, to, t => { if (!closed) onDone(t); }, e => { if (!closed) onError(e); }));
        }

        void Then(Action run, Func<bool> ready = null, int partOf = 0)
        {
            steps.Enqueue(new Step { Run = run, Ready = ready, PartOf = partOf });
            Flush();
        }

        void Flush()
        {
            while (steps.Count > 0 && steps.Peek().IsReady)
                steps.Dequeue().Run();
        }
    }
}
