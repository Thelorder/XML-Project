using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Dialog.Testing;
using UnityEditor;

namespace Dialog.EditorTools
{
    // Runs the dialog tests without opening the Editor window (the project must not be open):
    //   Unity -batchmode -nographics -projectPath . -executeMethod Dialog.EditorTools.DialogBatch.Run
    //         -mode playtest|analyze|calibrate -out Logs/playtests.txt [-only maya_fixer,lily_flirt]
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
                var client = new OllamaClient(data.Settings.OllamaUrl, data.Settings.KeepAlive);
                string tools = Arg("-tools", DialogTestsWindow.ToolsFolder);

                void Finish(bool ok, string summary)
                {
                    log(summary);
                    EditorApplication.Exit(ok ? 0 : 2);
                }

                switch (mode)
                {
                    case "analyze":
                        new AnalyzerCaseRunner(data, client, log).Run(XDocument.Load(tools + "/analyzer-cases.xml").Root,
                            (passed, total) => Finish(passed == total, $"RESULT {passed}/{total}"));
                        break;
                    case "calibrate":
                        new CalibrationRunner(data, client, log).Run(XDocument.Load(tools + "/calibration.xml").Root,
                            ok => Finish(ok, ok ? "RESULT PASSED" : "RESULT FAILED"));
                        break;
                    default:
                        string[] only = Arg("-only", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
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

        static string Arg(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }
    }
}
