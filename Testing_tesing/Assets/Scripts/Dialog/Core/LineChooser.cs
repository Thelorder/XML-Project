using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // Asks the model one question about a line, with a few answers to choose from, and reports how sure
    // it was: a small model also guesses, and its own probabilities tell the guesses from the rest.
    public class LineChooser
    {
        // The name of the field matters: it is the last thing the model reads before it answers. Called "kind",
        // it took "you are such a pathetic loser" for kind; with "answer" it sees the insult.
        const string Answer = "answer", Asks = "asks", Wants = "wants";

        readonly ILlmClient client;
        readonly ModelRole role;
        readonly string name;

        // analyzer: the same model does this, only stricter and with a very short answer.
        public LineChooser(ILlmClient client, ModelRole analyzer, string characterName)
        {
            this.client = client;
            name = characterName;
            // The context length has to stay the same, otherwise Ollama loads the model again.
            role = new ModelRole { Model = analyzer.Model, ContextLength = analyzer.ContextLength, Temperature = 0f, MaxTokens = 140 };
        }

        // onDone(id, how sure 0..1, wants); id = null if it did not answer.
        // wants: what to write down after the choice (see <Wants> in analysis.xml), null = nothing. asks: when there
        // is something to write down. Without this yes or no first, it made up a question for lines that ask nothing.
        public ILlmCall Choose(string question, IReadOnlyList<LineOption> options, string line, Action<string, double, string> onDone,
            string wants = null, string asks = null)
        {
            string prompt = question + "\n" + string.Join("\n", options.Select(o => $"- {o.Id}: {o.Description}"
                + (o.Examples.Count > 0 ? $" (like {string.Join(", ", o.Examples.Select(e => $"\"{e}\""))})" : "")));
            string shape = $"{{\"{Answer}\": \"<one of the ids above>\"";
            var properties = new JObject { [Answer] = new JObject { ["type"] = "string", ["enum"] = new JArray(options.Select(o => o.Id)) } };
            if (!string.IsNullOrEmpty(asks))
            {
                prompt += $"\nThen write down \"{Asks}\": " + asks;
                shape += $", \"{Asks}\": \"yes or no\"";
                properties[Asks] = new JObject { ["type"] = "string", ["enum"] = new JArray("yes", "no") };
            }
            if (!string.IsNullOrEmpty(wants))
            {
                prompt += $"\nThen write down \"{Wants}\": " + wants;
                shape += $", \"{Wants}\": \"...\"";
                properties[Wants] = new JObject { ["type"] = "string" };
            }
            prompt += "\nReply with JSON: " + shape + "}";
            var tokens = new List<KeyValuePair<string, double>>();
            var request = new LlmRequest
            {
                Role = role,
                Schema = new JObject
                {
                    ["type"] = "object",
                    ["properties"] = properties,
                    ["required"] = new JArray(properties.Properties().Select(p => p.Name)),
                },
                OnTokenChance = (token, chance) => tokens.Add(new KeyValuePair<string, double>(token, chance)),
                Messages = new[] { new ChatMessage("system", prompt.Replace("{name}", name)), new ChatMessage("user", line) },
            };
            return client.Chat(request, null, reply =>
            {
                JObject answer = Parse(reply);
                string id = (string)answer?[Answer];
                onDone(id, id == null ? 0 : HowSure(id, tokens), (string)answer?[Asks] == "no" ? null : (string)answer?[Wants]);
            }, error =>
            {
                DialogLog.Warning("[Recognizer] " + error);
                onDone(null, 0, null);
            });
        }

        // The probability of the tokens that spell the answer; 0 if Ollama did not report any.
        static double HowSure(string answer, List<KeyValuePair<string, double>> tokens)
        {
            // The first place after the field's name: what the stranger wants may contain the same word again.
            string written = string.Concat(tokens.Select(t => t.Key));
            int start = written.IndexOf(answer, Math.Max(0, written.IndexOf(Answer, StringComparison.Ordinal) + Answer.Length), StringComparison.Ordinal);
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

        static JObject Parse(string reply)
        {
            try
            {
                return JObject.Parse(reply);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    // Several calls, one after the other, that the caller stops as one.
    public class CallChain : ILlmCall
    {
        public ILlmCall Current;
        public void Abort() => Current?.Abort();
    }

    // One answer the model can choose.
    public class LineOption
    {
        public string Id;
        // Written for the model; {name} = the character.
        public string Description;
        public List<string> Examples = new List<string>();
    }
}
