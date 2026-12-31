using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SherpaOnnx;
using UnityEngine;

namespace Dialog
{
    // Offline neural text-to-speech powered by Kokoro-82M via sherpa-onnx (ONNX Runtime on CPU).
    // Loads the model asynchronously on a dedicated worker thread so Unity's main thread never stalls,
    // and streams 24 kHz mono PCM float[] clips into DialogSpeech with generation-based cancellation.
    public sealed class KokoroSynthesizer : ITtsSynthesizer
    {
        public string EngineName => "Kokoro-82M";
        public bool HasVoices => hasModelFiles && !runtimeFailed;
        public bool HasPendingWork => !jobQueue.IsEmpty || !readyClips.IsEmpty;
        public bool RuntimeFailed => runtimeFailed;
        public string InitError => initError;

        readonly string modelDir;
        readonly int threads;
        readonly bool hasModelFiles;
        readonly KokoroVoiceBlender blender;

        readonly ConcurrentQueue<SynthJob> jobQueue = new ConcurrentQueue<SynthJob>();
        readonly ConcurrentQueue<SynthesizedClip> readyClips = new ConcurrentQueue<SynthesizedClip>();
        readonly AutoResetEvent jobSignal = new AutoResetEvent(false);

        Thread worker;
        volatile bool stopping;
        volatile bool runtimeFailed;
        volatile int activeGeneration;
        volatile string initError;

        struct SynthJob
        {
            public int Generation;
            public int SpeakerId;
            public string Text;
            public float Speed;
            public float PitchSemitones;
            public float WarmthDb;
            public float PresenceDb;
            public float VolumeGain;
            public float PauseBeforeSeconds;
            public float PauseAfterSeconds;
        }

        public KokoroSynthesizer(string modelDirectory, int numThreads = 2, IEnumerable<CharacterDefinition> characters = null, string cacheDir = null)
        {
            modelDir = modelDirectory;
            threads = Math.Max(1, Math.Min(16, numThreads));

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if (string.IsNullOrEmpty(modelDir) || !KokoroCatalog.IsModelInstalled(modelDir))
            {
                initError = "Kokoro-82M voice model is not downloaded yet.";
                hasModelFiles = false;
                return;
            }

            // Build blended voices.bin and preload native DLLs on the main thread before starting the worker.
            string safeDir = KokoroPaths.ToNativePath(modelDir);
            string baseVoices = Path.Combine(safeDir, "voices.bin");
            string blendedVoices = !string.IsNullOrEmpty(cacheDir)
                ? Path.Combine(cacheDir, "kokoro_voices_blended.bin")
                : null;
            blender = KokoroVoiceBlender.Build(baseVoices, blendedVoices, characters);

            hasModelFiles = true;
            KokoroPaths.EnsureNativeLibrariesLoaded();
            worker = new Thread(WorkerLoop)
            {
                Name = "Dialog-Kokoro-TTS",
                IsBackground = true
            };
            worker.Start();
#else
            initError = "Kokoro-82M runtime is configured for Windows 64-bit.";
            hasModelFiles = false;
#endif
        }

        public TtsVoiceInfo ResolveVoice(CharacterDefinition character, ISet<string> usedBaseNames)
        {
            if (!HasVoices)
                return null;

            KokoroVoiceSpec spec = KokoroCatalog.Resolve(character, usedBaseNames);
            if (spec == null)
                return null;

            return new TtsVoiceInfo
            {
                Id = spec.Id,
                Name = spec.Id,
                Description = $"Kokoro-82M ({spec.Accent}, {spec.Gender})",
                Gender = spec.Gender,
                Language = spec.Accent,
                SpeakerId = spec.SpeakerId
            };
        }

        public void Enqueue(int generation, TtsVoiceInfo voice, SpeechDelivery delivery, VoiceProfile profile, int volume)
        {
            if (stopping || !HasVoices || string.IsNullOrWhiteSpace(delivery.SpokenText))
                return;

            int speakerId = voice != null && voice.SpeakerId >= 0 ? voice.SpeakerId : 3; // af_heart default
            if (blender != null && voice != null && !string.IsNullOrEmpty(delivery.BlendVoice)
                && blender.TryResolveSpeakerId(voice.Id, delivery.BlendVoice, delivery.BlendWeight, out int blendedSid))
            {
                speakerId = blendedSid;
            }

            float fallbackSpeed = profile != null ? profile.Speed : 1f;
            float speed = Mathf.Clamp(delivery.Speed > 0f ? delivery.Speed : fallbackSpeed, 0.5f, 2f);
            float volumeScale = delivery.VolumeScale > 0f ? delivery.VolumeScale : 1f;
            float gain = Mathf.Clamp01((volume / 100f) * volumeScale);
            if (gain <= 0f)
                return;

            jobQueue.Enqueue(new SynthJob
            {
                Generation = generation,
                SpeakerId = speakerId,
                Text = CleanForKokoro(delivery.SpokenText),
                Speed = speed,
                PitchSemitones = delivery.PitchSemitones,
                WarmthDb = delivery.WarmthDb,
                PresenceDb = delivery.PresenceDb,
                VolumeGain = gain,
                PauseBeforeSeconds = Mathf.Max(0f, delivery.PauseBeforeSeconds),
                PauseAfterSeconds = Mathf.Max(0f, delivery.PauseAfterSeconds)
            });
            jobSignal.Set();
        }

        public void CancelPending(int newGeneration)
        {
            activeGeneration = newGeneration;
            while (jobQueue.TryDequeue(out _)) { }
            while (readyClips.TryDequeue(out _)) { }
        }

        public bool TryDequeueClip(out SynthesizedClip clip)
        {
            return readyClips.TryDequeue(out clip);
        }

        public void Dispose()
        {
            if (stopping)
                return;
            stopping = true;
            activeGeneration++;
            while (jobQueue.TryDequeue(out _)) { }
            while (readyClips.TryDequeue(out _)) { }
            jobSignal.Set();
            if (worker != null && worker.IsAlive)
                worker.Join(1500);
            jobSignal.Dispose();
        }

        // Normalizes smart punctuation and ellipsis spacing so Kokoro's G2P produces natural pauses.
        static string CleanForKokoro(string text)
        {
            string s = text.Trim()
                .Replace('\u2018', '\'')
                .Replace('\u2019', '\'')
                .Replace('\u201C', '"')
                .Replace('\u201D', '"')
                .Replace("\u2014", " — ")
                .Replace("\u2013", " - ")
                .Replace("\u2026", "...");
            return s;
        }

        void WorkerLoop()
        {
            OfflineTts tts = null;
            try
            {
                string voicesPath = blender != null ? blender.VoicesBinPath : Path.Combine(KokoroPaths.ToNativePath(modelDir), "voices.bin");
                tts = CreateEngine(modelDir, voicesPath, threads);
                if (tts == null || tts.SampleRate <= 0)
                {
                    initError = "Kokoro-82M returned an invalid engine handle.";
                    runtimeFailed = true;
                    return;
                }
                int blends = blender != null ? blender.BlendCount : 0;
                Debug.Log($"[Dialog] Kokoro-82M ready ({tts.NumSpeakers} slots, {blends} tone blend(s), {tts.SampleRate} Hz, {threads} CPU threads).");
            }
            catch (Exception ex)
            {
                initError = ex.Message;
                runtimeFailed = true;
                Debug.LogWarning("[Dialog] Kokoro-82M failed to initialize: " + ex);
                return;
            }

            try
            {
                while (!stopping)
                {
                    jobSignal.WaitOne(150);
                    while (!stopping && jobQueue.TryDequeue(out SynthJob job))
                    {
                        if (job.Generation != activeGeneration || string.IsNullOrWhiteSpace(job.Text))
                            continue;

                        SynthesizedClip clip = Synthesize(tts, job);
                        if (clip != null && job.Generation == activeGeneration && !stopping)
                            readyClips.Enqueue(clip);
                    }
                }
            }
            finally
            {
                tts.Dispose();
            }
        }

        static OfflineTts CreateEngine(string rawModelDir, string voicesBinPath, int numThreads)
        {
            string safeDir = KokoroPaths.ToNativePath(rawModelDir);
            string onnxPath = KokoroCatalog.FindModelOnnx(safeDir);
            if (string.IsNullOrEmpty(onnxPath))
                throw new FileNotFoundException("Missing model.onnx or model.int8.onnx in " + safeDir);

            var config = new OfflineTtsConfig();
            config.Model.Kokoro.Model = onnxPath;
            config.Model.Kokoro.Voices = KokoroPaths.ToNativePath(voicesBinPath);
            config.Model.Kokoro.Tokens = Path.Combine(safeDir, "tokens.txt");
            config.Model.Kokoro.DataDir = Path.Combine(safeDir, "espeak-ng-data");
            config.Model.Kokoro.Lexicon = KokoroCatalog.BuildLexiconList(safeDir, preferBritish: false);
            config.Model.Kokoro.Lang = "en";
            config.Model.Kokoro.LengthScale = 1f;
            config.Model.NumThreads = numThreads;
            config.Model.Provider = "cpu";
            config.Model.Debug = 0;
            config.MaxNumSentences = 1;
            config.SilenceScale = 0.2f;

            return new OfflineTts(config);
        }

        static SynthesizedClip Synthesize(OfflineTts tts, SynthJob job)
        {
            OfflineTtsGeneratedAudio audio = null;
            try
            {
                audio = tts.Generate(job.Text, job.Speed, job.SpeakerId);
                if (audio == null)
                    return null;

                float[] raw = audio.Samples;
                if (raw == null || raw.Length == 0)
                    return null;

                int sampleRate = audio.SampleRate > 0 ? audio.SampleRate : 24000;
                float[] samples = VoiceDsp.Process(raw, sampleRate, job.PitchSemitones, job.WarmthDb, job.PresenceDb, job.VolumeGain);

                return new SynthesizedClip
                {
                    Generation = job.Generation,
                    Text = job.Text,
                    Samples = samples,
                    SampleRate = sampleRate,
                    Visemes = null, // LipSyncTimeline.FromTextAndAudio syncs mouth shapes from text + PCM energy
                    PauseBeforeSeconds = job.PauseBeforeSeconds,
                    PauseAfterSeconds = job.PauseAfterSeconds
                };
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Dialog] Kokoro synthesis error: " + ex.Message);
                return null;
            }
            finally
            {
                audio?.Dispose();
            }
        }
    }
}
