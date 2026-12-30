using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Dialog.EditorTools
{
    // Dialog > Package the Game: builds the game into Builds/ and makes one zip that can be sent to other people.
    // In every build, also from Unity's own Build window, characters that nobody can meet are left out: Unity
    // copies all of StreamingAssets, including characters that only exist on this computer.
    public class GamePackage : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        const string GameName = "Blue Moon";
        const string ReadMeName = "Read me first.txt";
        // Lies next to this script, so that it can be changed without touching code.
        const string SendUsName = "How to send us your conversations.txt";
        // Unity writes these next to the game for the developer only.
        static readonly string[] NotToSend = { "DontShip", "DoNotShip" };

        static HashSet<string> placed = new HashSet<string>();

        public int callbackOrder => 0;

        [MenuItem("Dialog/Package the Game")]
        public static void Package()
        {
            string builds = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Builds"));
            string folder = Path.Combine(builds, GameName), zip = folder + ".zip";
            // Files of an earlier version must not end up in the new one.
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);

            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = Scenes().ToArray(),
                locationPathName = Path.Combine(folder, GameName + ".exe"),
                target = BuildTarget.StandaloneWindows64,
            });
            if (report.summary.result != BuildResult.Succeeded)
            {
                Debug.LogError($"[Package] The build failed ({report.summary.totalErrors} errors, see above). Nothing was packed.");
                return;
            }

            File.WriteAllText(Path.Combine(folder, ReadMeName), ReadMe, new UTF8Encoding(true));
            File.Copy(Path.Combine(Application.dataPath, "Scripts", "Editor", SendUsName), Path.Combine(folder, SendUsName));
            File.Delete(zip);
            using (ZipArchive archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                {
                    string name = file.Substring(folder.Length + 1).Replace('\\', '/');
                    if (!NotToSend.Any(name.Contains))
                        archive.CreateEntryFromFile(file, GameName + "/" + name);
                }
            }
            Debug.Log($"[Package] Ready to send: {zip} ({new FileInfo(zip).Length / 1e6:0} MB)");
            if (!Application.isBatchMode)
                EditorUtility.RevealInFinder(zip);
        }

        static IEnumerable<string> Scenes()
        {
            return EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path);
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            placed = new HashSet<string>();
            foreach (string path in Scenes())
            {
                Scene scene = EditorSceneManager.OpenPreviewScene(path);
                foreach (GameObject root in scene.GetRootGameObjects())
                    placed.UnionWith(root.GetComponentsInChildren<NpcInteractable>(true).Select(n => n.characterId));
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            string exe = report.summary.outputPath;
            string data = Path.Combine(Path.GetDirectoryName(exe), Path.GetFileNameWithoutExtension(exe) + "_Data", "StreamingAssets", "Dialog");
            if (placed.Count == 0 || !Directory.Exists(data))
                return;
            var errors = new List<string>();
            GameData game = XmlDataLoader.LoadAll(data, errors);
            foreach (string error in errors)
                Debug.LogError("[Package] " + error);
            foreach (ScenarioDefinition s in game.Scenarios.Where(s => !placed.Contains(s.CharacterId)))
                Remove(Path.Combine(data, "Scenarios", s.SourceFile));
            foreach (CharacterDefinition c in game.Characters.Where(c => !placed.Contains(c.Id)))
                Remove(Path.Combine(data, "Characters", c.SourceFile));
        }

        static void Remove(string file)
        {
            File.Delete(file);
            Debug.Log($"[Package] Left out, no NPC in the game uses it: {Path.GetFileName(file)}");
        }

        const string ReadMe =
@"BLUE MOON

How to start
1. Unpack the whole zip into a folder. The game does not run from inside the zip.
2. Open ""Blue Moon.exe"".
3. The first time, the game offers to install what the characters think and speak with: Ollama and an AI model
   (about 9 GB from ollama.com) and natural voices (0.4 GB from github.com). Click Install and leave the game
   open until it is done. This happens only once.

What your computer needs
- Windows 10 (22H2) or 11, 64 bit, and about 15 GB of free space
- A graphics card with 8 GB of memory is best. With less, the game adjusts itself, but the characters answer more slowly.
- NVIDIA cards need driver 551.61 or newer.

Windows may say that it does not know this program, because it has no paid signature. Only go on if you got
the zip from one of us. If Smart App Control blocks it, please leave Smart App Control on and tell us.

What you say in the game stays on your computer. Your reports are saved in
%USERPROFILE%\AppData\LocalLow\DefaultCompany\Testing_tesing

To remove everything: delete the game's folder and the folder with your reports, uninstall Ollama in the
Windows settings, and delete %USERPROFILE%\.ollama, where the model is.


Как да започнеш
1. Разархивирай целия zip в папка. Играта не тръгва направо от архива.
2. Отвори ""Blue Moon.exe"".
3. Първия път играта предлага да инсталира това, с което мислят и говорят героите: Ollama и AI модел (около
   9 GB от ollama.com) и естествени гласове (0.4 GB от github.com). Натисни Install и остави играта отворена,
   докато свърши. Това става само веднъж.

Какво е нужно
- Windows 10 (22H2) или 11, 64 бита, и около 15 GB свободно място
- Най-добре е видеокартата да има 8 GB памет. С по-малко играта се настройва сама, но героите отговарят по-бавно.
- За карти на NVIDIA е нужен драйвер 551.61 или по-нов.

Windows може да каже, че не познава програмата, защото тя няма платен подпис. Продължи само ако архивът е от
някого от нас. Ако Smart App Control я спре, не го изключвай, а ни кажи.

Това, което казваш в играта, остава на твоя компютър.
";
    }
}
