using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using SherpaOnnx;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Dialog.EditorTools
{
    // Unity Editor menu tools for managing and auditioning Kokoro-82M neural voices:
    //   Dialog > Kokoro Voices > Download Kokoro-82M Model
    //   Dialog > Kokoro Voices > Open Model Folder
    //   Dialog > Kokoro Voices > Voice Audition
    public static class KokoroMenu
    {
        [MenuItem("Dialog/Kokoro Voices/Download Kokoro-82M Model")]
        public static void DownloadModel()
        {
            GameSettings settings = LoadSettings();
            if (settings == null || string.IsNullOrEmpty(settings.KokoroUrl))
            {
                EditorUtility.DisplayDialog("Kokoro-82M", "Could not read kokoroUrl from StreamingAssets/Dialog/settings.xml.", "OK");
                return;
            }

            if (KokoroPaths.IsInstalled(settings))
            {
                bool redownload = EditorUtility.DisplayDialog(
                    "Kokoro-82M Already Installed",
                    $"Kokoro-82M is already installed at:\n{KokoroPaths.FindInstalledModelDir(settings)}\n\nDownload and unpack it again?",
                    "Re-download", "Cancel");
                if (!redownload)
                    return;
            }

            string archive = Path.Combine(Application.temporaryCachePath, "kokoro-voices-editor.tar.bz2");
            try
            {
                using (var req = new UnityWebRequest(settings.KokoroUrl, UnityWebRequest.kHttpVerbGET))
                {
                    req.downloadHandler = new DownloadHandlerFile(archive) { removeFileOnAbort = true };
                    UnityWebRequestAsyncOperation op = req.SendWebRequest();
                    double expectedBytes = Math.Max(settings.KokoroDownloadSize, 0.1) * 1e9;

                    while (!op.isDone)
                    {
                        float progress = Mathf.Clamp01((float)(req.downloadedBytes / expectedBytes));
                        string info = $"{req.downloadedBytes / 1e6:0.0} MB / ~{settings.KokoroDownloadSize * 1000:0} MB";
                        if (EditorUtility.DisplayCancelableProgressBar("Downloading Kokoro-82M Voices", info, progress))
                        {
                            req.Abort();
                            EditorUtility.ClearProgressBar();
                            Debug.Log("[Kokoro] Download cancelled.");
                            return;
                        }
                        System.Threading.Thread.Sleep(50);
                    }

                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        EditorUtility.ClearProgressBar();
                        EditorUtility.DisplayDialog("Download Failed", req.error, "OK");
                        return;
                    }
                }

                EditorUtility.DisplayProgressBar("Unpacking Kokoro-82M Voices", "Extracting archive with Windows tar...", 0.95f);
                if (!KokoroPaths.ExtractTarBz2(archive, KokoroPaths.InstallRoot, out string unpackError))
                {
                    EditorUtility.ClearProgressBar();
                    EditorUtility.DisplayDialog("Extraction Failed", unpackError, "OK");
                    return;
                }

                EditorUtility.ClearProgressBar();
                string installed = KokoroPaths.FindInstalledModelDir(settings);
                Debug.Log($"[Kokoro] Ready at {installed}");
                EditorUtility.DisplayDialog("Kokoro-82M Ready", $"Installed successfully to:\n{installed}", "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                try { if (File.Exists(archive)) File.Delete(archive); } catch { }
            }
        }

        [MenuItem("Dialog/Kokoro Voices/Open Model Folder")]
        public static void OpenModelFolder()
        {
            Directory.CreateDirectory(KokoroPaths.InstallRoot);
            EditorUtility.RevealInFinder(KokoroPaths.InstallRoot);
        }

        [MenuItem("Dialog/Kokoro Voices/Voice Audition")]
        public static void OpenAudition()
        {
            EditorWindow.GetWindow<KokoroAuditionWindow>("Kokoro Voice Audition").minSize = new Vector2(580, 460);
        }

        internal static GameSettings LoadSettings()
        {
            var errors = new List<string>();
            return XmlDataLoader.LoadSettings(Path.Combine(Application.streamingAssetsPath, "Dialog"), errors);
        }

        internal static List<CharacterDefinition> LoadCharacters()
        {
            var errors = new List<string>();
            return XmlDataLoader.LoadCharacters(Path.Combine(Application.streamingAssetsPath, "Dialog"), errors);
        }
    }

    // Lets you preview any of the 28 Kokoro-82M v1.0 English voices AND each character's XML <Tone>
    // profiles (including real blended voices.bin slots + WSOLA pitch shift + 3-band EQ + pauses).
    public class KokoroAuditionWindow : EditorWindow
    {
        static readonly (string CharId, string Label, int VoiceIndex, string Line)[] Presets =
        {
            ("maya",   "Maya (bf_alice)",  20, "Does it? My toaster died this morning. I'd love to hear the reason."),
            ("lily",   "Lily (af_sky)",    10, "It's not even cold. ...Ugh, give it here, you'd only lose it anyway."),
            ("marcus", "Marcus (am_liam)", 15, "Green green, or Halloween green? Honestly, wear it like you meant it."),
        };

        static readonly string[] MoodLabels = { "Neutral", "Cold", "Warm", "Hurt", "Touched" };

        int selectedVoice = 20; // bf_alice
        int selectedCharacter;
        int selectedTone; // 0 = Auto (from Mood), 1..N = explicit <Tone> from character XML
        int selectedMood;
        bool useProsody = true;
        float speed = 1.0f;
        string text = Presets[0].Line;
        string status = "Ready.";
        bool busy;
        string[] voiceLabels;
        List<CharacterDefinition> characters = new List<CharacterDefinition>();
        string[] characterLabels = new string[0];
        OfflineTts cachedTts;
        KokoroVoiceBlender cachedBlender;
        string cachedDir;

        void OnEnable()
        {
            voiceLabels = KokoroCatalog.EnglishVoices
                .Select(v => $"{v.Id}  ({v.Accent}, {v.Gender}, sid {v.SpeakerId})")
                .ToArray();
            RefreshCharacters();
        }

        void RefreshCharacters()
        {
            characters = KokoroMenu.LoadCharacters();
            characterLabels = characters.Select(c => $"{c.Name} (E:{c.Ocean.Extraversion:0.0} A:{c.Ocean.Agreeableness:0.0} N:{c.Ocean.Neuroticism:0.0})").ToArray();
            int mayaIdx = characters.FindIndex(c => c.Id == "maya");
            if (mayaIdx >= 0)
                selectedCharacter = mayaIdx;
            selectedTone = 0;
        }

        void OnDisable()
        {
            StopPlayback();
            cachedTts?.Dispose();
            cachedTts = null;
            cachedBlender = null;
            cachedDir = null;
        }

        void OnGUI()
        {
            GameSettings settings = KokoroMenu.LoadSettings();
            string modelDir = KokoroPaths.FindInstalledModelDir(settings);
            if (string.IsNullOrEmpty(modelDir))
            {
                EditorGUILayout.HelpBox("Kokoro-82M model is not downloaded yet.", MessageType.Warning);
                if (GUILayout.Button("Download Kokoro-82M Model (~350 MB)"))
                    KokoroMenu.DownloadModel();
                return;
            }

            EditorGUILayout.LabelField("Model:", modelDir, EditorStyles.miniLabel);
            EditorGUILayout.Space(4);

            selectedVoice = EditorGUILayout.Popup("Kokoro Voice", selectedVoice, voiceLabels);
            speed = EditorGUILayout.Slider("Base Speed", speed, 0.7f, 1.4f);

            useProsody = EditorGUILayout.Toggle("Apply Tone + DSP + Blend", useProsody);
            CharacterDefinition activeChar = characters.Count > 0
                ? characters[Mathf.Clamp(selectedCharacter, 0, characters.Count - 1)]
                : null;

            using (new EditorGUI.DisabledScope(!useProsody))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (characterLabels.Length > 0)
                    {
                        int newChar = EditorGUILayout.Popup("Character", Mathf.Clamp(selectedCharacter, 0, characterLabels.Length - 1), characterLabels);
                        if (newChar != selectedCharacter)
                        {
                            selectedCharacter = newChar;
                            selectedTone = 0;
                            activeChar = characters[selectedCharacter];
                        }
                    }
                    if (GUILayout.Button("Reload XML", GUILayout.Width(90)))
                    {
                        RefreshCharacters();
                        cachedTts?.Dispose();
                        cachedTts = null;
                        cachedBlender = null;
                        cachedDir = null;
                        activeChar = characters.Count > 0 ? characters[Mathf.Clamp(selectedCharacter, 0, characters.Count - 1)] : null;
                    }
                }

                string[] toneOptions = BuildToneOptions(activeChar);
                selectedTone = Mathf.Clamp(selectedTone, 0, toneOptions.Length - 1);
                selectedTone = EditorGUILayout.Popup("XML <Tone>", selectedTone, toneOptions);

                // Keep Simulated Mood active even when an explicit <Tone> is chosen so you can A/B Warm vs Cold!
                selectedMood = EditorGUILayout.Popup("Simulated Mood", selectedMood, MoodLabels);
            }

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach ((string charId, string label, int voiceIndex, string line) in Presets)
                {
                    if (GUILayout.Button(label))
                    {
                        selectedVoice = voiceIndex;
                        text = line;
                        int idx = characters.FindIndex(c => c.Id == charId);
                        if (idx >= 0)
                        {
                            selectedCharacter = idx;
                            selectedTone = 0;
                            activeChar = characters[idx];
                        }
                    }
                }
            }

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Compare: Cold"))
                    selectedMood = 1;
                if (GUILayout.Button("Compare: Neutral"))
                    selectedMood = 0;
                if (GUILayout.Button("Compare: Warm"))
                    selectedMood = 2;
                if (GUILayout.Button("Compare: Hurt"))
                    selectedMood = 3;
                if (GUILayout.Button("Compare: Touched"))
                    selectedMood = 4;
            }

            EditorGUILayout.LabelField("Text to speak (supports *actions* like *sighs*, *scoffs*, *softly*):");
            text = EditorGUILayout.TextArea(text, GUILayout.Height(72));

            SpeechDelivery previewDelivery = ComputeDelivery(text, activeChar);
            EditorGUILayout.LabelField("Computed Delivery:", useProsody ? previewDelivery.Summary : $"flat -> {speed:0.00}x, vol 100%, pause 0.00s", EditorStyles.miniLabel);

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(busy || string.IsNullOrWhiteSpace(previewDelivery.SpokenText)))
                {
                    if (GUILayout.Button("Speak", GUILayout.Height(30)))
                        SpeakAsync(modelDir, KokoroCatalog.EnglishVoices[selectedVoice], previewDelivery);
                }
                if (GUILayout.Button("Stop", GUILayout.Width(90), GUILayout.Height(30)))
                    StopPlayback();
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox(status, MessageType.Info);
        }

        static string[] BuildToneOptions(CharacterDefinition ch)
        {
            var list = new List<string> { "Auto (from Mood / *actions*)" };
            if (ch?.Voice?.Tones != null)
            {
                foreach (SpeechTone t in ch.Voice.Tones)
                {
                    string blendInfo = !string.IsNullOrEmpty(t.BlendVoice) ? $", blend {t.BlendVoice}:{t.BlendWeight:0.00}" : "";
                    list.Add($"{t.Id}  (pitch {t.PitchSemitones:+0.0;-0.0;0.0}st, speed {t.Speed:0.00}x{blendInfo})");
                }
            }
            return list.ToArray();
        }

        SpeechDelivery ComputeDelivery(string rawLine, CharacterDefinition ch)
        {
            var profile = ch?.Voice != null
                ? new VoiceProfile
                {
                    Speed = speed,
                    Volume = 100,
                    KokoroVoice = ch.Voice.KokoroVoice,
                    Tones = ch.Voice.Tones
                }
                : new VoiceProfile { Speed = speed, Volume = 100 };

            if (!useProsody)
            {
                return new SpeechDelivery
                {
                    SpokenText = ActionText.Spoken(rawLine),
                    Speed = speed,
                    VolumeScale = 1f,
                    Posture = "composed",
                    Summary = $"flat -> {speed:0.00}x"
                };
            }

            string explicitToneId = null;
            if (selectedTone > 0 && ch?.Voice?.Tones != null && selectedTone - 1 < ch.Voice.Tones.Count)
                explicitToneId = ch.Voice.Tones[selectedTone - 1].Id;

            var ctx = new VoiceContext
            {
                Character = ch,
                ActiveToneId = explicitToneId,
                Ocean = ch != null ? ch.Ocean : default(Ocean),
                Style = ch?.Style,
                RapportBand = selectedMood == 1 ? RapportModel.Cold
                    : selectedMood == 2 ? RapportModel.Warm
                    : RapportModel.Neutral,
                Hurt = selectedMood == 3,
                Touched = selectedMood == 4
            };
            return VoiceProsody.Shape(rawLine, profile, ctx);
        }

        async void SpeakAsync(string modelDir, KokoroVoiceSpec spec, SpeechDelivery delivery)
        {
            busy = true;
            status = $"Synthesizing with {spec.Id} ({delivery.Summary})...";
            Repaint();
            try
            {
                // Resolve Unity main-thread paths and preload native libraries before entering Task.Run.
                string cacheDir = Application.temporaryCachePath;
                string wavPath = Path.Combine(cacheDir, "kokoro_audition.wav");
                string safeDir = KokoroPaths.ToNativePath(modelDir);
                string baseVoices = Path.Combine(safeDir, "voices.bin");
                string blendedPath = Path.Combine(cacheDir, "kokoro_voices_blended.bin");
                List<CharacterDefinition> snapshotChars = characters.ToList();

                KokoroPaths.EnsureNativeLibrariesLoaded();
                if (cachedTts == null || cachedDir != modelDir)
                {
                    cachedTts?.Dispose();
                    cachedTts = null;
                    cachedBlender = KokoroVoiceBlender.Build(baseVoices, blendedPath, snapshotChars);
                }

                int speakerId = spec.SpeakerId;
                bool usingBlend = false;
                if (useProsody && cachedBlender != null && !string.IsNullOrEmpty(delivery.BlendVoice)
                    && cachedBlender.TryResolveSpeakerId(spec.Id, delivery.BlendVoice, delivery.BlendWeight, out int blendedSid))
                {
                    speakerId = blendedSid;
                    usingBlend = true;
                }

                string voicesBinPath = cachedBlender != null ? KokoroPaths.ToNativePath(cachedBlender.VoicesBinPath) : baseVoices;
                bool applyDsp = useProsody;

                await Task.Run(() =>
                {
                    if (cachedTts == null || cachedDir != modelDir)
                    {
                        var cfg = new OfflineTtsConfig();
                        cfg.Model.Kokoro.Model = KokoroCatalog.FindModelOnnx(safeDir);
                        cfg.Model.Kokoro.Voices = voicesBinPath;
                        cfg.Model.Kokoro.Tokens = Path.Combine(safeDir, "tokens.txt");
                        cfg.Model.Kokoro.DataDir = Path.Combine(safeDir, "espeak-ng-data");
                        cfg.Model.Kokoro.Lexicon = KokoroCatalog.BuildLexiconList(safeDir, preferBritish: false);
                        cfg.Model.Kokoro.Lang = "en";
                        cfg.Model.NumThreads = 4;
                        cfg.Model.Provider = "cpu";
                        cfg.MaxNumSentences = 1;
                        cachedTts = new OfflineTts(cfg);
                        cachedDir = modelDir;
                    }

                    OfflineTtsGeneratedAudio audio = cachedTts.Generate(delivery.SpokenText, delivery.Speed, speakerId);
                    try
                    {
                        if (audio == null || audio.NumSamples <= 0)
                            throw new InvalidOperationException("No audio generated.");
                        int sr = audio.SampleRate > 0 ? audio.SampleRate : 24000;
                        float[] processed = applyDsp
                            ? VoiceDsp.Process(audio.Samples, sr, delivery.PitchSemitones, delivery.WarmthDb, delivery.PresenceDb, delivery.VolumeScale)
                            : audio.Samples;
                        WriteWav(wavPath, processed, sr);
                    }
                    finally
                    {
                        audio?.Dispose();
                    }
                });

                if (delivery.PauseBeforeSeconds > 0.01f)
                    await Task.Delay(Mathf.RoundToInt(delivery.PauseBeforeSeconds * 1000f));

                PlayWavAsync(wavPath);
                string blendTag = usingBlend ? $" [blended sid {speakerId}]" : "";
                status = $"Playing {spec.Id}{blendTag}: {delivery.Summary}";
            }
            catch (Exception ex)
            {
                status = "Error: " + ex.Message;
                Debug.LogError("[Kokoro Audition] " + ex);
            }
            finally
            {
                busy = false;
                Repaint();
            }
        }

        static void WriteWav(string path, float[] samples, int sampleRate)
        {
            int dataBytes = samples.Length * 2;
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(new[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataBytes);
                bw.Write(new[] { 'W', 'A', 'V', 'E' });
                bw.Write(new[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new[] { 'd', 'a', 't', 'a' });
                bw.Write(dataBytes);
                for (int i = 0; i < samples.Length; i++)
                {
                    float s = Mathf.Clamp(samples[i], -1f, 1f);
                    bw.Write((short)Mathf.RoundToInt(s * 32767f));
                }
            }
        }

        const uint SND_ASYNC = 0x0001;
        const uint SND_FILENAME = 0x00020000;

        static void PlayWavAsync(string path)
        {
#if UNITY_EDITOR_WIN
            PlaySoundW(path, IntPtr.Zero, SND_ASYNC | SND_FILENAME);
#endif
        }

        static void StopPlayback()
        {
#if UNITY_EDITOR_WIN
            PlaySoundW(null, IntPtr.Zero, 0);
#endif
        }

#if UNITY_EDITOR_WIN
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        static extern bool PlaySoundW(string pszSound, IntPtr hmod, uint fdwSound);
#endif
    }
}
