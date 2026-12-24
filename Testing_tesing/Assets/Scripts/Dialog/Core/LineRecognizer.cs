using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // Says what the player DOES with a line (apologises, admits something, is unkind, asks, ...), before
    // the character answers it. Word rules only know the wordings somebody thought of: they miss
    // "that was a dumb thing to say, i take it back". The model picks one of the kinds in analysis.xml
    // and nothing else; what the reply is about is still decided by ConversationAgenda.
    //
    // A small model also guesses. Its own probabilities tell the guesses from the rest, so each kind says
    // how sure it has to be. Telling a kind player "that stung" is worse than missing a jab: a kind can
    // also have a <Check>, a second question that has to confirm it. That one is asked about the line alone:
    // after a quarrel, what was said before makes every friendly question look like the next jab.
    public class LineRecognizer
    {
        readonly ILlmClient client;
        readonly ModelRole role;
        readonly List<LineKind> kinds;
        readonly string name;

        // analyzer: the same model does this, only stricter and with a one-word answer.
        public LineRecognizer(ILlmClient client, ModelRole analyzer, List<LineKind> kinds, string characterName)
        {
            this.client = client;
            this.kinds = kinds;
            name = characterName;
            // The context length has to stay the same, otherwise Ollama loads the model again.
            role = new ModelRole { Model = analyzer.Model, ContextLength = analyzer.ContextLength, Temperature = 0f, MaxTokens = 30 };
        }

        // Without kinds in the XML the game goes by its word rules alone.
        public bool Enabled => kinds.Count > 0;

        // The kind the model leaned to for the latest line without being sure enough, or null.
        public LineKind Leaning { get; private set; }

        // onDone(null) if the model did not answer or was not sure enough: the word rules then decide.
        // afterHurt: their line before this one was hurtful, so an apology is what one would expect.
        public ILlmCall Recognize(string before, string playerMessage, Action<LineKind> onDone, bool afterHurt = false)
        {
            string line = $"{name}: \"{before}\"\nStranger: \"{playerMessage}\"";
            var call = new Call();
            Leaning = null;
            void Unsure(LineKind kind)
            {
                Leaning = kind;
                onDone(null);
            }
            call.Current = Choose("You read a conversation between {name} and a stranger. Decide what the stranger is doing with their latest message. "
                + "Choose the ONE kind that {name} would have to answer first.", kinds, line, (id, sure) =>
            {
                LineKind kind = kinds.Find(k => k.Id == id);
                if (kind == null || sure < (afterHurt ? kind.SureAfterHurt : kind.Sure))
                    Unsure(kind);
                else if (kind.Check == null)
                    onDone(kind);
                else
                    call.Current = Choose(kind.Check.Question, kind.Check.Options, $"Stranger to {name}: \"{playerMessage}\"",
                        (answer, sureAgain) =>
                        {
                            if (answer == kind.Check.Confirms && sureAgain >= kind.Check.Sure)
                                onDone(kind);
                            else
                                Unsure(answer == kind.Check.Confirms ? kind : null);
                        });
            });
            return call;
        }

        // The model picks one of the options. onDone(null, 0) if it did not answer.
        ILlmCall Choose(string question, IReadOnlyList<LineOption> options, string line, Action<string, double> onDone)
        {
            string prompt = question + "\n" + string.Join("\n", options.Select(o => $"- {o.Id}: {o.Description}"
                + (o.Examples.Count > 0 ? $" (like {string.Join(", ", o.Examples.Select(e => $"\"{e}\""))})" : "")));
            var tokens = new List<KeyValuePair<string, double>>();
            var request = new LlmRequest
            {
                Role = role,
                Schema = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject { ["kind"] = new JObject { ["type"] = "string", ["enum"] = new JArray(options.Select(o => o.Id)) } },
                    ["required"] = new JArray("kind"),
                },
                OnTokenChance = (token, chance) => tokens.Add(new KeyValuePair<string, double>(token, chance)),
                Messages = new[] { new ChatMessage("system", prompt.Replace("{name}", name)), new ChatMessage("user", line) },
            };
            return client.Chat(request, null, reply =>
            {
                string id = Parse(reply);
                onDone(id, id == null ? 0 : HowSure(id, tokens));
            }, error =>
            {
                DialogLog.Warning("[Recognizer] " + error);
                onDone(null, 0);
            });
        }

        // The probability of the tokens that spell the answer; 0 if Ollama did not report any.
        static double HowSure(string answer, List<KeyValuePair<string, double>> tokens)
        {
            int start = string.Concat(tokens.Select(t => t.Key)).LastIndexOf(answer, StringComparison.Ordinal);
            if (start < 0)
                return 0;
            double sum = 0;
            int position = 0;
            foreach (KeyValuePair<string, double> token in tokens)
            {
                if (position >= start && position < start + answer.Length)
                    sum += token.Value;
                position += token.Key.Length;
            }
            return Math.Exp(sum);
        }

        static string Parse(string reply)
        {
            try
            {
                return (string)JObject.Parse(reply)["kind"];
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // One or two questions, but the caller stops them as one.
        class Call : ILlmCall
        {
            public ILlmCall Current;
            public void Abort() => Current?.Abort();
        }
    }

    // One answer the model can choose.
    public class LineOption
    {
        public string Id;
        // Written for the model; {name} = the character.
        public string Description;
        public List<string> Examples = new List<string>();
    }

    // <Recognition><Kind> in analysis.xml.
    public class LineKind : LineOption
    {
        // The <Thread> of <Agenda> it leads to ("goodbye" = <Goodbye>); null = the word rules decide.
        public string Thread;
        // The game only believes the model from this probability on (0..1).
        public float Sure;
        // The same right after a hurtful line.
        public float SureAfterHurt;
        // null = no second question.
        public LineCheck Check;
    }

    // <Check>: a second question about the same line.
    public class LineCheck
    {
        public string Question;
        // The answer that confirms the kind.
        public string Confirms;
        public float Sure;
        public List<LineOption> Options;
    }
}
