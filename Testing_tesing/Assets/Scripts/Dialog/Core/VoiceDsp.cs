using System;

namespace Dialog
{
    // Pure-C# CPU audio processor for adding clear, distinct acoustic tonality to Kokoro-82M (or SAPI) PCM clips:
    //   1. Pitch shifting (±semitones) WITHOUT changing duration, using 4-point Catmull-Rom cubic resampling + WSOLA.
    //   2. 4-band biquad clarity & tone EQ:
    //        - 75 Hz Butterworth high-pass (cleans rumble so strong warmth boosts stay studio-clear, not muddy)
    //        - 220 Hz low-shelf warmth (warm chest resonance vs cool thin tone)
    //        - 3000 Hz presence peaking (forward crisp bite vs soft intimacy)
    //        - 7200 Hz high-shelf "air/brightness" (crisp sheen when bright, gentle sibilance roll-off when warm/soft)
    //   3. Volume scaling, soft-knee tanh limiter (prevents clipping), and micro-fades (prevents edge clicks).
    //
    // Engine-free (System.Math only) so it compiles in both Dialog.Core and Tools/DialogHarness.
    public static class VoiceDsp
    {
        struct Biquad
        {
            public double B0, B1, B2, A1, A2;
            public double Z1, Z2;

            public double Step(double x)
            {
                // Direct Form II Transposed for clean double-precision stability.
                double y = B0 * x + Z1;
                Z1 = B1 * x - A1 * y + Z2;
                Z2 = B2 * x - A2 * y;
                return y;
            }

            public static Biquad HighPass(double sampleRate, double freqHz, double q = 0.70710678)
            {
                double w0 = 2.0 * Math.PI * freqHz / sampleRate;
                double cos = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);

                double b0 = (1.0 + cos) / 2.0;
                double b1 = -(1.0 + cos);
                double b2 = (1.0 + cos) / 2.0;
                double a0 = 1.0 + alpha;
                double a1 = -2.0 * cos;
                double a2 = 1.0 - alpha;

                return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = a1 / a0, A2 = a2 / a0 };
            }

            public static Biquad LowShelf(double sampleRate, double freqHz, double gainDb, double slope = 0.85)
            {
                double a = Math.Pow(10.0, gainDb / 40.0);
                double w0 = 2.0 * Math.PI * freqHz / sampleRate;
                double cos = Math.Cos(w0);
                double sin = Math.Sin(w0);
                double alpha = sin / 2.0 * Math.Sqrt((a + 1.0 / a) * (1.0 / slope - 1.0) + 2.0);
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

                double b0 = a * ((a + 1.0) - (a - 1.0) * cos + twoSqrtAAlpha);
                double b1 = 2.0 * a * ((a - 1.0) - (a + 1.0) * cos);
                double b2 = a * ((a + 1.0) - (a - 1.0) * cos - twoSqrtAAlpha);
                double a0 = (a + 1.0) + (a - 1.0) * cos + twoSqrtAAlpha;
                double a1 = -2.0 * ((a - 1.0) + (a + 1.0) * cos);
                double a2 = (a + 1.0) + (a - 1.0) * cos - twoSqrtAAlpha;

                return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = a1 / a0, A2 = a2 / a0 };
            }

            public static Biquad HighShelf(double sampleRate, double freqHz, double gainDb, double slope = 0.85)
            {
                double a = Math.Pow(10.0, gainDb / 40.0);
                double w0 = 2.0 * Math.PI * freqHz / sampleRate;
                double cos = Math.Cos(w0);
                double sin = Math.Sin(w0);
                double alpha = sin / 2.0 * Math.Sqrt((a + 1.0 / a) * (1.0 / slope - 1.0) + 2.0);
                double twoSqrtAAlpha = 2.0 * Math.Sqrt(a) * alpha;

                double b0 = a * ((a + 1.0) + (a - 1.0) * cos + twoSqrtAAlpha);
                double b1 = -2.0 * a * ((a - 1.0) + (a + 1.0) * cos);
                double b2 = a * ((a + 1.0) + (a - 1.0) * cos - twoSqrtAAlpha);
                double a0 = (a + 1.0) - (a - 1.0) * cos + twoSqrtAAlpha;
                double a1 = 2.0 * ((a - 1.0) - (a + 1.0) * cos);
                double a2 = (a + 1.0) - (a - 1.0) * cos - twoSqrtAAlpha;

                return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = a1 / a0, A2 = a2 / a0 };
            }

            public static Biquad Peaking(double sampleRate, double freqHz, double gainDb, double q = 1.0)
            {
                double a = Math.Pow(10.0, gainDb / 40.0);
                double w0 = 2.0 * Math.PI * freqHz / sampleRate;
                double cos = Math.Cos(w0);
                double alpha = Math.Sin(w0) / (2.0 * q);

                double b0 = 1.0 + alpha * a;
                double b1 = -2.0 * cos;
                double b2 = 1.0 - alpha * a;
                double a0 = 1.0 + alpha / a;
                double a1 = -2.0 * cos;
                double a2 = 1.0 - alpha / a;

                return new Biquad { B0 = b0 / a0, B1 = b1 / a0, B2 = b2 / a0, A1 = a1 / a0, A2 = a2 / a0 };
            }
        }

        public static float[] Process(float[] samples, int sampleRate, float pitchSemitones, float warmthDb, float presenceDb, float volumeGain)
        {
            if (samples == null || samples.Length == 0)
                return samples;

            int sr = sampleRate > 0 ? sampleRate : 24000;
            bool usePitch = Math.Abs(pitchSemitones) >= 0.08f && samples.Length > sr / 10;
            float[] work;

            // 1. Duration-preserving pitch shift via 4-point Catmull-Rom cubic resample + WSOLA.
            if (usePitch)
            {
                float clampedSemi = Clamp(pitchSemitones, -3.5f, 3.5f);
                double pitchRatio = Math.Pow(2.0, clampedSemi / 12.0);
                float[] resampled = ResampleCubic(samples, pitchRatio);
                work = WsolaTimeStretch(resampled, samples.Length, sr);
            }
            else
            {
                work = new float[samples.Length];
                Array.Copy(samples, work, samples.Length);
            }

            // 2. 4-Band Clarity & Tone EQ.
            bool useLow = Math.Abs(warmthDb) >= 0.1f;
            bool usePresence = Math.Abs(presenceDb) >= 0.1f;

            // Air / brightness shelf: bright/crisp sheen vs soft/intimate roll-off.
            float highDb = 0f;
            if (presenceDb > 0f && warmthDb <= 1.5f)
                highDb = Clamp(0.45f * presenceDb, 0f, 3.0f);
            else if (warmthDb > 1.0f && presenceDb < 0f)
                highDb = Clamp(-0.65f * warmthDb, -4.5f, 0f);
            bool useHigh = Math.Abs(highDb) >= 0.1f;

            bool useHpf = usePitch || useLow || usePresence || useHigh;

            Biquad hpf = useHpf ? Biquad.HighPass(sr, 75.0, 0.70710678) : default(Biquad);
            Biquad low = useLow ? Biquad.LowShelf(sr, 220.0, Clamp(warmthDb, -7f, 7f), 0.85) : default(Biquad);
            Biquad mid = usePresence ? Biquad.Peaking(sr, 3000.0, Clamp(presenceDb, -7f, 7f), 1.0) : default(Biquad);
            Biquad high = useHigh ? Biquad.HighShelf(sr, 7200.0, highDb, 0.85) : default(Biquad);

            // 3. Volume gain + soft-knee tanh limiter + micro fades to avoid clicks.
            double gain = Math.Max(0.0, volumeGain);
            int fadeIn = Math.Min(work.Length / 4, Math.Max(1, sr * 4 / 1000));
            int fadeOut = Math.Min(work.Length / 4, Math.Max(1, sr * 8 / 1000));

            for (int i = 0; i < work.Length; i++)
            {
                double x = work[i];
                if (double.IsNaN(x) || double.IsInfinity(x))
                    x = 0.0;

                if (useHpf) x = hpf.Step(x);
                if (useLow) x = low.Step(x);
                if (usePresence) x = mid.Step(x);
                if (useHigh) x = high.Step(x);

                x *= gain;
                // Soft-knee limiter above 0.90 to keep loud EQ boosts warm rather than clipped.
                if (x > 0.90)
                    x = 0.90 + 0.10 * Math.Tanh((x - 0.90) / 0.10);
                else if (x < -0.90)
                    x = -0.90 + 0.10 * Math.Tanh((x + 0.90) / 0.10);

                if (i < fadeIn)
                    x *= (double)i / fadeIn;
                else if (i >= work.Length - fadeOut)
                    x *= (double)(work.Length - 1 - i) / fadeOut;

                work[i] = Clamp((float)x, -1f, 1f);
            }

            return work;
        }

        // 4-point Catmull-Rom cubic interpolation preserves high-frequency crispness during pitch shifts.
        static float[] ResampleCubic(float[] input, double step)
        {
            int inLen = input.Length;
            int outLen = Math.Max(1, (int)Math.Round(inLen / step));
            float[] output = new float[outLen];
            int last = inLen - 1;
            for (int i = 0; i < outLen; i++)
            {
                double pos = i * step;
                int idx = (int)pos;
                if (idx >= last)
                {
                    output[i] = input[last];
                    continue;
                }

                float t = (float)(pos - idx);
                float p0 = input[idx > 0 ? idx - 1 : 0];
                float p1 = input[idx];
                float p2 = input[idx + 1];
                float p3 = input[idx + 2 <= last ? idx + 2 : last];

                float a = -0.5f * p0 + 1.5f * p1 - 1.5f * p2 + 0.5f * p3;
                float b = p0 - 2.5f * p1 + 2.0f * p2 - 0.5f * p3;
                float c = -0.5f * p0 + 0.5f * p2;
                float d = p1;

                output[i] = ((a * t + b) * t + c) * t + d;
            }
            return output;
        }

        // Waveform Similarity Overlap-Add (WSOLA) stretches/compresses resampled audio back to targetLen
        // while aligning pitch periods via normalized cross-correlation so speech sounds natural.
        static float[] WsolaTimeStretch(float[] input, int targetLen, int sampleRate)
        {
            int inLen = input.Length;
            int frameLen = Math.Max(256, sampleRate * 28 / 1000);
            if ((frameLen & 1) == 1)
                frameLen++;
            int hopOut = frameLen / 2;
            int maxSearch = Math.Max(32, sampleRate * 6 / 1000);

            if (inLen < frameLen + maxSearch * 2)
                return ResampleCubic(input, (double)inLen / Math.Max(1, targetLen));

            // Hann analysis/synthesis window (sum of 50%-overlapped Hann windows == 1.0).
            float[] window = new float[frameLen];
            for (int i = 0; i < frameLen; i++)
                window[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / frameLen)));

            float[] output = new float[targetLen];
            float[] weightSum = new float[targetLen];
            double rate = (double)(inLen - frameLen) / Math.Max(1, targetLen - frameLen);

            int readPos = 0;
            int writePos = 0;
            while (writePos < targetLen)
            {
                int copyLen = Math.Min(frameLen, targetLen - writePos);
                if (readPos + copyLen > inLen)
                    readPos = Math.Max(0, inLen - copyLen);

                for (int i = 0; i < copyLen; i++)
                {
                    float w = window[i];
                    output[writePos + i] += input[readPos + i] * w;
                    weightSum[writePos + i] += w;
                }

                int nextWrite = writePos + hopOut;
                if (nextWrite >= targetLen)
                    break;

                int naturalPos = readPos + hopOut;
                int idealPos = (int)Math.Round(nextWrite * rate);
                int searchStart = Math.Max(0, idealPos - maxSearch);
                int searchEnd = Math.Min(inLen - frameLen, idealPos + maxSearch);

                int bestPos = ClampInt(idealPos, 0, inLen - frameLen);
                if (naturalPos >= 0 && naturalPos + hopOut <= inLen && searchEnd > searchStart)
                {
                    double bestScore = double.NegativeInfinity;
                    for (int cand = searchStart; cand <= searchEnd; cand += 2)
                    {
                        double corr = 0.0;
                        double normCand = 0.0;
                        for (int k = 0; k < hopOut; k += 2)
                        {
                            double a = input[naturalPos + k];
                            double b = input[cand + k];
                            corr += a * b;
                            normCand += b * b;
                        }
                        double score = corr / (Math.Sqrt(normCand) + 1e-6);
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestPos = cand;
                        }
                    }
                }

                readPos = bestPos;
                writePos = nextWrite;
            }

            for (int i = 0; i < targetLen; i++)
            {
                float w = weightSum[i];
                if (w > 1e-4f)
                    output[i] /= w;
            }
            return output;
        }

        static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        static int ClampInt(int v, int min, int max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
