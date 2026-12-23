using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Dialog.Testing
{
    // Listens to a folder of WAV files the way the game does. "normal*.wav" is the player's normal
    // voice; every other file is named after the tone it was spoken in: nervous_1.wav, sad_im_fine.wav.
    public class SpeechRunner
    {
        readonly GameData data;
        readonly SpeechListener listener;
        readonly Action<string> log;

        public SpeechRunner(GameData data, ILlmClient client, Action<string> log)
        {
            this.data = data;
            this.log = log;
            listener = new SpeechListener(client, data.Settings.Microphone.Role, data.Analysis.Voice);
        }

        // onDone(recordings whose tone the model heard correctly, recordings)
        public void Run(string folder, Action<int, int> onDone)
        {
            List<string> files = Directory.GetFiles(folder, "*.wav").OrderBy(f => !IsNormal(f)).ThenBy(f => f).ToList();
            VoiceMeasure normal = null;
            int right = 0, used = 0, wrong = 0, total = files.Count(f => !IsNormal(f));

            void Next(int i)
            {
                if (i >= files.Count)
                {
                    log($"Model heard the intended tone: {right}/{total}. Used by the game: {used} right, {wrong} wrong.");
                    onDone(right, total);
                    return;
                }
                string name = Path.GetFileNameWithoutExtension(files[i]);
                var clock = Stopwatch.StartNew();
                float[] samples = VoiceMeter.FromWav(File.ReadAllBytes(files[i]), out int rate);
                VoiceMeasure measure = VoiceMeter.Measure(samples, rate);
                long measuring = clock.ElapsedMilliseconds;
                if (measure == null)
                {
                    log($"{name}: nobody speaks");
                    Next(i + 1);
                    return;
                }
                clock.Restart();
                listener.Listen(VoiceMeter.ToWav(VoiceMeter.Resample(samples, rate, VoiceMeter.Rate), VoiceMeter.Rate), (text, tone) =>
                {
                    measure.ReadText(text);
                    if (!measure.TextFits)
                    {
                        log(FormattableString.Invariant($"{name}: made up, {measure.Speed:0} syllables/s: \"{text}\""));
                        Next(i + 1);
                        return;
                    }
                    var reading = new VoiceReading { Text = text, Heard = tone, Measure = measure };
                    if (IsNormal(files[i]))
                        normal = normal ?? measure;
                    if (normal != null)
                        reading.Change = new VoiceChange(measure, normal);
                    data.Analysis.Voice.Judge(reading);
                    if (!IsNormal(files[i]))
                    {
                        string wanted = name.Split('_')[0];
                        right += tone == wanted ? 1 : 0;
                        used += reading.Tone == wanted ? 1 : 0;
                        wrong += reading.Tone != null && reading.Tone != wanted ? 1 : 0;
                    }
                    log(FormattableString.Invariant($"{name,-24} heard {tone,-9} -> {reading.Tone ?? "-",-9} ({reading.Why})"));
                    log(FormattableString.Invariant($"        \"{text}\"  {clock.ElapsedMilliseconds} ms, measured in {measuring} ms"));
                    log(FormattableString.Invariant($"        {measure.Pitch:0} Hz, {measure.Volume:0} dB, {measure.Speed:0.0} syllables/s, {measure.SecondsPerBreak:0.0} s per break, melody {measure.Melody:0.0}; {reading.Change}"));
                    Next(i + 1);
                }, error =>
                {
                    log($"{name}: {error}");
                    Next(i + 1);
                });
            }
            Next(0);
        }

        static bool IsNormal(string file) => Path.GetFileName(file).StartsWith("normal", StringComparison.OrdinalIgnoreCase);
    }
}
