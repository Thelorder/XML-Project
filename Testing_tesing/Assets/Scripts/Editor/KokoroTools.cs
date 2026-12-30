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
            EditorWindow.GetWindow<KokoroAuditionWindow>("Kokoro Voice Audition").minSize = new Vector2(520, 340);
        }

        internal static GameSettings LoadSettings()
        {
            var errors = new List<string>();
            return XmlDataLoader.LoadSettings(Path.Combine(Application.streamingAssetsPath, "Dialog"), errors);
        }
    }

    // Lets you preview any of the 28 Kokoro-82M v1.0 English voices right inside the Unity Editor
    // on Maya's, Lily's, or Marcus's actual dialogue samples without entering Play Mode.
    public class KokoroAuditionWindow : EditorWindow
    {
        static readonly (string Label, int VoiceIndex, string Line)[] Presets =
        {
            ("Maya (bf_alice)", 20, "Does it? My toaster died this morning. I'd love to hear the reason."),
            ("Lily (af_sky)", 10, "It's not even cold. ...Ugh, give it here, you'd only lose it anyway."),
            ("Marcus (am_liam)", 15, "Green green, or Halloween green? Honestly, wear it like you meant it."),
        };

        int selectedVoice = 20; // bf_alice
        float speed = 1.0f;
        string text = Presets[0].Line;
        string status = "Ready.";
        bool busy;
        string[] voiceLabels;
        OfflineTts cachedTts;
        string cachedDir;

        void OnEnable()
        {
            voiceLabels = KokoroCatalog.EnglishVoices
                .Select(v => $"{v.Id}  ({v.Accent}, {v.Gender}, sid {v.SpeakerId})")
                .ToArray();
        }

        void OnDisable()
        {
            StopPlayback();
            cachedTts?.Dispose();
            cachedTts = null;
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
            speed = EditorGUILayout.Slider("Speed", speed, 0.7f, 1.4f);

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach ((string label, int voiceIndex, string line) in Presets)
                {
                    if (GUILayout.Button(label))
                    {
                        selectedVoice = voiceIndex;
                        text = line;
                    }
                }
            }

            EditorGUILayout.LabelField("Text to speak:");
            text = EditorGUILayout.TextArea(text, GUILayout.Height(70));

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(busy || string.IsNullOrWhiteSpace(text)))
                {
                    if (GUILayout.Button("Speak", GUILayout.Height(30)))
                        SpeakAsync(modelDir, KokoroCatalog.EnglishVoices[selectedVoice], speed, text);
                }
                if (GUILayout.Button("Stop", GUILayout.Width(90), GUILayout.Height(30)))
                    StopPlayback();
            }

            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox(status, MessageType.Info);
        }

        async void SpeakAsync(string modelDir, KokoroVoiceSpec spec, float playSpeed, string line)
        {
            busy = true;
            status = $"Synthesizing with {spec.Id} ({spec.Accent})...";
            Repaint();
            try
            {
                string wavPath = Path.Combine(Application.temporaryCachePath, "kokoro_audition.wav");
                KokoroPaths.EnsureNativeLibrariesLoaded();
                await Task.Run(() =>
                {
                    if (cachedTts == null || cachedDir != modelDir)
                    {
                        cachedTts?.Dispose();
                        string safeDir = KokoroPaths.ToNativePath(modelDir);
                        var cfg = new OfflineTtsConfig();
                        cfg.Model.Kokoro.Model = KokoroCatalog.FindModelOnnx(safeDir);
                        cfg.Model.Kokoro.Voices = Path.Combine(safeDir, "voices.bin");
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

                    OfflineTtsGeneratedAudio audio = cachedTts.Generate(line, playSpeed, spec.SpeakerId);
                    try
                    {
                        if (audio == null || audio.NumSamples <= 0)
                            throw new InvalidOperationException("No audio generated.");
                        audio.SaveToWaveFile(wavPath);
                    }
                    finally
                    {
                        audio?.Dispose();
                    }
                });

                PlayWavAsync(wavPath);
                status = $"Playing {spec.Id} (speed {playSpeed:0.00}x).";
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
