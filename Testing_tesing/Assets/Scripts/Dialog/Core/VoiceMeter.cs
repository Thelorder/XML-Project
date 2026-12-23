using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Dialog
{
    // What can be measured in one recording, without any model. Only meaningful next to the
    // same player's normal voice (VoiceChange): some people are simply loud or fast.
    public class VoiceMeasure
    {
        // From the first to the last spoken sound.
        public float Seconds;
        // The part of it that is silence; gaps within a word are not counted.
        public float PauseSeconds;
        public float Pitch;   // median, Hz; 0 = no voiced sound found
        public float Melody;  // how far the pitch moves up and down, in semitones
        public float Volume;  // dB, always negative

        // These two need the words, see ReadText.
        public float Speed;   // syllables per second, pauses left out
        public float Breaks;  // places where everybody pauses: 1 for the end of a sentence, 0.5 for a comma
        public float SecondsPerBreak => PauseSeconds / Math.Max(1f, Breaks);
        // Nobody speaks faster than this. Given a short noise, the model sometimes makes up a whole sentence.
        public bool TextFits => Speed <= 12f;

        public void ReadText(string text)
        {
            float speaking = Seconds - PauseSeconds;
            Speed = speaking > 0 ? VoiceMeter.Syllables(text) / speaking : 0;
            string inside = (text ?? "").TrimEnd(' ', '.', '!', '?', ',');
            Breaks = Regex.Matches(inside, @"[.!?]+(\s|$)").Count + 0.5f * Regex.Matches(inside, @"[,;:](\s|$)").Count;
        }
    }

    // One recording compared with the player's normal voice.
    public class VoiceChange
    {
        public float Pitch;   // semitones higher (+) or lower (-)
        public float Volume;  // dB louder or softer
        public float Speed;   // 1.2 = 20% faster
        public float Pauses;  // hesitation: % of the time spent on longer pauses than usual
        public float Melody;  // 0.7 = 30% more monotonous

        public VoiceChange() { }

        public VoiceChange(VoiceMeasure now, VoiceMeasure normal)
        {
            Pitch = now.Pitch > 0 && normal.Pitch > 0 ? 12f * (float)Math.Log(now.Pitch / normal.Pitch, 2) : 0;
            Volume = now.Volume - normal.Volume;
            Speed = Ratio(now.Speed, normal.Speed);
            Pauses = now.Seconds > 0 ? 100f * (now.PauseSeconds - now.Breaks * normal.SecondsPerBreak) / now.Seconds : 0;
            Melody = Ratio(now.Melody, normal.Melody);
        }

        static float Ratio(float now, float normal) => now > 0 && normal > 0 ? now / normal : 1f;

        // measure = the names used in analysis.xml.
        public float Get(string measure)
        {
            switch (measure)
            {
                case "pitch": return Pitch;
                case "volume": return Volume;
                case "speed": return Speed;
                case "pauses": return Pauses;
                case "melody": return Melody;
                default: throw new ArgumentException("Unknown voice measure " + measure);
            }
        }

        public override string ToString()
        {
            return FormattableString.Invariant($"pitch {Pitch:+0.0;-0.0;0.0}, volume {Volume:+0;-0;0} dB, speed x{Speed:0.0}, pauses {Pauses:+0;-0;0}%, melody x{Melody:0.0}");
        }
    }

    // Plain signal processing over mono samples (-1..1), plus reading and writing WAV.
    public static class VoiceMeter
    {
        public const int Rate = 16000; // what Gemma listens to

        const int PitchRate = 8000;
        const float FrameSeconds = 0.04f;
        const float StepSeconds = 0.02f;
        const float ShortestPause = 0.2f;
        const float LowestPitch = 70f;
        const float HighestPitch = 400f;
        // How alike two neighbouring waves must be to count as a voiced sound.
        const double VoicedAbove = 0.6;

        // null when nobody seems to be speaking.
        public static VoiceMeasure Measure(float[] samples, int rate)
        {
            float[] s = Resample(samples, rate, PitchRate);
            int frame = (int)(FrameSeconds * PitchRate), step = (int)(StepSeconds * PitchRate);
            int count = s.Length < frame ? 0 : (s.Length - frame) / step + 1;
            if (count == 0)
                return null;

            var db = new float[count];
            for (int f = 0; f < count; f++)
                db[f] = Decibels(s, f * step, frame);

            // Speech = clearly above the background noise, but never stricter than 12 dB below the loudest parts.
            float quiet = Percentile(db, 0.1f), loud = Percentile(db, 0.95f);
            float threshold = Math.Min(Math.Max(quiet + 10f, loud - 30f), loud - 12f);
            List<int> speech = Enumerable.Range(0, count).Where(f => db[f] >= threshold && db[f] > -60f).ToList();
            // Constant noise has no loud and quiet parts.
            if (speech.Count * StepSeconds < 0.25f || loud - quiet < 6f && loud < -45f)
                return null;

            int frames = speech[speech.Count - 1] - speech[0] + 1;
            var result = new VoiceMeasure
            {
                Seconds = frames * StepSeconds,
                PauseSeconds = speech.Zip(speech.Skip(1), (a, b) => (b - a - 1) * StepSeconds).Where(gap => gap >= ShortestPause).Sum(),
                Volume = 10f * (float)Math.Log10(speech.Average(f => Math.Pow(10, db[f] / 10))),
            };

            float[] pitches = speech.Select(f => Pitch(s, f * step, frame)).Where(p => p > 0).ToArray();
            if (pitches.Length >= 5)
            {
                result.Pitch = Percentile(pitches, 0.5f);
                // Without the outermost values: a single misread sound would decide it.
                result.Melody = 12f * (float)Math.Log(Percentile(pitches, 0.9f) / Percentile(pitches, 0.1f), 2);
            }
            return result;
        }

        // Finds the distance after which the wave repeats itself. 0 = no voiced sound.
        static float Pitch(float[] s, int start, int length)
        {
            int shortest = (int)(PitchRate / HighestPitch), longest = (int)(PitchRate / LowestPitch);
            if (start + length + longest + 1 >= s.Length)
                return 0;

            var likeness = new double[longest + 2];
            double best = 0;
            for (int lag = shortest - 1; lag <= longest + 1; lag++)
            {
                double both = 0, first = 0, second = 0;
                for (int i = start; i < start + length; i++)
                {
                    both += s[i] * s[i + lag];
                    first += s[i] * s[i];
                    second += s[i + lag] * s[i + lag];
                }
                likeness[lag] = first > 0 && second > 0 ? both / Math.Sqrt(first * second) : 0;
                if (lag >= shortest && lag <= longest)
                    best = Math.Max(best, likeness[lag]);
            }
            if (best < VoicedAbove)
                return 0;

            // Two or three waves together also look alike: take the shortest good distance.
            for (int lag = shortest; lag <= longest; lag++)
            {
                double a = likeness[lag - 1], b = likeness[lag], c = likeness[lag + 1];
                if (b < 0.9 * best || b < a || b < c)
                    continue;
                double curve = a - 2 * b + c;
                double shift = curve < 0 ? 0.5 * (a - c) / curve : 0;
                return (float)(PitchRate / (lag + shift));
            }
            return 0;
        }

        static float Decibels(float[] s, int start, int length)
        {
            double sum = 0;
            for (int i = start; i < start + length; i++)
                sum += s[i] * s[i];
            return (float)Math.Max(-90, 10 * Math.Log10(sum / length + 1e-12));
        }

        static float Percentile(float[] values, float share)
        {
            float[] sorted = values.OrderBy(v => v).ToArray();
            return sorted[(int)Math.Round(share * (sorted.Length - 1))];
        }

        public static float[] Resample(float[] s, int from, int to)
        {
            if (from == to)
                return s;
            double step = (double)from / to;
            var result = new float[(int)(s.Length / step)];
            for (int i = 0; i < result.Length; i++)
            {
                double at = i * step;
                int first = (int)at;
                if (step > 1)
                {
                    // Averaging keeps high sounds from turning into false low ones.
                    int last = Math.Min(s.Length, Math.Max(first + 1, (int)(at + step)));
                    float sum = 0;
                    for (int j = first; j < last; j++)
                        sum += s[j];
                    result[i] = sum / (last - first);
                }
                else
                {
                    float part = (float)(at - first);
                    result[i] = s[first] * (1 - part) + s[Math.Min(first + 1, s.Length - 1)] * part;
                }
            }
            return result;
        }

        public static string[] Words(string text)
        {
            return Regex.Matches((text ?? "").ToLowerInvariant(), @"[\p{L}\p{N}']+").Cast<Match>().Select(m => m.Value).ToArray();
        }

        // Rough, but the same for every recording: groups of vowels, at least one per word.
        public static int Syllables(string text)
        {
            // "20" is twenty: about one syllable per digit.
            return Words(text).Sum(w => char.IsDigit(w[0]) ? w.Length : Math.Max(1, Regex.Matches(w, "[aeiouy]+").Count - (w.Length > 3 && w.EndsWith("e") && !w.EndsWith("le") ? 1 : 0)));
        }

        // ---------- WAV (16 bit, mono) ----------

        public static byte[] ToWav(float[] samples, int rate)
        {
            var stream = new MemoryStream(44 + samples.Length * 2);
            var w = new BinaryWriter(stream);
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + samples.Length * 2);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16);
            w.Write((short)1); // PCM
            w.Write((short)1); // mono
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(samples.Length * 2);
            foreach (float s in samples)
                w.Write((short)(Math.Max(-1f, Math.Min(1f, s)) * short.MaxValue));
            w.Flush();
            return stream.ToArray();
        }

        // For the tests; several channels are mixed into one.
        public static float[] FromWav(byte[] wav, out int rate)
        {
            rate = 0;
            int channels = 1, bits = 16;
            for (int at = 12; at + 8 <= wav.Length;)
            {
                string id = Encoding.ASCII.GetString(wav, at, 4);
                int size = Math.Min(BitConverter.ToInt32(wav, at + 4), wav.Length - at - 8);
                at += 8;
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(wav, at + 2);
                    rate = BitConverter.ToInt32(wav, at + 4);
                    bits = BitConverter.ToInt16(wav, at + 14);
                }
                else if (id == "data")
                {
                    if (bits != 16)
                        throw new InvalidDataException($"Only 16 bit WAV files can be read, this one has {bits}.");
                    var samples = new float[size / 2 / channels];
                    for (int i = 0; i < samples.Length; i++)
                    {
                        for (int c = 0; c < channels; c++)
                            samples[i] += BitConverter.ToInt16(wav, at + (i * channels + c) * 2) / 32768f / channels;
                    }
                    return samples;
                }
                at += size + size % 2;
            }
            throw new InvalidDataException("No sound found in this WAV file.");
        }
    }
}
