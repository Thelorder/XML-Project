using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // Translates what is said in a conversation. To try another translator, for example a local model,
    // write another class with this one method; nothing else has to change.
    public interface ITranslator
    {
        // onDone gets one translation per text, in the same order. from, to: "en" or "bg".
        ILlmCall Translate(IReadOnlyList<string> texts, string from, string to, Action<List<string>> onDone, Action<string> onError);
    }

    // Google Cloud Translation, Basic (v2). The key is secret and this project is on GitHub, so it is
    // never in settings.xml: it is read from KeyFile in the game's data folder, which stays on the computer.
    public static class GoogleTranslateProtocol
    {
        public const string KeyFile = "google-translate-key.txt";
        public const string KeyHeader = "X-goog-api-key";

        // Google's limits for one request: 128 texts, and at most 5000 characters are recommended.
        public const int MaxTexts = 128;
        public const int MaxCharacters = 4500;

        public static string BuildRequest(IEnumerable<string> texts, string from, string to)
        {
            return new JObject
            {
                ["q"] = new JArray(texts.Cast<object>().ToArray()),
                ["source"] = from,
                ["target"] = to,
                ["format"] = "text", // the default, html, would turn ' into &#39;
            }.ToString(Formatting.None);
        }

        // null = failed, and error says why. The body of a failed request explains more than its status code.
        public static List<string> ParseReply(string json, int expected, out string error)
        {
            error = null;
            try
            {
                JObject reply = JObject.Parse(json);
                error = (string)reply["error"]?["message"];
                if (error != null)
                    return null;
                List<string> texts = reply["data"]?["translations"]?.Select(t => (string)t["translatedText"]).ToList();
                if (texts != null && texts.Count == expected && texts.All(t => t != null))
                    return texts;
            }
            catch (JsonException)
            {
            }
            error = "unexpected answer from the translator";
            return null;
        }
    }

    public static class TranslatorExtensions
    {
        const int Attempts = 2;

        // One hiccup of the connection should not cost the player a line.
        public static ILlmCall TranslateWithRetry(this ITranslator translator, IReadOnlyList<string> texts, string from, string to,
            Action<List<string>> onDone, Action<string> onError)
        {
            var call = new RetryingCall();
            void Try(int attempt) => call.Current = translator.Translate(texts, from, to, onDone, error =>
            {
                if (call.Aborted)
                    return;
                if (attempt < Attempts)
                    Try(attempt + 1);
                else
                    onError(error);
            });
            Try(1);
            return call;
        }

        class RetryingCall : ILlmCall
        {
            public ILlmCall Current;
            public bool Aborted { get; private set; }

            public void Abort()
            {
                Aborted = true;
                Current?.Abort();
            }
        }

        // One line of a conversation: *actions* and speech are translated apart, so that the stars survive.
        public static ILlmCall TranslateLine(this ITranslator translator, string line, string from, string to, Action<string> onDone, Action<string> onError)
        {
            List<ActionText.Segment> parts = ActionText.Split(line);
            return translator.TranslateWithRetry(parts.Select(p => p.Text.Trim()).ToList(), from, to,
                texts => onDone(string.Join(" ", texts.Select((t, i) => parts[i].IsAction ? "*" + t.Trim().Trim('*').TrimEnd('.') + "*" : t.Trim()))),
                onError);
        }
    }
}
