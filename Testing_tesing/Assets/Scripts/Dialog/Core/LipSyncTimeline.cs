using System;
using System.Collections.Generic;

namespace Dialog
{
    // Target mouth shape weights (all in 0..1) plus normalized speech energy for
    // subtle conversational head emphasis.
    public struct VisemePose
    {
        public float Open;
        public float Wide;
        public float Round;
        public float Closed;
        public float Energy;

        public VisemePose(float open, float wide, float round, float closed, float energy)
        {
            Open = open;
            Wide = wide;
            Round = round;
            Closed = closed;
            Energy = energy;
        }

        public static readonly VisemePose Rest = new VisemePose(0f, 0f, 0f, 0f, 0f);

        public static VisemePose Lerp(VisemePose a, VisemePose b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return new VisemePose(
                a.Open + (b.Open - a.Open) * t,
                a.Wide + (b.Wide - a.Wide) * t,
                a.Round + (b.Round - a.Round) * t,
                a.Closed + (b.Closed - a.Closed) * t,
                a.Energy + (b.Energy - a.Energy) * t);
        }
    }

    // Raw viseme event captured from Windows SAPI5 (SPEI_VISEME).
    public struct SapiVisemeEvent
    {
        public float TimeSeconds;
        public int VisemeId;
        public float DurationSeconds;
    }

    // Time-indexed viseme curve for a single spoken clip (either SAPI5 visemes,
    // text-to-viseme aligned to PCM audio energy, or text-only pacing when muted).
    // Engine-free so it compiles in both Unity and Tools/DialogHarness.
    public sealed class LipSyncTimeline
    {
        struct Key
        {
            public float Time;
            public VisemePose Pose;
        }

        struct Token
        {
            public VisemePose Pose;
            public float Weight;
            public bool IsPause;
        }

        readonly List<Key> keys = new List<Key>();
        readonly float[] rmsEnvelope;
        readonly float rmsFrameSeconds;

        public float Duration { get; private set; }
        public bool HasKeys => keys.Count > 0;

        LipSyncTimeline(float[] rmsEnvelope, float rmsFrameSeconds, float duration)
        {
            this.rmsEnvelope = rmsEnvelope;
            this.rmsFrameSeconds = rmsFrameSeconds;
            Duration = duration;
        }

        // Builds a lip-sync curve for a synthesized audio clip, using native SAPI5 visemes
        // when the voice emitted them and falling back to PCM-aligned English text visemes.
        public static LipSyncTimeline BuildForClip(string spokenText, SapiVisemeEvent[] sapiVisemes, float[] pcmSamples, int sampleRate)
        {
            float duration = (pcmSamples != null && sampleRate > 0) ? (float)pcmSamples.Length / sampleRate : 0f;
            const float frameSec = 0.015f;
            float[] env = ComputeRmsEnvelope(pcmSamples, sampleRate, frameSec);

            if (sapiVisemes != null && sapiVisemes.Length >= 2)
                return FromSapiVisemes(sapiVisemes, env, frameSec, duration);

            return FromTextAndAudio(spokenText, env, frameSec, duration);
        }

        static LipSyncTimeline FromSapiVisemes(SapiVisemeEvent[] events, float[] env, float frameSec, float duration)
        {
            var timeline = new LipSyncTimeline(env, frameSec, duration);
            for (int i = 0; i < events.Length; i++)
            {
                float t = Clamp(events[i].TimeSeconds, 0f, duration);
                VisemePose pose = MapSapiViseme(events[i].VisemeId);
                timeline.keys.Add(new Key { Time = t, Pose = pose });
            }
            if (timeline.keys.Count > 0 && timeline.keys[timeline.keys.Count - 1].Time < duration)
                timeline.keys.Add(new Key { Time = duration, Pose = VisemePose.Rest });
            return timeline;
        }

        static LipSyncTimeline FromTextAndAudio(string spokenText, float[] env, float frameSec, float duration)
        {
            var timeline = new LipSyncTimeline(env, frameSec, duration);
            if (duration <= 0.01f)
                return timeline;

            List<Token> tokens = TokenizeText(spokenText);
            if (tokens.Count == 0)
            {
                // Audio with no text tokens: drive jaw purely from audio energy.
                timeline.keys.Add(new Key { Time = 0f, Pose = new VisemePose(0.55f, 0.15f, 0f, 0f, 0.7f) });
                timeline.keys.Add(new Key { Time = duration, Pose = VisemePose.Rest });
                return timeline;
            }

            // Detect real voiced span in the PCM audio so leading/trailing silence stays closed.
            float activeStart = 0f;
            float activeEnd = duration;
            if (env != null && env.Length > 0)
            {
                int first = -1;
                int last = -1;
                for (int i = 0; i < env.Length; i++)
                {
                    if (env[i] > 0.08f)
                    {
                        if (first < 0) first = i;
                        last = i;
                    }
                }
                if (first >= 0 && last >= first)
                {
                    activeStart = Math.Max(0f, first * frameSec - 0.02f);
                    activeEnd = Math.Min(duration, (last + 1) * frameSec + 0.03f);
                }
            }

            float activeSpan = Math.Max(0.05f, activeEnd - activeStart);
            float totalWeight = 0f;
            for (int i = 0; i < tokens.Count; i++)
                totalWeight += tokens[i].Weight;
            if (totalWeight <= 0f)
                totalWeight = 1f;

            if (activeStart > 0.01f)
                timeline.keys.Add(new Key { Time = 0f, Pose = VisemePose.Rest });

            float cursor = activeStart;
            for (int i = 0; i < tokens.Count; i++)
            {
                float slice = activeSpan * (tokens[i].Weight / totalWeight);
                float mid = cursor + slice * 0.35f;
                timeline.keys.Add(new Key { Time = mid, Pose = tokens[i].Pose });
                cursor += slice;
            }

            timeline.keys.Add(new Key { Time = Math.Min(duration, activeEnd + 0.04f), Pose = VisemePose.Rest });
            return timeline;
        }

        // Samples the smoothed mouth pose at playback time (in seconds).
        public VisemePose Sample(float timeSeconds)
        {
            if (keys.Count == 0 || timeSeconds < 0f || timeSeconds > Duration + 0.05f)
                return VisemePose.Rest;

            VisemePose basePose = SampleKeys(timeSeconds);
            if (rmsEnvelope == null || rmsEnvelope.Length == 0)
                return basePose;

            float env = SampleEnvelope(timeSeconds);
            // Smoothly gate the mouth by real audio energy so silences between words close
            // cleanly while bilabial closures (M/B/P) keep their lip press right before release.
            float voiceGate = SmoothStep(0.04f, 0.22f, env);
            float ampBoost = 0.55f + 0.60f * Clamp(env, 0f, 1f);

            return new VisemePose(
                Clamp(basePose.Open * voiceGate * ampBoost, 0f, 1f),
                Clamp(basePose.Wide * voiceGate, 0f, 1f),
                Clamp(basePose.Round * voiceGate, 0f, 1f),
                Clamp(basePose.Closed * Math.Max(voiceGate, 0.35f * basePose.Closed), 0f, 1f),
                Clamp(env, 0f, 1f));
        }

        VisemePose SampleKeys(float timeSeconds)
        {
            if (timeSeconds <= keys[0].Time)
                return keys[0].Pose;
            int last = keys.Count - 1;
            if (timeSeconds >= keys[last].Time)
                return keys[last].Pose;

            // Binary search for the interval containing timeSeconds.
            int lo = 0;
            int hi = last;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (keys[mid].Time <= timeSeconds) lo = mid;
                else hi = mid;
            }

            Key a = keys[lo];
            Key b = keys[hi];
            float span = b.Time - a.Time;
            float t = span > 0.0001f ? (timeSeconds - a.Time) / span : 0f;
            // Smoothstep eases coarticulation between adjacent visemes.
            t = t * t * (3f - 2f * t);
            return VisemePose.Lerp(a.Pose, b.Pose, t);
        }

        float SampleEnvelope(float timeSeconds)
        {
            float fIdx = timeSeconds / rmsFrameSeconds;
            int i0 = (int)Math.Floor(fIdx);
            if (i0 < 0) return rmsEnvelope[0];
            if (i0 >= rmsEnvelope.Length - 1) return rmsEnvelope[rmsEnvelope.Length - 1];
            float frac = fIdx - i0;
            return rmsEnvelope[i0] + (rmsEnvelope[i0 + 1] - rmsEnvelope[i0]) * frac;
        }

        // Maps Microsoft SAPI5 viseme IDs (0..21) to our 4 orthogonal mouth blendshapes.
        public static VisemePose MapSapiViseme(int visemeId)
        {
            switch (visemeId)
            {
                case 0:  return VisemePose.Rest;                                       // silence
                case 1:  return new VisemePose(0.70f, 0.15f, 0.00f, 0.00f, 0.78f);     // ae, ax, ah
                case 2:  return new VisemePose(0.92f, 0.08f, 0.05f, 0.00f, 0.95f);     // aa
                case 3:  return new VisemePose(0.68f, 0.00f, 0.62f, 0.00f, 0.82f);     // ao
                case 4:  return new VisemePose(0.50f, 0.35f, 0.00f, 0.00f, 0.68f);     // ey, eh, uh
                case 5:  return new VisemePose(0.40f, 0.08f, 0.42f, 0.00f, 0.60f);     // er
                case 6:  return new VisemePose(0.24f, 0.88f, 0.00f, 0.00f, 0.65f);     // y, iy, ih, ix
                case 7:  return new VisemePose(0.22f, 0.00f, 0.95f, 0.00f, 0.65f);     // w, uw
                case 8:  return new VisemePose(0.58f, 0.00f, 0.80f, 0.00f, 0.80f);     // ow
                case 9:  return new VisemePose(0.80f, 0.00f, 0.42f, 0.00f, 0.88f);     // aw
                case 10: return new VisemePose(0.52f, 0.15f, 0.62f, 0.00f, 0.75f);     // oy
                case 11: return new VisemePose(0.75f, 0.25f, 0.00f, 0.00f, 0.82f);     // ay
                case 12: return new VisemePose(0.32f, 0.15f, 0.00f, 0.00f, 0.42f);     // h
                case 13: return new VisemePose(0.28f, 0.00f, 0.55f, 0.00f, 0.48f);     // r
                case 14: return new VisemePose(0.34f, 0.25f, 0.00f, 0.00f, 0.45f);     // l
                case 15: return new VisemePose(0.18f, 0.62f, 0.00f, 0.00f, 0.45f);     // s, z
                case 16: return new VisemePose(0.26f, 0.00f, 0.65f, 0.00f, 0.52f);     // sh, ch, jh, zh
                case 17: return new VisemePose(0.26f, 0.30f, 0.00f, 0.15f, 0.42f);     // th, dh
                case 18: return new VisemePose(0.10f, 0.15f, 0.00f, 0.62f, 0.38f);     // f, v
                case 19: return new VisemePose(0.25f, 0.36f, 0.00f, 0.00f, 0.42f);     // d, t, n
                case 20: return new VisemePose(0.38f, 0.18f, 0.00f, 0.00f, 0.48f);     // k, g, ng
                case 21: return new VisemePose(0.00f, 0.00f, 0.00f, 0.88f, 0.25f);     // p, b, m
                default: return new VisemePose(0.35f, 0.15f, 0.00f, 0.00f, 0.45f);
            }
        }

        // Converts English text into a sequence of weighted viseme tokens for lip-sync.
        static List<Token> TokenizeText(string text)
        {
            var tokens = new List<Token>();
            if (string.IsNullOrWhiteSpace(text))
                return tokens;

            string s = text.ToLowerInvariant();
            int n = s.Length;
            int i = 0;

            while (i < n)
            {
                char c = s[i];

                // Whitespace & punctuation create natural micro-pauses between words and clauses.
                if (char.IsWhiteSpace(c))
                {
                    if (tokens.Count > 0 && !tokens[tokens.Count - 1].IsPause)
                        tokens.Add(new Token { Pose = new VisemePose(0.06f, 0f, 0f, 0f, 0.08f), Weight = 0.45f, IsPause = true });
                    i++;
                    continue;
                }
                if (c == ',' || c == ';' || c == ':' || c == '-' || c == '—')
                {
                    tokens.Add(new Token { Pose = VisemePose.Rest, Weight = 1.6f, IsPause = true });
                    i++;
                    continue;
                }
                if (c == '.' || c == '!' || c == '?')
                {
                    tokens.Add(new Token { Pose = VisemePose.Rest, Weight = 2.6f, IsPause = true });
                    while (i < n && (s[i] == '.' || s[i] == '!' || s[i] == '?')) i++;
                    continue;
                }
                if (!char.IsLetter(c))
                {
                    i++;
                    continue;
                }

                char next = (i + 1 < n) ? s[i + 1] : '\0';
                bool endOfWord = (i + 1 >= n) || !char.IsLetter(next);

                // Digraphs first.
                if (c == 't' && next == 'h')
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(17), Weight = 0.85f });
                    i += 2; continue;
                }
                if ((c == 's' || c == 'c') && next == 'h')
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(16), Weight = 0.9f });
                    i += 2; continue;
                }
                if (c == 'p' && next == 'h')
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(18), Weight = 0.85f });
                    i += 2; continue;
                }
                if (c == 'w' && next == 'h')
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(7), Weight = 0.9f });
                    i += 2; continue;
                }
                if (c == 'o' && next == 'o')
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(7), Weight = 1.45f });
                    i += 2; continue;
                }
                if ((c == 'e' && (next == 'e' || next == 'a')) || (c == 'i' && next == 'e'))
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(6), Weight = 1.45f });
                    i += 2; continue;
                }
                if (c == 'o' && (next == 'u' || next == 'w'))
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(9), Weight = 1.45f });
                    i += 2; continue;
                }
                if (c == 'a' && (next == 'u' || next == 'w'))
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(3), Weight = 1.45f });
                    i += 2; continue;
                }
                if (c == 'a' && (next == 'i' || next == 'y'))
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(4), Weight = 1.35f });
                    i += 2; continue;
                }
                if (c == 'o' && (next == 'i' || next == 'y'))
                {
                    tokens.Add(new Token { Pose = MapSapiViseme(10), Weight = 1.4f });
                    i += 2; continue;
                }

                // Skip silent trailing 'e' on multi-letter words (like "make", "time", "come").
                if (c == 'e' && endOfWord && i > 1 && char.IsLetter(s[i - 1]) && !IsVowel(s[i - 1]))
                {
                    i++;
                    continue;
                }

                // Collapse doubled consonants ("ll", "tt", "ss", "mm") into a single slightly longer viseme.
                float doubleBoost = 1f;
                if (next == c && !IsVowel(c))
                {
                    doubleBoost = 1.2f;
                    i++;
                }

                switch (c)
                {
                    case 'a':
                        tokens.Add(new Token { Pose = MapSapiViseme(2), Weight = 1.35f });
                        break;
                    case 'e':
                        tokens.Add(new Token { Pose = MapSapiViseme(4), Weight = 1.25f });
                        break;
                    case 'i':
                        tokens.Add(new Token { Pose = MapSapiViseme(6), Weight = 1.25f });
                        break;
                    case 'o':
                        tokens.Add(new Token { Pose = MapSapiViseme(8), Weight = 1.35f });
                        break;
                    case 'u':
                        tokens.Add(new Token { Pose = MapSapiViseme(7), Weight = 1.30f });
                        break;
                    case 'y':
                        tokens.Add(new Token { Pose = MapSapiViseme(6), Weight = 1.10f });
                        break;
                    case 'm':
                    case 'b':
                    case 'p':
                        tokens.Add(new Token { Pose = MapSapiViseme(21), Weight = 0.85f * doubleBoost });
                        break;
                    case 'f':
                    case 'v':
                        tokens.Add(new Token { Pose = MapSapiViseme(18), Weight = 0.80f * doubleBoost });
                        break;
                    case 'w':
                    case 'q':
                        tokens.Add(new Token { Pose = MapSapiViseme(7), Weight = 0.90f * doubleBoost });
                        break;
                    case 'r':
                        tokens.Add(new Token { Pose = MapSapiViseme(13), Weight = 0.80f * doubleBoost });
                        break;
                    case 'l':
                        tokens.Add(new Token { Pose = MapSapiViseme(14), Weight = 0.80f * doubleBoost });
                        break;
                    case 's':
                    case 'z':
                    case 'x':
                        tokens.Add(new Token { Pose = MapSapiViseme(15), Weight = 0.85f * doubleBoost });
                        break;
                    case 'j':
                        tokens.Add(new Token { Pose = MapSapiViseme(16), Weight = 0.85f * doubleBoost });
                        break;
                    case 't':
                    case 'd':
                    case 'n':
                        tokens.Add(new Token { Pose = MapSapiViseme(19), Weight = 0.75f * doubleBoost });
                        break;
                    case 'k':
                    case 'g':
                    case 'c':
                        tokens.Add(new Token { Pose = MapSapiViseme(20), Weight = 0.78f * doubleBoost });
                        break;
                    case 'h':
                        tokens.Add(new Token { Pose = MapSapiViseme(12), Weight = 0.65f });
                        break;
                }
                i++;
            }

            return tokens;
        }

        static bool IsVowel(char c)
        {
            return c == 'a' || c == 'e' || c == 'i' || c == 'o' || c == 'u' || c == 'y';
        }

        static float[] ComputeRmsEnvelope(float[] samples, int sampleRate, float frameSeconds)
        {
            if (samples == null || samples.Length == 0 || sampleRate <= 0)
                return null;

            int frameLen = Math.Max(1, (int)Math.Round(sampleRate * frameSeconds));
            int count = (samples.Length + frameLen - 1) / frameLen;
            float[] env = new float[count];
            float peak = 0.0001f;

            for (int f = 0; f < count; f++)
            {
                int start = f * frameLen;
                int end = Math.Min(samples.Length, start + frameLen);
                double sumSq = 0.0;
                for (int i = start; i < end; i++)
                {
                    float s = samples[i];
                    sumSq += s * s;
                }
                float rms = (float)Math.Sqrt(sumSq / Math.Max(1, end - start));
                env[f] = rms;
                if (rms > peak) peak = rms;
            }

            // Normalize relative to a sensible speech peak (with floor so quiet whispers don't explode).
            float norm = Math.Max(peak * 0.82f, 0.04f);
            for (int f = 0; f < count; f++)
            {
                // Mild compression curve makes conversational syllables punchy and clear.
                float v = Clamp(env[f] / norm, 0f, 1f);
                env[f] = (float)Math.Pow(v, 0.65);
            }
            return env;
        }

        // Text-only fallback driver for when TTS is muted or unavailable: paces through
        // spoken words at natural reading/speaking cadence as they arrive.
        public sealed class TextStreamDriver
        {
            const float UnitDurationSeconds = 0.068f; // ~14-15 phonemes/sec conversational pace

            readonly List<Key> keys = new List<Key>();
            float cursorTime;
            float endTime;

            public bool IsSpeaking(float now) => keys.Count > 0 && now < endTime;

            public void Reset()
            {
                keys.Clear();
                cursorTime = 0f;
                endTime = 0f;
            }

            public void AppendSpoken(string spokenText, float now)
            {
                List<Token> tokens = TokenizeText(spokenText);
                if (tokens.Count == 0)
                    return;

                if (keys.Count == 0 || now >= endTime)
                {
                    keys.Clear();
                    cursorTime = now;
                    keys.Add(new Key { Time = cursorTime, Pose = VisemePose.Rest });
                }
                else
                {
                    // Remove trailing Rest key so the new words join seamlessly.
                    if (keys.Count > 1 && keys[keys.Count - 1].Pose.Energy <= 0.001f && keys[keys.Count - 1].Time >= endTime - 0.001f)
                        keys.RemoveAt(keys.Count - 1);
                }

                for (int i = 0; i < tokens.Count; i++)
                {
                    float dur = tokens[i].Weight * UnitDurationSeconds;
                    keys.Add(new Key { Time = cursorTime + dur * 0.4f, Pose = tokens[i].Pose });
                    cursorTime += dur;
                }

                endTime = cursorTime + 0.08f;
                keys.Add(new Key { Time = endTime, Pose = VisemePose.Rest });
            }

            public VisemePose Sample(float now)
            {
                if (keys.Count == 0 || now <= keys[0].Time || now >= endTime)
                    return VisemePose.Rest;

                int lo = 0;
                int hi = keys.Count - 1;
                while (lo + 1 < hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (keys[mid].Time <= now) lo = mid;
                    else hi = mid;
                }

                Key a = keys[lo];
                Key b = keys[hi];
                float span = b.Time - a.Time;
                float t = span > 0.0001f ? (now - a.Time) / span : 0f;
                t = t * t * (3f - 2f * t);
                return VisemePose.Lerp(a.Pose, b.Pose, t);
            }
        }

        static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }
    }
}
