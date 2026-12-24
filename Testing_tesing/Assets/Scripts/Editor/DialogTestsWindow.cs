using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml.Linq;
using Dialog.Testing;
using UnityEditor;
using UnityEngine;

namespace Dialog.EditorTools
{
    // Dialog > Tests: runs the analyzer cases, the evaluator calibration, the memory cases and the play-tests against the local
    // Ollama model from inside the Editor (no Play mode, no console harness needed).
    // Test data lives in Tools/DialogHarness next to the console harness, which runs the same code.
    public class DialogTestsWindow : EditorWindow
    {
        public const string ToolsFolder = "Tools/DialogHarness";

        readonly StringBuilder output = new StringBuilder();
        Vector2 scroll;
        bool running;
        string status = "Idle";
        DateTime startedAt;

        [MenuItem("Dialog/Tests")]
        static void Open()
        {
            GetWindow<DialogTestsWindow>("Dialog Tests").minSize = new Vector2(640, 400);
        }

        void OnGUI()
        {
            EditorGUILayout.LabelField("Runs against Ollama with the models in settings.xml. Each run takes a few minutes.", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(running))
                {
                    if (GUILayout.Button("Run analyzer cases"))
                        RunAnalyzerCases();
                    if (GUILayout.Button("Run recognition cases"))
                        RunRecognitionCases();
                    if (GUILayout.Button("Run evaluator calibration"))
                        RunCalibration();
                    if (GUILayout.Button("Run memory cases"))
                        RunMemoryCases();
                    if (GUILayout.Button("Run play-tests"))
                        RunPlaytests();
                }
                using (new EditorGUI.DisabledScope(output.Length == 0))
                {
                    if (GUILayout.Button("Copy log", GUILayout.Width(90)))
                        EditorGUIUtility.systemCopyBuffer = output.ToString();
                    if (GUILayout.Button("Clear", GUILayout.Width(60)))
                        output.Clear();
                }
            }
            string elapsed = running ? $"  ({(DateTime.Now - startedAt).TotalSeconds:0}s)" : "";
            EditorGUILayout.LabelField(status + elapsed, EditorStyles.boldLabel);

            scroll = EditorGUILayout.BeginScrollView(scroll);
            var style = new GUIStyle(EditorStyles.textArea) { font = EditorStyles.standardFont, wordWrap = false, richText = false };
            EditorGUILayout.SelectableLabel(output.ToString(), style, GUILayout.ExpandHeight(true),
                GUILayout.MinHeight(style.CalcHeight(new GUIContent(output.ToString()), position.width)));
            EditorGUILayout.EndScrollView();
        }

        void Update()
        {
            // Keep the elapsed time ticking while a run is in progress.
            if (running)
                Repaint();
        }

        void RunAnalyzerCases()
        {
            if (!Prepare("analyzer-cases.xml", out GameData data, out OllamaClient client, out XElement root))
                return;
            Begin("Running analyzer cases...");
            new AnalyzerCaseRunner(data, client, Log).Run(root, (passed, total) =>
                Finish($"Analyzer cases passed: {passed}/{total} ({(total > 0 ? 100.0 * passed / total : 0):0}%)"));
        }

        void RunRecognitionCases()
        {
            if (!Prepare("recognition-cases.xml", out GameData data, out OllamaClient client, out XElement root))
                return;
            Begin("Running recognition cases...");
            new RecognitionCaseRunner(data, client, Log).Run(root, (right, total) =>
                Finish($"Lines recognised: {right}/{total}"));
        }

        void RunCalibration()
        {
            if (!Prepare("calibration.xml", out GameData data, out OllamaClient client, out XElement root))
                return;
            Begin("Running evaluator calibration...");
            new CalibrationRunner(data, client, Log).Run(root, ok =>
                Finish(ok ? "Calibration PASSED" : "Calibration FAILED"));
        }

        void RunMemoryCases()
        {
            if (!Prepare("memory-cases.xml", out GameData data, out OllamaClient client, out XElement root))
                return;
            Begin("Running memory cases...");
            new MemoryCaseRunner(data, client, Log, Path.Combine(Application.streamingAssetsPath, "Dialog", "Schemas")).Run(root, null, (passed, total) =>
                Finish($"Memory cases passed: {passed}/{total}"));
        }

        void RunPlaytests()
        {
            if (!Prepare("playtests.xml", out GameData data, out OllamaClient client, out XElement root))
                return;
            Begin("Playing whole conversations (about 15 minutes)...");
            new PlaytestRunner(data, client, Log).Run(root, null, (passed, total) =>
                Finish($"Play-tests without problems: {passed}/{total}"));
        }

        bool Prepare(string file, out GameData data, out OllamaClient client, out XElement root)
        {
            data = null;
            client = null;
            root = null;
            output.Clear();

            DialogLog.Info = Log;
            DialogLog.Warning = m => Log("[warn] " + m);
            var errors = new List<string>();
            data = XmlDataLoader.LoadAll(Path.Combine(Application.streamingAssetsPath, "Dialog"), errors);
            foreach (string e in errors)
                Log("[xml error] " + e);
            if (data.Settings == null || data.Analysis == null)
            {
                status = "settings.xml or analysis.xml is invalid";
                return false;
            }

            string path = Path.Combine(Path.GetDirectoryName(Application.dataPath), ToolsFolder, file);
            if (!File.Exists(path))
            {
                status = "Missing " + path;
                return false;
            }
            root = XDocument.Load(path).Root;
            client = new OllamaClient(data.Settings.OllamaUrl, data.Settings.KeepAlive, data.Settings.TimeoutSeconds);
            return true;
        }

        void Begin(string text)
        {
            running = true;
            status = text;
            startedAt = DateTime.Now;
        }

        void Finish(string summary)
        {
            running = false;
            status = summary;
            Log("");
            Log(summary);
            Debug.Log("[Dialog Tests] " + summary);
        }

        void Log(string line)
        {
            output.AppendLine(line);
            scroll.y = float.MaxValue;
            Repaint();
        }
    }
}
