using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace Dialog.Testing
{
    // Runs recognition-cases.xml: what does the player do with this line (LineRecognizer)?
    //
    //   <Case character="lily" kind="hurts" or="opinion" before="I wrote a song about my dad.">sure, three chords. super original</Case>
    //
    // or = a second kind that is right as well. What counts is the thread the game would take: "shares" for
    // "opinion" makes no difference. WRONG = it would react to something that did not happen; MISS = it
    // would not notice, and the word rules decide. ASKED = it wrote down a question for a line that looks like it
    // asks nothing; the character would answer something nobody asked. Read those yourself, they are not counted.
    public class RecognitionCaseRunner
    {
        readonly GameData data;
        readonly ILlmClient client;
        readonly Action<string> log;
        int wrong, asked;

        public RecognitionCaseRunner(GameData data, ILlmClient client, Action<string> log)
        {
            this.data = data;
            this.client = client;
            this.log = log;
        }

        // onDone(right, total)
        public void Run(XElement root, Action<int, int> onDone)
        {
            Next(root.Elements("Case").ToList(), 0, new Dictionary<string, int[]>(), onDone);
        }

        void Next(List<XElement> cases, int index, Dictionary<string, int[]> stats, Action<int, int> onDone)
        {
            if (index >= cases.Count)
            {
                foreach (KeyValuePair<string, int[]> kind in stats)
                    log($"{kind.Key,-12} {kind.Value[0]}/{kind.Value[1]}");
                log($"{wrong} wrong reactions, {asked} questions in lines that ask nothing");
                onDone(stats.Values.Sum(s => s[0]), cases.Count);
                return;
            }
            XElement c = cases[index];
            string expected = (string)c.Attribute("kind");
            string ThreadOf(string kind) => data.Analysis.Kinds.Find(k => k.Id == kind)?.Thread;
            string name = data.FindCharacter((string)c.Attribute("character")).Name;
            var recognizer = new LineRecognizer(client, data.Settings.Analyzer, data.Analysis, name);
            recognizer.Recognize((string)c.Attribute("before"), c.Value.Trim(), found =>
            {
                if (!stats.TryGetValue(expected, out int[] count))
                    stats[expected] = count = new int[2];
                count[1]++;
                if (found?.Thread == ThreadOf(expected) || found != null && found.Id == (string)c.Attribute("or"))
                    count[0]++;
                else
                {
                    log($"{(found?.Thread == null ? "MISS " : "WRONG")} {expected} -> {found?.Id ?? "-"} ({recognizer.Answers}): {c.Value.Trim()}");
                    wrong += found?.Thread == null ? 0 : 1;
                }
                if (recognizer.Wants != null && expected != "asks" && !ConversationAgenda.Asks(ActionText.Spoken(c.Value)))
                {
                    log($"ASKED {expected} -> \"{recognizer.Wants}\": {c.Value.Trim()}");
                    asked++;
                }
                Next(cases, index + 1, stats, onDone);
            });
        }
    }
}
