using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // settings.xml <Setup>: what a player needs besides the game, and where it comes from. Sizes are in GB.
    public class SetupSettings
    {
        // Ollama's own installer for Windows.
        public string InstallerUrl;
        // Who must have signed the installer; anything else is never started.
        public string Publisher;
        public double DownloadSize;
        public double InstalledSize;
        public double ModelSize;
    }

    // What Ollama tells while it downloads a model (POST /api/pull): one line of JSON after the other. A model
    // is made of several files, and each line is about one of them.
    public class PullProgress
    {
        public const string Path = "/api/pull";

        readonly Dictionary<string, long> totals = new Dictionary<string, long>();
        readonly Dictionary<string, long> completed = new Dictionary<string, long>();

        public bool Succeeded { get; private set; }
        public string Error { get; private set; }
        // Bytes, over the files Ollama has mentioned so far.
        public long Total => totals.Values.Sum();
        public long Completed => completed.Values.Sum();

        public static string BuildRequest(string model)
        {
            return new JObject { ["model"] = model, ["stream"] = true }.ToString(Formatting.None);
        }

        public void Read(string line)
        {
            JObject o;
            try
            {
                o = JObject.Parse(line);
            }
            catch (JsonException)
            {
                return;
            }
            Error = (string)o["error"] ?? Error;
            Succeeded |= (string)o["status"] == "success";
            string file = (string)o["digest"];
            if (file == null)
                return;
            totals[file] = (long?)o["total"] ?? 0;
            completed[file] = (long?)o["completed"] ?? 0;
        }
    }

    // "About 12 minutes left", from how fast it went since the start.
    public class DownloadClock
    {
        // Before that the speed says little.
        const float FirstSeconds = 5f;

        readonly float started;
        double before = -1;

        public DownloadClock(float now)
        {
            started = now;
        }

        // Rounded up; 0 = not known yet.
        public int MinutesLeft(float now, double done, double total)
        {
            // An interrupted download goes on where it stopped: what was there already took no time now.
            if (before < 0 && done > 0)
                before = done;
            float seconds = now - started;
            if (before < 0 || done <= before || seconds < FirstSeconds)
                return 0;
            return (int)System.Math.Ceiling(System.Math.Max(0, total - done) / ((done - before) / seconds) / 60);
        }
    }
}
