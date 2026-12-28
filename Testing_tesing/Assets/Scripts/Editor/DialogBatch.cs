using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Dialog.Testing;
using UnityEditor;

namespace Dialog.EditorTools
{
    // Runs the dialog tests without opening the Editor window (the project must not be open):
    //   Unity -batchmode -nographics -projectPath . -executeMethod Dialog.EditorTools.DialogBatch.Run
    //         -mode playtest|analyze|calibrate|memory|speech|recognize -out Logs/playtests.txt [-only maya_fixer,lily_flirt]
    // For analyze and recognize, -only 1/2 and -only 2/2 split the cases into halves that can run side by side.
    // Do not add -quit: the run goes on after this method returns and closes Unity itself.
    // Exit code: 0 = everything passed, 2 = some checks failed, 1 = could not run.
    public static class DialogBatch
    {
        public static void Run()
        {
            string mode = Arg("-mode", "playtest");
            string outFile = Arg("-out", $"Logs/{mode}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile)));
            File.WriteAllText(outFile, "");
            Action<string> log = line => File.AppendAllText(outFile, line + "\n");
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                DialogLog.Info = log;
                DialogLog.Warning = m => log("[warn] " + m);

                var errors = new List<string>();
                GameData data = XmlDataLoader.LoadAll(Arg("-data", "Assets/StreamingAssets/Dialog"), errors);
                errors.ForEach(e => log("[xml error] " + e));
                var client = new OllamaClient(data.Settings.OllamaUrl, data.Settings.KeepAlive, data.Settings.TimeoutSeconds);
                string tools = Arg("-tools", DialogTestsWindow.ToolsFolder);

                void Finish(bool ok, string summary)
                {
                    log(summary);
                    EditorApplication.Exit(ok ? 0 : 2);
                }

                string[] only = Arg("-only", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                switch (mode)
                {
                    case "memory":
                        new MemoryCaseRunner(data, client, log, Path.Combine(Arg("-data", "Assets/StreamingAssets/Dialog"), "Schemas")).Run(XDocument.Load(tools + "/memory-cases.xml").Root, only,
                            (passed, total) => Finish(passed == total, $"RESULT {passed}/{total}"));
                        break;
                    case "analyze":
                        XElement cases = XDocument.Load(tools + "/analyzer-cases.xml").Root;
                        KeepOnly(cases, only);
                        new AnalyzerCaseRunner(data, client, log).Run(cases,
                            (passed, total) => Finish(passed == total, $"RESULT {passed}/{total}"));
                        break;
                    case "speech": // -only = a folder with WAV files, see SpeechRunner
                        new SpeechRunner(data, client, log).Run(only[0], (right, total) => Finish(true, $"RESULT {right}/{total}"));
                        break;
                    case "recognize":
                        XElement lines = XDocument.Load(tools + "/recognition-cases.xml").Root;
                        KeepOnly(lines, only);
                        new RecognitionCaseRunner(data, client, log).Run(lines,
                            (right, total) => Finish(right == total, $"RESULT {right}/{total}"));
                        break;
                    case "calibrate":
                        new CalibrationRunner(data, client, log).Run(XDocument.Load(tools + "/calibration.xml").Root,
                            ok => Finish(ok, ok ? "RESULT PASSED" : "RESULT FAILED"));
                        break;
                    default:
                        new PlaytestRunner(data, client, log).Run(XDocument.Load(tools + "/playtests.xml").Root, only,
                            (passed, total) => Finish(passed == total, $"RESULT {passed}/{total} without problems"));
                        break;
                }
            }
            catch (Exception e)
            {
                log("EXCEPTION " + e);
                EditorApplication.Exit(1);
            }
        }

        static void KeepOnly(XElement root, string[] only)
        {
            if (only.Length == 0)
                return;
            string[] part = only[0].Split('/');
            List<XElement> all = root.Elements("Case").ToList();
            for (int i = 0; i < all.Count; i++)
            {
                bool keep = part.Length == 2
                    ? i % int.Parse(part[1]) == int.Parse(part[0]) - 1
                    : only.Contains((string)all[i].Attribute("id"));
                if (!keep)
                    all[i].Remove();
            }
        }

        static string Arg(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            // An empty value disappears on the way here, so the next option is not a value.
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : fallback;
        }
    }
}
