using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Dialog
{
    // Streams character dialogue to Windows SAPI5 TTS and plays the synthesized audio
    // through a Unity AudioSource as sentences appear in the chat window.
    [RequireComponent(typeof(AudioSource))]
    public class DialogSpeech : MonoBehaviour
    {
        AudioSource audioSource;
        WindowsSapiSynthesizer synth;
        readonly Dictionary<string, TtsVoiceInfo> characterVoices = new Dictionary<string, TtsVoiceInfo>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<SynthesizedClip> playbackQueue = new Queue<SynthesizedClip>();

        ConversationSession session;
        SpeechTextChunker chunker;
        AudioClip currentClip;
        LipSyncTimeline currentTimeline;
        int generation;
        int masterVolume = 100;
        bool speechEnabled = true;
        bool muted;

        public bool IsEnabled => speechEnabled && synth != null && synth.HasVoices;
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
            speechEnabled = data?.Settings?.SpeechEnabled ?? true;
            masterVolume = data?.Settings?.SpeechVolume ?? 100;
            if (!speechEnabled)
                return new StartupIssue(IssueLevel.Info, "Text-to-speech is disabled in settings.xml.");

            if (synth == null)
                synth = new WindowsSapiSynthesizer();

            if (!synth.HasVoices)
            {
                string detail = string.IsNullOrEmpty(synth.InitError) ? "no Windows speech voices were found" : synth.InitError;
                Debug.LogWarning("[Dialog] TTS unavailable: " + detail);
                return new StartupIssue(IssueLevel.Warning, $"Text-to-speech unavailable ({detail}). Conversations will be text-only.");
            }

            characterVoices.Clear();
            var usedBaseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assignments = new List<string>();
            if (data?.Characters != null)
            {
                foreach (CharacterDefinition character in data.Characters)
                {
                    TtsVoiceInfo voice = synth.ResolveVoice(character, usedBaseNames);
                    if (voice == null)
                        continue;
                    characterVoices[character.Id] = voice;
                    assignments.Add($"{character.Name} -> {voice.Name} (rate {character.Voice.Rate:+0;-0;0}, pitch {character.Voice.Pitch:+0;-0;0})");
                }
            }

            string summary = string.Join(", ", assignments);
            Debug.Log("[Dialog] TTS voices: " + summary);
            return new StartupIssue(IssueLevel.Info, "TTS voices: " + summary);
        }

        public void Attach(ConversationSession newSession)
        {
            StopAndDetach();
            session = newSession;
            if (session == null)
                return;

            chunker = new SpeechTextChunker(session.Character.Name);
            session.NpcReplyStarted += OnNpcReplyStarted;
            session.NpcToken += OnNpcToken;
            session.NpcReplyCompleted += OnNpcReplyCompleted;
            session.ReplyFailed += OnReplyFailed;
            session.Ended += OnEnded;

            if (session.Transcript.Count > 0)
            {
                string greeting = ActionText.Spoken(session.Transcript[0].content);
                SpeakText(greeting);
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
            if (audioSource != null)
                audioSource.Stop();
            ReleaseCurrentClip();
        }

        void Update()
        {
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
                if (playbackQueue.Count > 0)
                {
                    SynthesizedClip next = playbackQueue.Dequeue();
                    PlayClip(next);
                }
                else if (currentClip != null)
                {
                    ReleaseCurrentClip();
                }
            }
        }

        void OnDestroy()
        {
            StopAndDetach();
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
            foreach (string spokenChunk in chunker.Append(token))
                SpeakText(spokenChunk);
        }

        void OnNpcReplyCompleted(string reply)
        {
            if (chunker == null || muted || !IsEnabled)
                return;
            string remaining = chunker.Finish(reply);
            if (!string.IsNullOrWhiteSpace(remaining))
                SpeakText(remaining);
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

        void SpeakText(string spoken)
        {
            if (muted || !IsEnabled || session == null || string.IsNullOrWhiteSpace(spoken))
                return;

            CharacterDefinition character = session.Character;
            if (!characterVoices.TryGetValue(character.Id, out TtsVoiceInfo voice))
                voice = synth.ResolveVoice(character, null);

            VoiceProfile profile = character.Voice ?? new VoiceProfile();
            int effectiveVolume = Mathf.Clamp(Mathf.RoundToInt(profile.Volume * (masterVolume / 100f)), 0, 100);
            if (effectiveVolume <= 0)
                return;

            synth.Enqueue(generation, voice, spoken, profile.Rate, profile.Pitch, effectiveVolume);
        }

        void PlayClip(SynthesizedClip clip)
        {
            ReleaseCurrentClip();
            if (clip?.Samples == null || clip.Samples.Length == 0)
                return;

            currentClip = AudioClip.Create("NpcSpeech", clip.Samples.Length, 1, clip.SampleRate, false);
            currentClip.SetData(clip.Samples, 0);
            currentTimeline = LipSyncTimeline.BuildForClip(clip.Text, clip.Visemes, clip.Samples, clip.SampleRate);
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
