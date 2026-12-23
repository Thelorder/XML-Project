using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // Sends a recording to the model that is loaded anyway and gets back the words and the tone of voice.
    // To try another speech model, replace this class: everything after it only needs the two strings.
    public class SpeechListener
    {
        public const int MaxSeconds = 28; // the model hears at most 30

        readonly ILlmClient client;
        readonly ModelRole role;
        readonly VoiceRules rules;

        public SpeechListener(ILlmClient client, ModelRole role, VoiceRules rules)
        {
            this.client = client;
            this.role = role;
            this.rules = rules;
        }

        // onDone(words, tone id)
        public ILlmCall Listen(byte[] wav, Action<string, string> onDone, Action<string> onError)
        {
            var request = new LlmRequest
            {
                Role = role,
                Schema = BuildSchema(),
                Messages = new[] { new ChatMessage("user", BuildPrompt()) { audio = Convert.ToBase64String(wav) } },
            };
            return client.Chat(request, null, reply =>
            {
                string text, tone;
                try
                {
                    JObject json = JObject.Parse(reply);
                    text = Regex.Replace((string)json["text"] ?? "", @"\s+", " ").Trim().Trim('"');
                    tone = (string)json["tone"];
                }
                catch (JsonException e)
                {
                    onError("The recording could not be understood: " + e.Message);
                    return;
                }
                onDone(text, tone);
            }, onError);
        }

        // No example sentences in here: the model "heard" one of them in a recording of plain beeps.
        string BuildPrompt()
        {
            var sb = new StringBuilder();
            sb.AppendLine("This is a recording of one person talking to somebody in a bar.");
            sb.AppendLine("- tone: how the VOICE sounds: pitch, loudness, speed, trembling, sighing, a smile you can hear. Ignore what the words mean: friendly words can be said coldly, and sad words calmly. When nothing stands out, choose the first one.");
            foreach (VoiceTone tone in rules.Tones)
                sb.AppendLine($"  - {tone.Id}: {tone.Description}");
            sb.AppendLine("- text: exactly the words that are spoken, with normal punctuation. Do not answer them, translate them or add anything. Empty if there are no words, only noise, music or silence.");
            return sb.ToString();
        }

        // The tone comes first: once the words are written down, they decide the answer.
        JObject BuildSchema()
        {
            return new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["tone"] = new JObject { ["type"] = "string", ["enum"] = new JArray(rules.Tones.Select(t => (object)t.Id).ToArray()) },
                    ["text"] = new JObject { ["type"] = "string" },
                },
                ["required"] = new JArray("tone", "text"),
            };
        }
    }
}
