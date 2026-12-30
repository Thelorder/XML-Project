using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    public class ChatMessage
    {
        public string role; // system | user | assistant
        public string content;
        // Player lines that were spoken: how they sounded (null = typed).
        public VoiceReading voice;
        // A recording for the model to listen to (WAV, base64).
        public string audio;
        // What the player saw or wrote when that was not English (null = the same as content).
        public string shown;

        public ChatMessage(string role, string content)
        {
            this.role = role;
            this.content = content;
        }
    }

    public class LlmRequest
    {
        public ModelRole Role;
        public IReadOnlyList<ChatMessage> Messages;
        // JSON schema the reply must follow (Ollama "format"); null = free text.
        public JObject Schema;
        // Called for every token with the logarithm of its probability: how sure the model was. null = not asked for.
        public Action<string, double> OnTokenChance;
    }

    public interface ILlmCall
    {
        void Abort();
    }

    // Transport to a chat model. The Unity game uses UnityWebRequest, the console
    // harness uses HttpClient; everything above this interface is shared.
    // Callbacks must arrive on the caller's thread in Unity (main thread).
    public interface ILlmClient
    {
        ILlmCall Chat(LlmRequest request, Action<string> onToken, Action<string> onComplete, Action<string> onError);
        void Warmup(ModelRole role, Action<bool> onDone);
    }

    // Shared (de)serialisation of Ollama's /api/chat so both transports send identical requests.
    public static class OllamaProtocol
    {
        public const string ChatPath = "/api/chat";
        public const string GeneratePath = "/api/generate";

        // No prompt and no time to stay: Ollama unloads the model.
        public static string BuildUnloadRequest(string model)
        {
            return new JObject { ["model"] = model, ["keep_alive"] = 0 }.ToString(Newtonsoft.Json.Formatting.None);
        }

        public static string BuildChatRequest(LlmRequest request, string keepAlive, bool stream)
        {
            var messages = new JArray();
            if (request.Messages != null)
            {
                foreach (ChatMessage m in request.Messages)
                {
                    var message = new JObject { ["role"] = m.role, ["content"] = m.content };
                    // Ollama has one list for pictures and sound.
                    if (m.audio != null)
                        message["images"] = new JArray(m.audio);
                    messages.Add(message);
                }
            }

            var body = new JObject
            {
                ["model"] = request.Role.Model,
                ["messages"] = messages,
                ["stream"] = stream,
                ["think"] = false,
                ["keep_alive"] = keepAlive,
                // num_ctx must be identical for every call, otherwise Ollama reloads the model.
                ["options"] = new JObject
                {
                    ["temperature"] = request.Role.Temperature,
                    ["num_ctx"] = request.Role.ContextLength,
                    ["num_predict"] = request.Role.MaxTokens,
                },
            };
            if (request.Role.RepeatPenalty > 0f)
                body["options"]["repeat_penalty"] = request.Role.RepeatPenalty;
            if (request.Schema != null)
                body["format"] = request.Schema;
            if (request.OnTokenChance != null)
                body["logprobs"] = true;
            return body.ToString(Newtonsoft.Json.Formatting.None);
        }

        // Older versions of Ollama leave the probabilities out; then nothing is reported.
        public static void ReadTokenChances(string line, LlmRequest request)
        {
            if (request.OnTokenChance == null)
                return;
            try
            {
                foreach (JToken token in JObject.Parse(line)["logprobs"] as JArray ?? new JArray())
                    request.OnTokenChance((string)token["token"] ?? "", (double?)token["logprob"] ?? double.NegativeInfinity);
            }
            catch (Newtonsoft.Json.JsonException)
            {
            }
        }

        // One line of the streamed reply. Returns false if the line is not valid JSON.
        public static bool TryParseChunk(string line, out string content, out bool done, out string error)
        {
            content = null;
            done = false;
            error = null;
            try
            {
                JObject chunk = JObject.Parse(line);
                error = (string)chunk["error"];
                content = (string)chunk["message"]?["content"];
                done = (bool?)chunk["done"] ?? false;
                return true;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return false;
            }
        }
    }

    // Core code has no UnityEngine, so logging goes through here; DialogManager and the
    // harness plug in Debug.Log / Console.
    public static class DialogLog
    {
        public static Action<string> Info = _ => { };
        public static Action<string> Warning = _ => { };
    }
}
