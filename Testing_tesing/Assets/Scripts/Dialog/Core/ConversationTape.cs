using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // Records a conversation, so that the player can go back to one of their lines and say it differently.
    //
    // A character's state is spread over many small things: rapport, what has been told, whose topic it is, which
    // question came up already. Instead of copying all of that, the tape keeps what came from outside: what the
    // player sent, what the model answered, and the seed of the random numbers. Played into a new conversation it
    // ends up in the same state. Only the lines before the wanted one are played, which takes no time; from there
    // on the new conversation asks the real model.
    public class ConversationTape
    {
        // The conversation that is being recorded.
        public ConversationSession Session { get; }

        readonly CharacterDefinition character;
        readonly ScenarioDefinition scenario;
        readonly GameData data;
        readonly ILlmClient client;
        readonly MemoryRecall memory;
        readonly TechniqueDefinition technique;
        readonly int seed = Guid.NewGuid().GetHashCode();
        readonly List<Sent> sent = new List<Sent>();
        readonly List<Answer> answers = new List<Answer>();

        // One line of the player.
        class Sent
        {
            public int Turn;
            public string Text;
            public VoiceReading Voice;
            // How many answers the model had given before it.
            public int Answers;
        }

        // One answer of the model.
        class Answer
        {
            // What was asked, to notice when a replay goes a different way.
            public int Question;
            public readonly List<KeyValuePair<string, double>> Chances = new List<KeyValuePair<string, double>>();
            public string Text;
            public string Error;
        }

        public ConversationTape(CharacterDefinition character, ScenarioDefinition scenario, GameData data, ILlmClient client, MemoryRecall memory = null, TechniqueDefinition technique = null)
        {
            this.character = character;
            this.scenario = scenario;
            this.data = data;
            this.client = client;
            this.memory = memory;
            this.technique = technique;
            Session = new ConversationSession(character, scenario, data, new Recorder { Tape = this }, memory?.Again(), new Random(seed), technique);
            Session.PlayerLineSent += (text, voice) => sent.Add(new Sent { Turn = Session.PlayerTurns, Text = text, Voice = voice, Answers = answers.Count });
        }

        // A new conversation that stands right before the player's line number "turn" (TurnRecord.Number), or null.
        // It is not recorded and nothing in it changes the original.
        public ConversationSession Rewind(int turn)
        {
            // A line that got no answer was sent again under the same number; the last one counts.
            int target = sent.FindLastIndex(s => s.Turn == turn);
            if (target < 0)
                return null;
            var player = new Player { Tape = this, Until = sent[target].Answers };
            var session = new ConversationSession(character, scenario, data, player, memory?.Again(), new Random(seed), technique);
            for (int i = 0; i < target; i++)
                session.SendPlayerMessage(sent[i].Text, sent[i].Voice);
            if (player.Drifted || player.Next != player.Until || session.PlayerTurns != turn - 1 || !session.CanSend)
            {
                DialogLog.Warning($"[Tape] Going back to line {turn} did not lead to the same conversation.");
                session.Close("rewind_failed");
                return null;
            }
            // What a Bulgarian player read.
            for (int i = 0; i < session.Transcript.Count; i++)
                session.Transcript[i].shown = Session.Transcript[i].shown;
            return session;
        }

        static int Hash(LlmRequest request)
        {
            return string.Join("\n", request.Messages.Select(m => m.role + ": " + m.content)).GetHashCode();
        }

        // Passes everything on to the model and writes down the answers.
        class Recorder : ILlmClient
        {
            public ConversationTape Tape;

            public ILlmCall Chat(LlmRequest request, Action<string> onToken, Action<string> onComplete, Action<string> onError)
            {
                var answer = new Answer { Question = Hash(request) };
                Tape.answers.Add(answer);
                Action<string, double> chance = request.OnTokenChance;
                if (chance != null)
                {
                    request.OnTokenChance = (token, p) =>
                    {
                        answer.Chances.Add(new KeyValuePair<string, double>(token, p));
                        chance(token, p);
                    };
                }
                return Tape.client.Chat(request, onToken,
                    text => { answer.Text = text; onComplete?.Invoke(text); },
                    error => { answer.Error = error; onError?.Invoke(error); });
            }

            public void Warmup(ModelRole role, Action<bool> onDone) => Tape.client.Warmup(role, onDone);
        }

        // Gives the recorded answers at once, and then asks the model.
        class Player : ILlmClient, ILlmCall
        {
            public ConversationTape Tape;
            public int Until;
            public int Next;
            public bool Drifted;

            public ILlmCall Chat(LlmRequest request, Action<string> onToken, Action<string> onComplete, Action<string> onError)
            {
                if (Next >= Until)
                    return Tape.client.Chat(request, onToken, onComplete, onError);
                Answer answer = Tape.answers[Next++];
                Drifted |= answer.Question != Hash(request);
                foreach (KeyValuePair<string, double> token in answer.Chances)
                    request.OnTokenChance?.Invoke(token.Key, token.Value);
                if (answer.Text != null)
                    onComplete?.Invoke(answer.Text);
                else
                    onError?.Invoke(answer.Error ?? "no answer");
                return this;
            }

            public void Warmup(ModelRole role, Action<bool> onDone) => Tape.client.Warmup(role, onDone);

            // A recorded answer has already been given.
            public void Abort() { }
        }
    }
}
