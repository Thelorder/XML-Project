using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Dialog.Harness
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "analyze";
            string dataRoot = FindDataRoot();
            DialogLog.Info = m => Console.WriteLine("[info] " + m);
            DialogLog.Warning = m => Console.WriteLine("[warn] " + m);

            var errors = new List<string>();
            GameData data = XmlDataLoader.LoadAll(dataRoot, errors);
            foreach (string e in errors)
                Console.WriteLine("[xml error] " + e);
            if (data.Settings == null || data.Analysis == null)
                return 1;

            var client = new HttpOllamaClient(data.Settings.OllamaUrl, data.Settings.KeepAlive);
            switch (mode)
            {
                case "analyze":
                    return RunCases(data, client, args.Length > 1 ? args[1] : "analyzer-cases.xml");
                case "calibrate":
                    return Calibrate(data, client, args.Length > 1 ? args[1] : "calibration.xml");
                case "chat":
                    return Chat(data, client, args.Length > 1 ? args[1] : "maya");
                case "converse":
                    int runs = args.Length > 1 && int.TryParse(args[1], out int n) ? n : 2;
                    return ConverseRunner.Run(data, client, "conversation-scripts.xml", runs, args.Contains("--show"));
                case "prompt":
                    CharacterDefinition c = data.FindCharacter(args.Length > 1 ? args[1] : "maya");
                    Console.WriteLine(PromptBuilder.BuildActorPrompt(c, data.FindScenario(null, c.Id), args.Length > 2 ? args[2] : RapportModel.Neutral));
                    Console.WriteLine("==========");
                    Console.WriteLine(new TurnAnalyzer(client, data.Settings.Analyzer, c, data.Analysis).SystemPrompt);
                    return 0;
                default:
                    Console.WriteLine("usage: dotnet run -- [analyze [cases.xml] | calibrate [calibration.xml] | chat <characterId> [--json] | converse [runs] [--show] | prompt <characterId>]");
                    return 1;
            }
        }

        // ---------- analyze / calibrate: same runners as Unity's Dialog > Tests window ----------

        static int RunCases(GameData data, ILlmClient client, string casesFile)
        {
            var runner = new Dialog.Testing.AnalyzerCaseRunner(data, client, Console.WriteLine);
            var (passed, total) = Wait<(int, int)>(done => runner.Run(XDocument.Load(casesFile).Root, (p, t) => done((p, t))));
            Console.WriteLine($"Cases passed: {passed}/{total} ({(total > 0 ? 100.0 * passed / total : 0):0}%)");
            return passed == total ? 0 : 2;
        }

        static int Calibrate(GameData data, ILlmClient client, string file)
        {
            var runner = new Dialog.Testing.CalibrationRunner(data, client, Console.WriteLine);
            bool ok = Wait<bool>(done => runner.Run(XDocument.Load(file).Root, done));
            return ok ? 0 : 2;
        }

        // ---------- chat: play a conversation in the terminal ----------

        static int Chat(GameData data, ILlmClient client, string characterId)
        {
            CharacterDefinition character = data.FindCharacter(characterId);
            if (character == null)
            {
                Console.WriteLine($"No character '{characterId}'.");
                return 1;
            }

            var session = new ConversationSession(character, data.FindScenario(null, character.Id), data, client);
            session.NpcReplyStarted += () => Console.Write($"{character.Name}: ");
            session.NpcToken += token => Console.Write(token);
            session.NpcReplyCompleted += _ => Console.WriteLine();
            session.ReplyFailed += error => Console.WriteLine("\n[actor error] " + error);
            bool showJson = Environment.GetCommandLineArgs().Contains("--json");
            if (showJson)
                session.TurnAnalyzed += turn => Console.WriteLine("   " + turn.RawJson);
            session.TurnAnalyzed += turn => Console.WriteLine(turn.Failed
                ? "   [analysis failed] " + turn.Error
                : $"   [{string.Join(", ", turn.Breakdown.DefaultIfEmpty("nothing"))}] -> rapport {turn.RapportAfter:0} ({turn.RapportDelta:+0;-0;0}), {session.Rapport.Band}, strikes {session.Rapport.Strikes}/{session.Rapport.MaxStrikes}");
            session.Ended += reason => Console.WriteLine($"   [conversation ended: {reason}]");

            Console.WriteLine($"{character.Name}: {session.Transcript[0].content}");
            Console.WriteLine($"   [rapport {session.Rapport.Value:0}, {session.Rapport.Band}]  (empty line = quit)");
            while (!session.IsOver)
            {
                Console.Write("You: ");
                string line = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(line))
                    break;
                if (Console.IsInputRedirected)
                    Console.WriteLine(line);
                if (!session.SendPlayerMessage(line))
                    continue;
                // Wait for reply, analysis and a possible goodbye line.
                Thread.Sleep(100);
                while (session.IsActorBusy || session.IsAnalyzing)
                    Thread.Sleep(50);
            }
            session.Close("player_ended");
            return 0;
        }

        // ---------- helpers ----------

        static T Wait<T>(Action<Action<T>> start)
        {
            var done = new TaskCompletionSource<T>();
            start(result => done.TrySetResult(result));
            return done.Task.GetAwaiter().GetResult();
        }

        // Walks up from the build output to find the Unity project's data folder.
        static string FindDataRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "Assets", "StreamingAssets", "Dialog");
                if (Directory.Exists(candidate))
                    return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not find Assets/StreamingAssets/Dialog above " + AppContext.BaseDirectory);
        }
    }
}
