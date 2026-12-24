using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dialog
{
    // The microphone next to the chat's text field: records, lets SpeechListener write it down, and
    // hands the words to ChatUI, where the player can still correct them. Typing always works as well.
    // The tone of voice is shown as a small tag; clicking it takes it off.
    public class VoiceInput : MonoBehaviour
    {
        static readonly Color RecordingColor = new Color(0.78f, 0.2f, 0.2f);

        public event Action<string> Heard;
        public event Action<string> Status;

        // Recording or being written down: nothing can be sent until it is done.
        public bool IsBusy => clip != null || listening != null;
        // How the text that is about to be sent was said; null = typed.
        public VoiceReading Reading { get; private set; }

        GameObject column;
        Button recordButton;
        Image recordImage;
        Text recordLabel;
        Color idleColor;
        Button toneButton;
        Text toneLabel;

        GameData data;
        SpeechListener listener;
        VoiceStore store;
        ILlmCall listening;
        AudioClip clip;
        float startedAt;
        // This recording is the voice check, not something for the character.
        bool checking;
        bool available;

        // Called by ChatUI while it builds the input row.
        public void Build(Transform row, Func<Transform, string, Button> createButton)
        {
            column = new GameObject("Voice", typeof(RectTransform), typeof(VerticalLayoutGroup));
            column.transform.SetParent(row, false);
            var size = column.AddComponent<LayoutElement>();
            size.preferredWidth = 150;
            // Or it would share the free width with the text field.
            size.flexibleWidth = 0;
            var layout = column.GetComponent<VerticalLayoutGroup>();
            layout.spacing = 6;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            recordButton = createButton(column.transform, "Record");
            recordButton.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;
            recordButton.onClick.AddListener(Toggle);
            recordImage = recordButton.GetComponent<Image>();
            recordLabel = recordButton.GetComponentInChildren<Text>();
            idleColor = recordImage.color;

            toneButton = createButton(column.transform, "Tone");
            toneButton.gameObject.AddComponent<LayoutElement>().preferredHeight = 32;
            toneButton.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.12f);
            toneButton.onClick.AddListener(RemoveTone);
            toneLabel = toneButton.GetComponentInChildren<Text>();
            toneLabel.fontSize = 17;
            toneLabel.fontStyle = FontStyle.Italic;

            column.SetActive(false);
            Refresh();
        }

        // Called by DialogManager; without it (no <Microphone> in settings.xml) there is no button.
        public void SetUp(GameData gameData, ILlmClient client, VoiceStore voices)
        {
            data = gameData;
            store = voices;
            listener = new SpeechListener(client, data.Settings.Microphone.Role, data.Analysis.Voice);
            column.SetActive(true);
        }

        // Hidden while the game is in Bulgarian: recordings are written down in English.
        public void Show(bool on)
        {
            column.SetActive(on && listener != null);
        }

        // false while the character is answering or the conversation is over.
        public void SetAvailable(bool on)
        {
            available = on;
            Refresh();
        }

        // Back to nothing: the line was sent, or the conversation closed.
        public void Clear()
        {
            listening?.Abort();
            listening = null;
            StopMicrophone();
            Reading = null;
            Refresh();
        }

        // The line could not be sent and is back in the text field.
        public void Restore(VoiceReading reading)
        {
            Reading = reading;
            Refresh();
        }

        void OnDestroy()
        {
            Clear();
        }

        void Update()
        {
            if (clip == null)
                return;
            float seconds = Time.realtimeSinceStartup - startedAt;
            recordLabel.text = $"Stop  0:{(int)seconds:00}";
            if (seconds >= SpeechListener.MaxSeconds)
                FinishRecording();
        }

        void Toggle()
        {
            if (clip != null)
                FinishRecording();
            else if (available && listening == null)
                StartRecording();
        }

        void StartRecording()
        {
            if (Microphone.devices.Length == 0)
            {
                Status?.Invoke("No microphone found. You can still type.");
                return;
            }

            // The player starts talking: the character stops, or the microphone would record them too.
            DialogManager.Instance?.Speech?.StopSpeaking();

            bool again = Keyboard.current != null && Keyboard.current.shiftKey.isPressed;
            checking = again || store.Load(AuthService.CurrentUserId) == null;

            Microphone.GetDeviceCaps(null, out int lowest, out int highest);
            int rate = highest == 0 ? VoiceMeter.Rate : Mathf.Clamp(VoiceMeter.Rate, lowest, highest);
            clip = Microphone.Start(null, false, SpeechListener.MaxSeconds + 2, rate);
            if (clip == null)
            {
                Status?.Invoke("The microphone could not be started. You can still type.");
                return;
            }
            startedAt = Time.realtimeSinceStartup;
            Status?.Invoke(checking
                ? $"Voice check, only once. Read this in your normal voice, then press Stop:  \"{data.Analysis.Voice.CheckText}\""
                : "Listening...");
            Refresh();
        }

        float[] StopMicrophone()
        {
            if (clip == null)
                return null;
            int length = Microphone.IsRecording(null) ? Microphone.GetPosition(null) : clip.samples;
            Microphone.End(null);
            float[] samples = null;
            if (length > 0)
            {
                var all = new float[length * clip.channels];
                clip.GetData(all, 0);
                samples = new float[length];
                for (int i = 0; i < all.Length; i++)
                    samples[i / clip.channels] += all[i] / clip.channels;
                samples = VoiceMeter.Resample(samples, clip.frequency, VoiceMeter.Rate);
            }
            Destroy(clip);
            clip = null;
            return samples;
        }

        void FinishRecording()
        {
            float[] samples = StopMicrophone();
            VoiceMeasure measure = samples == null ? null : VoiceMeter.Measure(samples, VoiceMeter.Rate);
            if (measure == null)
            {
                Status?.Invoke("I did not hear anything. Is the right microphone switched on in Windows?");
                Refresh();
                return;
            }

            Status?.Invoke(checking ? "Learning your normal voice..." : "Writing down what you said...");
            byte[] wav = VoiceMeter.ToWav(samples, VoiceMeter.Rate);
            listening = listener.Listen(wav, (text, tone) =>
            {
                listening = null;
                if (checking)
                    FinishCheck(measure, text);
                else
                    FinishLine(wav, measure, text, tone);
                Refresh();
            }, error =>
            {
                listening = null;
                Debug.LogWarning("[Voice] " + error);
                Status?.Invoke("That recording could not be written down. Try again, or type it.");
                Refresh();
            });
            Refresh();
        }

        void FinishCheck(VoiceMeasure measure, string text)
        {
            // Something else was said, or half of it: no good as a yardstick.
            string[] wanted = VoiceMeter.Words(data.Analysis.Voice.CheckText);
            string[] said = VoiceMeter.Words(text);
            if (wanted.Count(said.Contains) < wanted.Length * 0.6f)
            {
                Status?.Invoke($"That did not match the text (\"{text}\"). Press Record and read it again.");
                return;
            }
            measure.ReadText(text);
            store.Save(AuthService.CurrentUserId, measure);
            Debug.Log(FormattableString.Invariant($"[Voice] Normal voice: {measure.Pitch:0} Hz, {measure.Volume:0} dB, {measure.Speed:0.0} syllables/s, {measure.SecondsPerBreak:0.0} s per break, melody {measure.Melody:0.0}"));
            Status?.Invoke("Thank you, I know your normal voice now. Press Record and talk to them. (Shift + Record repeats the check.)");
        }

        void FinishLine(byte[] wav, VoiceMeasure measure, string text, string tone)
        {
            measure.ReadText(text);
            if (text.Length == 0 || !measure.TextFits)
            {
                Debug.Log($"[Voice] not used, {measure.Speed:0} syllables/s: {text}");
                Status?.Invoke("I could not make out any words. Try again, or type it.");
                return;
            }
            VoiceMeasure normal = store.Load(AuthService.CurrentUserId);
            var reading = new VoiceReading { Text = text, Heard = tone, Measure = measure, Change = normal != null ? new VoiceChange(measure, normal) : null };
            data.Analysis.Voice.Judge(reading);
            Reading = reading;
            Debug.Log($"[Voice] heard {tone}, used {reading.Tone ?? "nothing"} ({reading.Why}): {reading.Change}\n{text}");
            if (data.Settings.Microphone.KeepRecordings)
                store.KeepRecording(wav, reading);

            Status?.Invoke(!data.Settings.Microphone.ShowDetails ? "Check the text, then send it."
                : $"{(reading.Tone != null ? $"You sound {reading.Tone}" : "No special tone")} ({reading.Why}).  Measured: {reading.Change}.  Gemma's guess: {tone}.");
            Heard?.Invoke(text);
        }

        void RemoveTone()
        {
            if (Reading != null)
            {
                Reading.Tone = null;
                Reading.Why = "taken off by the player";
            }
            Refresh();
        }

        void Refresh()
        {
            if (recordButton == null)
                return;
            recordButton.interactable = clip != null || (available && listening == null);
            recordImage.color = clip != null ? RecordingColor : idleColor;
            if (clip == null)
                recordLabel.text = listening != null ? "..." : "Record";
            bool tagged = Reading?.Tone != null && !IsBusy;
            toneButton.gameObject.SetActive(tagged);
            if (tagged)
                toneLabel.text = $"sounds {Reading.Tone}   x";
        }
    }
}
