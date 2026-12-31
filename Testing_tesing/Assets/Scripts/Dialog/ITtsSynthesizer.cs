using System;
using System.Collections.Generic;

namespace Dialog
{
    public sealed class TtsVoiceInfo
    {
        public string Id;
        public string Name;
        public string Description;
        public string Gender;   // "Female", "Male", or ""
        public string Language; // Windows LCID hex (e.g. "409") or BCP-47 (e.g. "en-GB")
        public int SpeakerId = -1; // Neural multi-speaker index (Kokoro); -1 for SAPI
    }

    public sealed class SynthesizedClip
    {
        public int Generation;
        public string Text;
        public float[] Samples;
        public int SampleRate;
        public SapiVisemeEvent[] Visemes;
        public float PauseBeforeSeconds;
        public float PauseAfterSeconds;
    }

    // Shared contract for local speech synthesizers (Kokoro-82M neural TTS and Windows SAPI5).
    public interface ITtsSynthesizer : IDisposable
    {
        string EngineName { get; }
        bool HasVoices { get; }
        bool HasPendingWork { get; }
        bool RuntimeFailed { get; }
        string InitError { get; }

        TtsVoiceInfo ResolveVoice(CharacterDefinition character, ISet<string> usedBaseNames);
        void Enqueue(int generation, TtsVoiceInfo voice, SpeechDelivery delivery, VoiceProfile profile, int volume);
        void CancelPending(int newGeneration);
        bool TryDequeueClip(out SynthesizedClip clip);
    }
}
