using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace Dialog.Harness
{
    // "converse" mode: replays scripted player lines and measures how the character talks.
    // The numbers are crude on purpose: they only need to move in the right direction when
    // a prompt or XML change is made, and stay comparable between runs.
    public static class ConverseRunner
    {
        // Filler that signals a non-answer.
        static readonly string[] VaguePhrases =
        {
            "i suppose", "nothing specific", "nothing too specific", "nothing in particular",
            "i don't really have", "not really", "nothing much", "it's fine", "i'm not sure",
        };

        class RunResult
        {
            public List<string> Replies = new List<string>();
            public float Rapport;
            public string EndReason;
        }

        public static int Run(GameData data, ILlmClient client, string file, int runs, bool show)
        {
            XElement root = XDocument.Load(file).Root;
            CharacterDefinition character = data.FindCharacter((string)root.Attribute("character"));
            Console.WriteLine($"Character: {character.Name}  model: {data.Settings.Actor.Model}  T={data.Settings.Actor.Temperature}  runs per script: {runs}");
            Console.WriteLine();
            Console.WriteLine($"{"script",-12} {"run",3} {"words",6} {"ask%",5} {"spec%",6} {"vague%",7} {"repeat",7} {"rapport",8}  end");

            foreach (XElement script in root.Elements("Script"))
            {
                string id = (string)script.Attribute("id");
                var lines = script.Elements("Say").Select(e => e.Value.Trim()).ToList();
                var all = new List<RunResult>();
                for (int run = 1; run <= runs; run++)
                {
                    RunResult result = Play(data, client, character, lines, show);
                    all.Add(result);
                    PrintRow(id, run.ToString(), result.Replies, result.Rapport, result.EndReason);
                }
                PrintRow(id, "avg", all.SelectMany(r => r.Replies).ToList(), all.Average(r => r.Rapport), "");
                Console.WriteLine();
            }

            Console.WriteLine("words = avg words per reply, ask% = replies that ask a question back,");
            Console.WriteLine("spec% = replies with a concrete detail (number or proper noun), vague% = filler non-answers,");
            Console.WriteLine("repeat = avg word-trigram overlap with earlier replies (0 = always new, 1 = identical).");
            return 0;
        }

        static RunResult Play(GameData data, ILlmClient client, CharacterDefinition character, List<string> lines, bool show)
        {
            var session = new ConversationSession(character, data.FindScenario(null, character.Id), data, client);
            if (show)
            {
                Console.WriteLine($"  {character.Name}: {session.Transcript[0].content}");
                session.NpcReplyCompleted += reply => Console.WriteLine($"  {character.Name}: {reply}");
                session.TurnAnalyzed += t => Console.WriteLine($"      [{string.Join(", ", t.Breakdown.DefaultIfEmpty("nothing"))}] -> {t.RapportAfter:0}");
            }

            foreach (string line in lines)
            {
                if (session.IsOver)
                    break;
                if (show)
                    Console.WriteLine("  You: " + line);
                if (!session.SendPlayerMessage(line))
                    break;
                Thread.Sleep(50);
                while (session.IsActorBusy || session.IsAnalyzing)
                    Thread.Sleep(50);
            }

            var result = new RunResult
            {
                // Skip the scripted greeting: it never changes.
                Replies = session.Transcript.Skip(1).Where(m => m.role == "assistant").Select(m => m.content).ToList(),
                Rapport = session.Rapport.Value,
                EndReason = session.EndReason ?? "-",
            };
            session.Close("script_done");
            return result;
        }

        static void PrintRow(string script, string run, List<string> replies, float rapport, string end)
        {
            if (replies.Count == 0)
            {
                Console.WriteLine($"{script,-12} {run,3}  (no replies)");
                return;
            }
            double words = replies.Average(r => Words(r).Length);
            double ask = 100.0 * replies.Count(r => r.Contains('?')) / replies.Count;
            double spec = 100.0 * replies.Count(IsSpecific) / replies.Count;
            double vague = 100.0 * replies.Count(IsVague) / replies.Count;
            double repeat = Repetition(replies);
            Console.WriteLine($"{script,-12} {run,3} {words,6:0.0} {ask,5:0} {spec,6:0} {vague,7:0} {repeat,7:0.00} {rapport,8:0}  {end}");
        }

        static string[] Words(string text)
        {
            return Regex.Split(text.ToLowerInvariant(), @"[^a-z0-9']+").Where(w => w.Length > 0).ToArray();
        }

        static bool IsVague(string reply)
        {
            string lower = reply.ToLowerInvariant();
            return VaguePhrases.Any(lower.Contains);
        }

        // A number, or a capitalised word that doesn't start a sentence (a name, place, title).
        static bool IsSpecific(string reply)
        {
            if (Regex.IsMatch(reply, @"\d"))
                return true;
            foreach (string sentence in Regex.Split(reply, @"[.!?]+\s*"))
            {
                string[] words = sentence.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 1; i < words.Length; i++)
                {
                    string w = words[i].Trim('"', '\'', ',', ';', ':', '(', ')');
                    if (w.Length > 1 && char.IsUpper(w[0]) && w != "I" && !w.StartsWith("I'"))
                        return true;
                }
            }
            return false;
        }

        // Average, over replies, of the highest trigram Jaccard similarity with any earlier reply.
        static double Repetition(List<string> replies)
        {
            var grams = replies.Select(r =>
            {
                string[] w = Words(r);
                var set = new HashSet<string>();
                for (int i = 0; i + 2 < w.Length; i++)
                    set.Add(w[i] + " " + w[i + 1] + " " + w[i + 2]);
                return set;
            }).ToList();

            double total = 0;
            for (int i = 1; i < grams.Count; i++)
            {
                double best = 0;
                for (int j = 0; j < i; j++)
                {
                    int union = grams[i].Union(grams[j]).Count();
                    if (union > 0)
                        best = Math.Max(best, (double)grams[i].Intersect(grams[j]).Count() / union);
                }
                total += best;
            }
            return grams.Count > 1 ? total / (grams.Count - 1) : 0;
        }
    }
}
