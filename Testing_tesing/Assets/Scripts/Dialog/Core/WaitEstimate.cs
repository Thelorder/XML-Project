using System;
using System.Globalization;
using System.Linq;

namespace Dialog
{
    // How long the coach still needs for a report. It writes its answer in small pieces, so after the first
    // ones the speed of this computer is known. How long it reads before that, and how many pieces an
    // answer has, is remembered from earlier reports.
    public class WaitEstimate
    {
        // Seconds the player still has to wait, and how much of the wait is over (0 to 1).
        public float Left { get; private set; }
        public float Progress { get; private set; }

        // Expected at first; the defaults were measured on a laptop with an RTX 5060.
        float reading = 6f;
        float perPiece = 0.025f;
        float pieces = 600f;
        float translating;

        // Fewer than these say little about the speed.
        const int FirstPieces = 20;
        // The number on the screen follows a new estimate over about this many seconds, so that it does not jump.
        const float Smoothing = 2f;

        readonly bool learned;
        readonly bool translates;
        readonly float started;
        float now;
        float writingSince = -1f;
        float translatingSince = -1f;
        int written;
        bool startedOver;

        // saved: what Learn returned after an earlier report, or empty. All times are seconds on one clock.
        public WaitEstimate(string saved, bool translates, float now)
        {
            this.translates = translates;
            started = this.now = now;
            float[] values = (saved ?? "").Split('|')
                .Select(s => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v >= 0f && v < 3600f ? v : -1f).ToArray();
            learned = values.Length == 4 && values.All(v => v >= 0f);
            if (learned)
            {
                reading = values[0];
                perPiece = values[1];
                pieces = values[2];
                translating = values[3];
            }
            Left = Expected();
        }

        public void Tick(float time)
        {
            float passed = Math.Max(0f, time - now);
            now = time;
            Left = Math.Max(0f, Left - passed);
            Left += (Expected() - Left) * Math.Min(1f, passed / Smoothing);
            float waited = now - started;
            // Never back, and never full before it really is finished.
            if (waited > 0f)
                Progress = Math.Max(Progress, Math.Min(0.97f, waited / (waited + Left)));
        }

        // count = pieces the coach has written so far.
        public void Wrote(int count)
        {
            // Its first answer was no good and it writes another one.
            if (count < written)
                startedOver = true;
            if (writingSince < 0f || count < written)
                writingSince = now;
            written = count;
        }

        // The coach is done; only the translation is missing.
        public void Translating() => translatingSince = now;

        // The report is there. Returns what to remember for the next one.
        public string Learn(bool usable)
        {
            float end = translatingSince >= 0f ? translatingSince : now;
            if (usable && !startedOver && written > FirstPieces)
            {
                reading = Mix(reading, writingSince - started);
                perPiece = Mix(perPiece, (end - writingSince) / written);
                pieces = Mix(pieces, written);
                if (translatingSince >= 0f)
                    translating = translating > 0f ? Mix(translating, now - translatingSince) : now - translatingSince;
            }
            else if (!learned)
                return "";
            return string.Join("|", new[] { reading, perPiece, pieces, translating }.Select(v => v.ToString("0.####", CultureInfo.InvariantCulture)));
        }

        // The first real measurement replaces the defaults; later ones are averaged.
        float Mix(float old, float measured) => learned ? (old + measured) / 2f : measured;

        float Expected()
        {
            float after = translates ? translating : 0f;
            if (translatingSince >= 0f)
                return Math.Max(0f, after - (now - translatingSince));
            if (writingSince < 0f)
                return Math.Max(0f, reading - (now - started)) + pieces * perPiece + after;
            float speed = written > FirstPieces ? (now - writingSince) / written : perPiece;
            return Math.Max(0f, pieces - written) * speed + after;
        }

        // For the screen: rounded, because it is only an estimate.
        public static string Describe(float seconds)
        {
            if (seconds > 90f)
                return Lang.F($"about {(int)Math.Round(seconds / 60f)} min left");
            return seconds > 5f ? Lang.F($"about {(int)Math.Ceiling(seconds / 5f) * 5} s left") : Lang.T("almost done...");
        }
    }
}
