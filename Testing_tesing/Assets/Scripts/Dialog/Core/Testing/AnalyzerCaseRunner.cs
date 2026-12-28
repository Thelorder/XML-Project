using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Xml.Linq;

namespace Dialog.Testing
{
    // Runs analyzer-cases.xml: each <Case> is a short conversation whose last player line
    // (<Judge>) must get the expected labels (expect="..."), must not get others (forbid="..."),
    // and optionally a given boundary, cue or trigger result. Prints accuracy per behaviour.
    // technique="give_space" = the player is practising this and the line uses it; uses="false" = it does not.
    //
    // Callback-driven (no blocking waits), so it runs in the Unity Editor's main thread as well
    // as in the console harness.
    public class AnalyzerCaseRunner
    {
        readonly GameData data;
        readonly ILlmClient client;
        readonly Action<string> log;

        public AnalyzerCaseRunner(GameData data, ILlmClient client, Action<string> log)
        {
            this.data = data;
            this.client = client;
            this.log = log;
        }

        // onDone(passed, total)
        public void Run(XElement root, Action<int, int> onDone)
        {
            CharacterDefinition character = data.FindCharacter((string)root.Attribute("character"));
            if (character == null)
            {
                log($"Unknown character '{(string)root.Attribute("character")}'.");
                onDone(0, 0);
                return;
            }
            List<XElement> cases = root.Elements("Case").ToList();
            var stats = new Stats();
            RunCase(character, cases, 0, stats, () =>
            {
                PrintSummary(stats);
                onDone(stats.Passed, cases.Count);
            });
        }

        class Stats
        {
            public int Passed, Labels, Unverified;
            public Dictionary<string, int> ExpectedHits = new Dictionary<string, int>();
            public Dictionary<string, int> ExpectedTotal = new Dictionary<string, int>();
            public Dictionary<string, int> FalsePositives = new Dictionary<string, int>();
        }

        void RunCase(CharacterDefinition standard, List<XElement> cases, int index, Stats stats, Action done)
        {
            if (index >= cases.Count)
            {
                done();
                return;
            }
            XElement c = cases[index];
            // A case may name its own character; the others use the one of the whole file.
            CharacterDefinition character = data.FindCharacter((string)c.Attribute("character")) ?? standard;
            TechniqueDefinition technique = data.Analysis.FindTechnique((string)c.Attribute("technique"));
            var analyzer = new TurnAnalyzer(client, data.Settings.Analyzer, character, data.Analysis) { Technique = technique };
            var transcript = new List<ChatMessage>();
            foreach (XElement line in c.Elements().Where(e => e.Name != "Judge"))
                transcript.Add(new ChatMessage(line.Name == "Npc" ? "assistant" : "user", line.Value.Trim()));
            // No context = the opening reply to the greeting (turn 1, where the word-count rule
            // is skipped); written context = somewhere mid-conversation, as in the game.
            bool opening = transcript.Count == 0;
            if (opening)
                transcript.Add(new ChatMessage("assistant", character.Greeting));
            // voice="warm" = the line was spoken in this tone.
            string voice = (string)c.Attribute("voice");
            transcript.Add(new ChatMessage("user", c.Element("Judge").Value.Trim()) { voice = voice == null ? null : new VoiceReading { Tone = voice } });
            int turn = opening ? 1 : transcript.Count(m => m.role == "user") + 1;

            var timer = Stopwatch.StartNew();
            analyzer.Analyze(transcript, transcript.Count - 1, turn, result =>
            {
                Check(c, result, technique, timer.ElapsedMilliseconds, stats);
                RunCase(standard, cases, index + 1, stats, done);
            });
        }

        void Check(XElement c, TurnAnalysis result, TechniqueDefinition technique, long ms, Stats stats)
        {
            var failures = new List<string>();
            if (result.Failed)
                failures.Add("analyzer failed: " + result.Error);
            // Messages with *actions*: the labels after the XML rules are what counts.
            // mood="warm" sets how close the two already are (default neutral).
            ActionRules.Apply(result, (string)c.Attribute("mood") ?? RapportModel.Neutral, data.Analysis, new HashSet<string>());

            var found = new HashSet<string>(result.Behaviours.Select(b => b.Tag));
            stats.Labels += result.Behaviours.Count;
            stats.Unverified += result.Behaviours.Count(b => !b.EvidenceFound);

            foreach (string tag in Split(c, "expect"))
            {
                Count(stats.ExpectedTotal, tag);
                // "a|b" = either label is right
                if (tag.Split('|').Any(found.Contains))
                    Count(stats.ExpectedHits, tag);
                else
                    failures.Add("missing " + tag);
            }
            foreach (string tag in Split(c, "forbid"))
            {
                if (!found.Contains(tag))
                    continue;
                Count(stats.FalsePositives, tag);
                failures.Add("unwanted " + tag);
            }

            string boundary = (string)c.Attribute("boundary");
            if (boundary != null && (result.BoundaryCrossed ?? "none") != boundary)
                failures.Add($"boundary {result.BoundaryCrossed ?? "none"} (expected {boundary})");

            bool uses = technique != null && technique.IsUsedIn(found, result.ShowsTechnique);
            if (technique != null && uses != ((bool?)c.Attribute("uses") ?? true))
                failures.Add($"technique {technique.Id} {(uses ? "found, but it is not there" : "not found")}");

            string cue = (string)c.Attribute("cue");
            if (cue != null && result.Cue != cue)
                failures.Add($"cue {result.Cue} (expected {cue})");

            string trigger = (string)c.Attribute("trigger");
            if (trigger == "none")
            {
                if (result.Triggers.Count > 0)
                    failures.Add("unwanted trigger " + string.Join(",", result.Triggers.Select(t => t.Id)));
            }
            else if (trigger != null)
            {
                string[] parts = trigger.Split(':');
                TriggerHit hit = result.Triggers.FirstOrDefault(t => t.Id == parts[0]);
                if (hit == null)
                    failures.Add($"trigger {parts[0]} not reported");
                else if ((hit.HandledWell ? "well" : "badly") != parts[1])
                    failures.Add($"trigger {parts[0]} handled {(hit.HandledWell ? "well" : "badly")} (expected {parts[1]})");
            }

            if (failures.Count == 0)
                stats.Passed++;
            string labels = string.Join(", ", result.Behaviours.Select(b => b.Tag + (b.EvidenceFound ? "" : "?")));
            string extra = $"boundary={result.BoundaryCrossed ?? "none"} cue={result.Cue}" +
                           (result.Reading != null ? $" words={result.Reading.Words} action={result.Reading.Action} touch={result.Reading.Touch}{(result.Reading.ControlsCharacter ? " controls" : "")}" : "") +
                           (result.Triggers.Count > 0 ? " triggers=" + string.Join(",", result.Triggers.Select(t => t.Id + ":" + (t.HandledWell ? "well" : "badly"))) : "");
            log($"{(failures.Count == 0 ? "PASS" : "FAIL")}  {(string)c.Attribute("id"),-28} {ms,5} ms  [{labels}] {extra}");
            foreach (string f in failures)
                log("        - " + f);
            if (result.SecondLooks.Count > 0)
                log("        second look: " + string.Join(", ", result.SecondLooks));
            if (failures.Count > 0)
                log("        " + (result.RawJson ?? "").Replace("\r", "").Replace("\n", " "));
        }

        void PrintSummary(Stats stats)
        {
            log("");
            log($"Evidence not found verbatim in the message: {stats.Unverified}/{stats.Labels} labels (marked ?)");
            log("Per behaviour: found when expected / reported when forbidden");
            foreach (string tag in data.Analysis.Behaviours.Select(b => b.Id))
            {
                stats.ExpectedTotal.TryGetValue(tag, out int exp);
                stats.ExpectedHits.TryGetValue(tag, out int hit);
                stats.FalsePositives.TryGetValue(tag, out int fp);
                if (exp > 0 || fp > 0)
                    log($"  {tag,-22} {hit}/{exp}   false positives: {fp}");
            }
        }

        static IEnumerable<string> Split(XElement e, string attribute)
        {
            return ((string)e.Attribute(attribute) ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        static void Count(Dictionary<string, int> counts, string key)
        {
            counts.TryGetValue(key, out int n);
            counts[key] = n + 1;
        }
    }
}
