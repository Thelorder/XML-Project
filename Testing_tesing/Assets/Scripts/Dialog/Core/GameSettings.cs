namespace Dialog
{
    // In-memory form of settings.xml (see Schemas/settings.xsd).
    public class GameSettings
    {
        public string OllamaUrl;
        public string KeepAlive;
        // null = the game only says what is missing and does not offer to install it.
        public SetupSettings Setup;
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
