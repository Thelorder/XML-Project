using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Networking;
using UnityEngine.UI;
using static Dialog.CardParts;

namespace Dialog
{
    // Everything the characters need besides the game: Ollama and its model. When Ollama is installed but not
    // running, it is started. When something is missing, the player is asked and one click installs it.
    // Lies over the login screen; what to install and where from is in settings.xml, <Setup>.
    public class SetupUI : MonoBehaviour
    {
        static readonly Color BackdropColor = new Color32(0x05, 0x08, 0x16, 215);
        static readonly Color DarkColor = new Color32(0x24, 0x18, 0x0C, 255);
        static readonly Color BarColor = new Color32(0x3A, 0x2C, 0x20, 255);
        static readonly Color ProblemColor = new Color32(0xF0, 0x8A, 0x6C, 255);
        const float Width = 860f, BarHeight = 14f;
        const double Giga = 1e9;
        // How long Ollama may take until it answers, in seconds.
        const float StartWait = 30f, FirstStartWait = 120f;

        GameSettings settings;
        OllamaClient client;
        // The models Ollama has; null = it does not answer.
        List<string> installed;
        Action onClosed;
        bool keptRunning;
        UnityWebRequest download;
        ILlmCall pull;

        RectTransform root;
        Text title, body, status;
        GameObject bar;
        RectTransform fill;
        Button install, cancel, later;

        SetupSettings Setup => settings.Setup;
        List<string> Missing => StartupChecks.MissingModels(settings, installed ?? new List<string>());

        // Ollama on another computer is not ours to install.
        public static bool CanHelp(GameSettings settings)
        {
            return settings.Setup != null && IsOurOllama(settings);
        }

        // Ollama for Windows, on this computer.
        public static bool IsOurOllama(GameSettings settings)
        {
            return new Uri(settings.OllamaUrl).IsLoopback
                && (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor);
        }

        // closed is called when everything is there, and also when the player does not want it now.
        public void Open(GameSettings settings, OllamaClient client, List<string> installed, Action closed)
        {
            this.settings = settings;
            this.client = client;
            this.installed = installed;
            onClosed = closed;
            // The download must go on while the player does something else.
            keptRunning = Application.runInBackground;
            Application.runInBackground = true;
            if (root == null)
                Build();
            root.gameObject.SetActive(true);
            EventSystem.current?.SetSelectedGameObject(null);
            StartCoroutine(Begin());
        }

        void Close()
        {
            root.gameObject.SetActive(false);
            Application.runInBackground = keptRunning;
            onClosed();
        }

        void OnDestroy()
        {
            StopDownloads();
        }

        // ---------- What happens ----------

        IEnumerator Begin()
        {
            string app = FindOllama();
            if (installed == null && app != null)
            {
                Show("Starting Ollama...");
                if (Launch(app, "--hide --fast-startup", out _) != null)
                    yield return WaitForOllama(StartWait);
            }
            if (installed != null && Missing.Count == 0)
                Close();
            else
                Offer(null);
        }

        // Says what is missing and waits for a click. problem = why the last attempt failed.
        void Offer(string problem)
        {
            bool program = installed == null, model = Missing.Count > 0;
            double size = (program ? Setup.DownloadSize : 0) + (model ? Setup.ModelSize : 0);
            double space = size + (program ? Setup.InstalledSize : 0);
            double free = FreeSpace();
            title.text = Lang.T("One thing before your first visit");
            body.text = Lang.T(program
                    ? "The people in this bar think with an AI model that runs on your own computer. Two free things are missing: Ollama, the program that runs the model, and the model itself. The game can get both for you."
                    : "The people in this bar think with an AI model that runs on your own computer. That model is missing. The game can get it for you.")
                + "\n\n" + Lang.F($"It is downloaded from ollama.com, once: about {size:0} GB. It needs about {space:0} GB of free space; you have {free:0} GB.")
                + "\n" + Lang.T("Nobody can be talked to until it is there.");
            Buttons(install: true, cancel: false, later: true);
            install.GetComponentInChildren<Text>().text = Lang.T(problem == null ? "Install" : "Try again");
            bar.SetActive(false);
            Status(problem ?? (free < space ? Lang.T("There may not be enough free space.") : ""), problem != null || free < space);
        }

        IEnumerator Work()
        {
            body.text = Lang.T("You can do something else in the meantime, but leave the game open and do not let the computer go to sleep. If the download of the model is interrupted, it goes on from there the next time.");
            string problem = null;
            bool both = installed == null;
            if (both)
                yield return InstallOllama(p => problem = p);
            foreach (string model in problem == null ? Missing : new List<string>())
            {
                yield return DownloadModel(model, both, p => problem = p);
                if (problem != null)
                    break;
            }
            if (problem == null)
            {
                yield return WaitForOllama(StartWait);
                if (installed == null || Missing.Count > 0)
                    problem = Lang.T("Ollama does not answer. Restart the computer, then start the game again.");
            }
            if (problem == null)
                Close();
            else
                Offer(problem);
        }

        IEnumerator InstallOllama(Action<string> failed)
        {
            string file = Path.Combine(Application.temporaryCachePath, "OllamaSetup.exe");
            Buttons(install: false, cancel: true, later: false);
            var clock = new DownloadClock(Time.realtimeSinceStartup);
            download = new UnityWebRequest(Setup.InstallerUrl, UnityWebRequest.kHttpVerbGET)
            {
                downloadHandler = new DownloadHandlerFile(file) { removeFileOnAbort = true },
            };
            UnityWebRequestAsyncOperation loading = download.SendWebRequest();
            while (!loading.isDone)
            {
                Progress(Lang.T("Step 1 of 2: downloading Ollama"), download.downloadedBytes, Setup.DownloadSize * Giga, clock);
                yield return null;
            }
            string error = download.result == UnityWebRequest.Result.Success ? null : download.error;
            download.Dispose();
            download = null;
            if (error != null)
            {
                Delete(file);
                failed(Lang.F($"The download stopped ({error}). Check the internet connection and try again."));
                yield break;
            }

            // From here on it cannot be stopped halfway.
            Buttons(install: false, cancel: false, later: false);
            bar.SetActive(false);
            Status(Lang.T("Step 1 of 2: installing Ollama. This can take a few minutes."), false);
            Task<string> signer = Task.Run(() => WindowsSignature.SignerOf(file));
            while (!signer.IsCompleted)
                yield return null;
            if (signer.IsFaulted || signer.Result != Setup.Publisher)
            {
                UnityEngine.Debug.LogWarning($"[Setup] {Setup.InstallerUrl} is signed by '{(signer.IsFaulted ? signer.Exception.ToString() : signer.Result)}', expected '{Setup.Publisher}'. Not started.");
                Delete(file);
                failed(Lang.T("The downloaded installer does not come from Ollama, so it was not started."));
                yield break;
            }

            HideFirstWindow();
            Process setup = Launch(file, "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES", out string refused);
            if (setup != null)
            {
                while (!setup.HasExited)
                    yield return null;
                UnityEngine.Debug.Log($"[Setup] The Ollama installer ended with code {setup.ExitCode}.");
                // The installer starts Ollama itself.
                yield return WaitForOllama(FirstStartWait);
            }
            Delete(file);
            if (installed == null)
                failed(refused != null ? Lang.F($"The installer could not be started: {refused}")
                    : Lang.T("Ollama does not answer. Restart the computer, then start the game again."));
        }

        IEnumerator DownloadModel(string model, bool second, Action<string> failed)
        {
            string step = second ? Lang.F($"Step 2 of 2: downloading the model {model}") : Lang.F($"Downloading the model {model}");
            Buttons(install: false, cancel: true, later: false);
            var clock = new DownloadClock(Time.realtimeSinceStartup);
            var progress = new PullProgress();
            bool done = false;
            string error = null;
            pull = client.Pull(model, progress, e =>
            {
                error = e;
                done = true;
            });
            while (!done)
            {
                Progress(step, progress.Completed, Math.Max(progress.Total, Setup.ModelSize * Giga), clock);
                yield return null;
            }
            pull = null;
            if (error != null)
                failed(Lang.F($"The download stopped ({error}). Check the internet connection and try again."));
        }

        // Fills installed as soon as Ollama answers.
        IEnumerator WaitForOllama(float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            do
            {
                bool answered = false;
                client.ListModels((models, _) =>
                {
                    installed = models;
                    answered = true;
                });
                while (!answered)
                    yield return null;
                if (installed != null)
                    yield break;
                yield return new WaitForSecondsRealtime(1f);
            }
            while (Time.realtimeSinceStartup < end);
        }

        void StopDownloads()
        {
            download?.Abort();
            download?.Dispose();
            download = null;
            pull?.Abort();
            pull = null;
        }

        // ---------- Windows ----------

        // Where Ollama installs itself, for this Windows account only.
        static string LocalData => Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // Ollama's program with the icon next to the clock, which runs the server. null = not installed.
        public static string FindOllama()
        {
            var folders = new List<string> { Path.Combine(LocalData, "Programs", "Ollama") };
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
            foreach (string folder in folders.Select(f => f.Trim().Trim('"')).Where(f => f.Length > 0 && f.IndexOfAny(Path.GetInvalidPathChars()) < 0))
            {
                string app = Path.Combine(folder, "ollama app.exe");
                if (File.Exists(app))
                    return app;
            }
            return null;
        }

        // Ollama opens its own window after a new installation, on top of the game. With this file, which its
        // own install script writes too, it starts hidden.
        static void HideFirstWindow()
        {
            try
            {
                string folder = Path.Combine(LocalData, "Ollama");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "upgraded"), "");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("[Setup] " + e.Message);
            }
        }

        static Process Launch(string file, string arguments, out string refused)
        {
            refused = null;
            try
            {
                return Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false });
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Setup] {file}: {e.Message}");
                refused = e.Message;
                return null;
            }
        }

        static void Delete(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("[Setup] " + e.Message);
            }
        }

        // In GB, on the disk of the user's folder: Ollama and its models go there.
        static double FreeSpace()
        {
            return new DriveInfo(Path.GetPathRoot(LocalData)).AvailableFreeSpace / Giga;
        }

        // ---------- UI ----------

        void Show(string text)
        {
            title.text = Lang.T(text);
            body.text = "";
            bar.SetActive(false);
            Status("", false);
            Buttons(install: false, cancel: false, later: false);
        }

        void Status(string text, bool problem)
        {
            status.text = text;
            status.color = problem ? ProblemColor : CreamColor;
            status.gameObject.SetActive(text.Length > 0);
        }

        void Progress(string step, double done, double total, DownloadClock clock)
        {
            // The real size can differ a little from the one in settings.xml.
            total = Math.Max(total, done);
            bar.SetActive(true);
            fill.anchorMax = new Vector2((float)(done / total), 1f);
            int minutes = clock.MinutesLeft(Time.realtimeSinceStartup, done, total);
            Status(step + "\n" + (minutes > 0
                ? Lang.F($"{done / Giga:0.0} of {total / Giga:0.0} GB, about {minutes} min left")
                : Lang.F($"{done / Giga:0.0} of {total / Giga:0.0} GB")), false);
        }

        void Buttons(bool install, bool cancel, bool later)
        {
            this.install.gameObject.SetActive(install);
            this.cancel.gameObject.SetActive(cancel);
            this.later.gameObject.SetActive(later);
        }

        void Build()
        {
            root = CreateCanvas("Setup Canvas", transform, 105); // above the login screen (100)
            root.gameObject.AddComponent<GraphicRaycaster>();
            Image backdrop = CreateImage("Backdrop", root, BackdropColor);
            backdrop.raycastTarget = true;
            Stretch(backdrop.rectTransform, 0f, 0f, 0f, 0f);

            RectTransform card = CreateCard("Setup", root, Width);
            card.anchorMin = card.anchorMax = card.pivot = new Vector2(0.5f, 0.5f);
            var column = card.GetComponent<VerticalLayoutGroup>();
            column.padding = new RectOffset(40, 40, 32, 32);
            column.spacing = 18;
            title = CreateText("Title", card, 32, CreamColor);
            title.fontStyle = FontStyle.Bold;
            body = CreateText("Body", card, 21, CreamColor);

            Image line = CreateImage("Bar", card, BarColor);
            line.gameObject.AddComponent<LayoutElement>().minHeight = BarHeight;
            bar = line.gameObject;
            fill = CreateImage("Fill", line.transform, AmberColor).rectTransform;
            Stretch(fill, 0f, 0f, 0f, 0f);
            status = CreateText("Status", card, 21, CreamColor);

            var row = new GameObject("Buttons", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            row.transform.SetParent(card, false);
            var layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 16;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            install = AddButton(row.transform, "Install", AmberColor, DarkColor, () => StartCoroutine(Work()));
            cancel = AddButton(row.transform, "Cancel", BarColor, CreamColor, () =>
            {
                StopAllCoroutines();
                StopDownloads();
                Offer(null);
            });
            later = AddButton(row.transform, "Not now", BarColor, CreamColor, Close);
        }

        static Button AddButton(Transform parent, string label, Color color, Color textColor, Action onClick)
        {
            Image face = CreateImage("Button " + label, parent, color);
            face.raycastTarget = true;
            var size = face.gameObject.AddComponent<LayoutElement>();
            size.preferredWidth = 200f;
            size.preferredHeight = 52f;
            var button = face.gameObject.AddComponent<Button>();
            button.targetGraphic = face;
            button.onClick.AddListener(() => onClick());
            Text text = CreateText("Label", face.transform, 21, textColor);
            text.text = Lang.T(label);
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            Stretch(text.rectTransform, 0f, 0f, 0f, 0f);
            return button;
        }
    }
}
