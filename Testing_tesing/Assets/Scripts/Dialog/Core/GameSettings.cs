using System.Collections.Generic;

namespace Dialog
{
    // In-memory form of settings.xml (see Schemas/settings.xsd).
    public class GameSettings
    {
        public string OllamaUrl;
        public string KeepAlive;
        // null = the game only says what is missing and does not offer to install it.
        public SetupSettings Setup;
        // null = every graphics card is treated the same.
        public SmallCardSettings SmallCard;
        // Upper bound for one whole request, including a streamed reply.
        public int TimeoutSeconds = 180;
        public ModelRole Actor;
        public ModelRole Analyzer;
        public ModelRole Evaluator;
        // null = no speech input, the player can only type.
        public MicrophoneSettings Microphone;
        public bool HistoryEnabled = true;
        // false = session files keep scores and labels but not what was said.
        public bool StoreTranscripts = true;
        // Characters remember earlier conversations with the same player (NpcMemory).
        public bool NpcMemory = true;
        // Local text-to-speech for character replies (Kokoro-82M with Windows SAPI5 fallback).
        public bool SpeechEnabled = true;
        public int SpeechVolume = 100;
        public string SpeechEngine = "auto"; // auto | kokoro | sapi
        public string KokoroModel = "kokoro-multi-lang-v1_0";
        public string KokoroUrl;
        public double KokoroDownloadSize = 0.35;
        public double KokoroInstalledSize = 0.45;
        public int SpeechThreads = 2;
        // null = the game can only be played in English.
        public TranslatorSettings Translator;
    }

    // settings.xml <SmallCard>: how the model is loaded when the graphics card has little memory. Ollama runs it
    // with llama.cpp and passes these variables on to it.
    public class SmallCardSettings
    {
        // Cards with less memory than this count as small.
        public int UnderMegabytes;
        // What stays free next to the model. Ollama's own choice is about 2000.
        public int KeepFreeMegabytes;
        // The part of the model that hears (and sees) stays off the card; it is only needed for recordings.
        public bool AudioOnProcessor;
        // The small model that suggests the next words, which makes writing faster, stays off the card too.
        public bool HelperOnProcessor;

        // For an Ollama at this address, "127.0.0.1:12345".
        public Dictionary<string, string> Environment(string address)
        {
            var variables = new Dictionary<string, string>
            {
                ["OLLAMA_HOST"] = address,
                // Otherwise it tidies up when it starts, and deletes what another Ollama is just downloading.
                ["OLLAMA_NOPRUNE"] = "1",
                ["LLAMA_ARG_FIT_TARGET"] = KeepFreeMegabytes.ToString(),
            };
            if (AudioOnProcessor)
                variables["LLAMA_ARG_MMPROJ_OFFLOAD"] = "0";
            if (HelperOnProcessor)
                variables["LLAMA_ARG_N_GPU_LAYERS_DRAFT"] = "0";
            return variables;
        }
    }

    // Google Cloud Translation. Its key is secret and not in here, see GoogleTranslateProtocol.
    public class TranslatorSettings
    {
        public string Url;
        public int TimeoutSeconds;
    }

    public class MicrophoneSettings
    {
        // Writes down recordings and says how they sound; must be a model that accepts audio.
        public ModelRole Role;
        // Show what was measured after every recording.
        public bool ShowDetails;
        // Keep the sound files instead of throwing them away (persistentDataPath/voice/recordings).
        public bool KeepRecordings;
    }

    public class ModelRole
    {
        public string Model;
        public float Temperature;
        public int ContextLength;
        public int MaxTokens;
        // 0 = not sent, the model's default applies.
        public float RepeatPenalty;
    }
}
