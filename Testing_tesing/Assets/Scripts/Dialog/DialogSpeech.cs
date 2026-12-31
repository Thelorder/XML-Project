using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Dialog
{
    // Streams character dialogue to local neural TTS (Kokoro-82M via sherpa-onnx) with automatic
    // fallback to Windows SAPI5, playing synthesized PCM clips through a Unity AudioSource as
    // sentences appear in the chat window.
    [RequireComponent(typeof(AudioSource))]
    public class DialogSpeech : MonoBehaviour
    {
        AudioSource audioSource;
        ITtsSynthesizer synth;
        GameData cachedData;
        readonly Dictionary<string, TtsVoiceInfo> characterVoices = new Dictionary<string, TtsVoiceInfo>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<SynthesizedClip> playbackQueue = new Queue<SynthesizedClip>();

        ConversationSession session;
        SpeechTextChunker chunker;
        AudioClip currentClip;
        LipSyncTimeline currentTimeline;
        SynthesizedClip delayedClip;
        float playAllowedAt;
        float currentPauseAfter;
        int generation;
        int masterVolume = 100;
        bool speechEnabled = true;
        bool muted;
        bool allowFallbackToSapi;

        public bool IsEnabled => speechEnabled && synth != null && synth.HasVoices;
        public string ActiveEngine => synth?.EngineName ?? "None";
        public bool UsingKokoro => synth is KokoroSynthesizer && synth.HasVoices;

        public bool Muted
        {
            get => muted;
            set
            {
                if (muted == value)
                    return;
                muted = value;
                if (muted)
                    StopSpeaking();
            }
        }

        public bool IsSpeaking =>
            (audioSource != null && audioSource.isPlaying) ||
            delayedClip != null ||
            playbackQueue.Count > 0 ||
            (synth != null && synth.HasPendingWork);

        public bool IsPlayingAudio => audioSource != null && audioSource.isPlaying && currentTimeline != null;

        // Samples the current lip-sync pose aligned to AudioSource playback time.
        // Returns false when no TTS clip is actively playing (e.g. muted or idle).
        public bool TrySampleLipSync(out VisemePose pose)
        {
            if (audioSource != null && audioSource.isPlaying && currentTimeline != null)
            {
                pose = currentTimeline.Sample(audioSource.time);
                return true;
            }
            pose = VisemePose.Rest;
            return false;
        }

        void Awake()
        {
            audioSource = GetComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.loop = false;
            audioSource.spatialBlend = 0f;
            audioSource.volume = 1f;
        }

        public StartupIssue Initialize(GameData data)
        {
            cachedData = data;
            StopSpeaking();
            DisposeSynth();

            GameSettings settings = data?.Settings;
            speechEnabled = settings?.SpeechEnabled ?? true;
            masterVolume = settings?.SpeechVolume ?? 100;
            if (!speechEnabled)
                return new StartupIssue(IssueLevel.Info, "Text-to-speech is disabled in settings.xml.");

            string engineMode = (settings?.SpeechEngine ?? "auto").Trim().ToLowerInvariant();
            allowFallbackToSapi = engineMode == "auto";

            string fallbackNote = null;
            if (engineMode == "auto" || engineMode == "kokoro")
            {
                string modelDir = KokoroPaths.FindInstalledModelDir(settings);
                if (!string.IsNullOrEmpty(modelDir))
                {
                    var kokoro = new KokoroSynthesizer(modelDir, settings?.SpeechThreads ?? 2, data?.Characters, Application.temporaryCachePath);
                    if (kokoro.HasVoices)
                    {
                        synth = kokoro;
                    }
                    else
                    {
                        fallbackNote = kokoro.InitError;
                        kokoro.Dispose();
                    }
                }
                else
                {
                    fallbackNote = "Kokoro-82M voice model not downloaded yet";
                }
            }

            if (synth == null && (engineMode == "auto" || engineMode == "sapi"))
                synth = new WindowsSapiSynthesizer();

            if (synth == null || !synth.HasVoices)
            {
                string detail = !string.IsNullOrEmpty(synth?.InitError)
                    ? synth.InitError
                    : (!string.IsNullOrEmpty(fallbackNote) ? fallbackNote : "no speech voices were found");
                Debug.LogWarning("[Dialog] TTS unavailable: " + detail);
                return new StartupIssue(IssueLevel.Warning, $"Text-to-speech unavailable ({detail}). Conversations will be text-only.");
            }

            string summary = AssignCharacterVoices(data);
            if (!string.IsNullOrEmpty(fallbackNote) && !(synth is KokoroSynthesizer))
            {
                string msg = $"TTS ({synth.EngineName}; {fallbackNote}): {summary}";
                Debug.Log("[Dialog] " + msg);
                return new StartupIssue(IssueLevel.Info, msg);
            }

            string info = $"TTS ({synth.EngineName}): {summary}";
            Debug.Log("[Dialog] " + info);
            return new StartupIssue(IssueLevel.Info, info);
        }

        string AssignCharacterVoices(GameData data)
        {
            characterVoices.Clear();
            var usedBaseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assignments = new List<string>();
            if (data?.Characters == null || synth == null)
                return "";

            bool isKokoro = synth is KokoroSynthesizer;
            foreach (CharacterDefinition character in data.Characters)
            {
                TtsVoiceInfo voice = synth.ResolveVoice(character, usedBaseNames);
                if (voice == null)
                    continue;
                characterVoices[character.Id] = voice;
                if (isKokoro)
                    assignments.Add($"{character.Name} -> {voice.Name} (speed {character.Voice.Speed:0.00}x)");
                else
                    assignments.Add($"{character.Name} -> {voice.Name} (rate {character.Voice.Rate:+0;-0;0}, pitch {character.Voice.Pitch:+0;-0;0})");
            }
            return string.Join(", ", assignments);
        }

        void SwitchToSapiFallback()
        {
            string reason = synth?.InitError ?? "runtime error";
            Debug.LogWarning($"[Dialog] Kokoro-82M failed at runtime ({reason}); falling back to Windows SAPI5.");
            DisposeSynth();
            allowFallbackToSapi = false;
            var sapi = new WindowsSapiSynthesizer();
            if (sapi.HasVoices)
            {
                synth = sapi;
                string summary = AssignCharacterVoices(cachedData);
                Debug.Log("[Dialog] TTS fallback active (Windows SAPI5): " + summary);
            }
            else
            {
                sapi.Dispose();
            }
        }

        public void Attach(ConversationSession newSession)
        {
            StopAndDetach();
            session = newSession;
            if (session == null)
                return;

            // Keep *stage actions* so VoiceProsody turns gestures into pauses/dynamics, and merge
            // very short fragments (< 6 words) so Kokoro shapes prosody across the full phrase.
            chunker = new SpeechTextChunker(session.Character.Name, keepActions: true, minWords: 6, maxChars: 220);
            session.NpcReplyStarted += OnNpcReplyStarted;
            session.NpcToken += OnNpcToken;
            session.NpcReplyCompleted += OnNpcReplyCompleted;
            session.ReplyFailed += OnReplyFailed;
            session.Ended += OnEnded;

            if (session.Transcript.Count > 0)
            {
                var greetingChunker = new SpeechTextChunker(session.Character.Name, keepActions: true, minWords: 6, maxChars: 220);
                foreach (string chunk in greetingChunker.Append(session.Transcript[0].content))
                    SpeakChunk(chunk);
                foreach (string chunk in greetingChunker.FinishChunks(session.Transcript[0].content))
                    SpeakChunk(chunk);
            }
        }

        public void StopAndDetach()
        {
            if (session != null)
            {
                session.NpcReplyStarted -= OnNpcReplyStarted;
                session.NpcToken -= OnNpcToken;
                session.NpcReplyCompleted -= OnNpcReplyCompleted;
                session.ReplyFailed -= OnReplyFailed;
                session.Ended -= OnEnded;
            }
            session = null;
            chunker = null;
            StopSpeaking();
        }

        public void StopSpeaking()
        {
            generation++;
            synth?.CancelPending(generation);
            playbackQueue.Clear();
            delayedClip = null;
            playAllowedAt = 0f;
            currentPauseAfter = 0f;
            if (audioSource != null)
                audioSource.Stop();
            ReleaseCurrentClip();
        }

        void Update()
        {
            if (synth != null && synth.RuntimeFailed && allowFallbackToSapi)
                SwitchToSapiFallback();

            if (synth == null)
                return;

            while (synth.TryDequeueClip(out SynthesizedClip clip))
            {
                if (clip.Generation == generation && !muted && speechEnabled)
                    playbackQueue.Enqueue(clip);
            }

            if (audioSource == null)
                return;

            if (!audioSource.isPlaying)
            {
                if (currentClip != null)
                {
                    if (currentPauseAfter > 0f)
                        playAllowedAt = Mathf.Max(playAllowedAt, Time.unscaledTime + currentPauseAfter);
                    currentPauseAfter = 0f;
                    ReleaseCurrentClip();
                }

                if (delayedClip == null && playbackQueue.Count > 0)
                {
                    delayedClip = playbackQueue.Dequeue();
                    if (delayedClip.PauseBeforeSeconds > 0f)
                        playAllowedAt = Mathf.Max(playAllowedAt, Time.unscaledTime) + delayedClip.PauseBeforeSeconds;
                }

                if (delayedClip != null && Time.unscaledTime >= playAllowedAt)
                {
                    SynthesizedClip ready = delayedClip;
                    delayedClip = null;
                    PlayClip(ready);
                }
            }
        }

        void OnDestroy()
        {
            StopAndDetach();
            DisposeSynth();
        }

        void DisposeSynth()
        {
            synth?.Dispose();
            synth = null;
        }

        void OnNpcReplyStarted()
        {
            StopSpeaking();
            chunker?.Reset();
        }

        void OnNpcToken(string token)
        {
            if (chunker == null || muted || !IsEnabled)
                return;
            foreach (string rawChunk in chunker.Append(token))
                SpeakChunk(rawChunk);
        }

        void OnNpcReplyCompleted(string reply)
        {
            if (chunker == null || muted || !IsEnabled)
                return;
            foreach (string rawChunk in chunker.FinishChunks(reply))
                SpeakChunk(rawChunk);
        }

        void OnReplyFailed(string _)
        {
            StopSpeaking();
            chunker?.Reset();
        }

        void OnEnded(string _)
        {
            // Keep playing the character's closing line if they just said goodbye;
            // closing the window (StopAndDetach) stops audio immediately.
        }

        void SpeakChunk(string rawChunk)
        {
            if (muted || !IsEnabled || session == null || string.IsNullOrWhiteSpace(rawChunk))
                return;

            CharacterDefinition character = session.Character;
            if (!characterVoices.TryGetValue(character.Id, out TtsVoiceInfo voice))
                voice = synth.ResolveVoice(character, null);

            VoiceProfile profile = character.Voice ?? new VoiceProfile();
            int effectiveVolume = Mathf.Clamp(Mathf.RoundToInt(profile.Volume * (masterVolume / 100f)), 0, 100);
            if (effectiveVolume <= 0)
                return;

            VoiceContext ctx = VoiceContext.FromSession(session);
            SpeechDelivery delivery = VoiceProsody.Shape(rawChunk, profile, ctx);
            if (string.IsNullOrWhiteSpace(delivery.SpokenText))
                return;

            synth.Enqueue(generation, voice, delivery, profile, effectiveVolume);
        }

        void PlayClip(SynthesizedClip clip)
        {
            ReleaseCurrentClip();
            if (clip?.Samples == null || clip.Samples.Length == 0)
                return;

            currentClip = AudioClip.Create("NpcSpeech", clip.Samples.Length, 1, clip.SampleRate, false);
            currentClip.SetData(clip.Samples, 0);
            currentTimeline = LipSyncTimeline.BuildForClip(clip.Text, clip.Visemes, clip.Samples, clip.SampleRate);
            currentPauseAfter = clip.PauseAfterSeconds;
            audioSource.clip = currentClip;
            audioSource.Play();
        }

        void ReleaseCurrentClip()
        {
            currentTimeline = null;
            if (audioSource != null && audioSource.clip == currentClip)
                audioSource.clip = null;
            if (currentClip != null)
            {
                Destroy(currentClip);
                currentClip = null;
            }
        }
    }
}
