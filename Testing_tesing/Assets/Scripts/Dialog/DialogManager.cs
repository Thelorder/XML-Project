using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Dialog
{
    // Entry point of the dialog system: loads the XML data, warms up the model
    // and starts/ends conversations. One per scene, next to ChatUI.
    [RequireComponent(typeof(ChatUI))]
    public class DialogManager : MonoBehaviour
    {
        public static DialogManager Instance { get; private set; }

        public ChatUI UI { get; private set; }
        public DialogSpeech Speech { get; private set; }
        public GameData Data { get; private set; }
        public GameSettings Settings => Data.Settings;
        // Talking, or reading the report or the progress screen.
        public bool IsInConversation => current != null || reading;
        public bool IsExitPromptOpen => exitConfirm != null && exitConfirm.IsOpen;

        // Disabled while a conversation is open.
        [SerializeField] private Behaviour[] playerControls;

        OllamaClient client;
        // Only on a graphics card with little memory; otherwise null, and the player's own Ollama is used.
        OwnOllama ownOllama;
        // The conversation that is going on, and its tape: the report can go back to any line of it.
        ConversationSession current;
        ConversationTape currentTape;
        NpcConversationAnimator currentNpcAnimator;
        ReportUI report;
        ExitConfirmUI exitConfirm;
        ProgressUI progress;
        HourglassUI hourglass;
        ControlsUI controls;
        PracticeUI practice;
        SetupUI setup;
        TechniqueCard techniqueCard;
        RetryUI retry;
        // + player id: the technique they chose the last time.
        const string TechniquePreference = "Dialog.Technique.";
        HistoryStore history;
        // What the characters remember of the player; null when switched off in settings.xml.
        MemoryKeeper memories;
        // The report, the progress screen or the choice of a technique is open.
        bool reading;
        // The coach is still reading the last conversation. The player can walk around, but the model is
        // busy, so nobody can be talked to.
        bool analysing;
        WaitEstimate estimate;
        const string EstimatePreference = "Dialog.ReportTime";
        // Seconds until the game's own Ollama has to answer.
        // Ollama answers only after it has looked for the graphics card: mostly 3 to 10 seconds, but up to 109 were
        // measured, and slow computers need the settings most.
        const float OwnOllamaWait = 120f;
        ILlmCall reportCall;
        // The game is closed before the coach is done: keep what is known without it.
        System.Action saveUnfinished;
        // Finished and not opened yet. offered = the player has been asked once; after that R opens it.
        SessionReport unread;
        ConversationTape unreadTape;
        bool offered;
        // Setup problems (F1). Characters in here, or every character while the models are
        // not ready, cannot be talked to.
        StartupUI startup;
        StartupIssue speechStartupIssue;
        List<string> loadErrors;
        readonly HashSet<string> unavailable = new HashSet<string>();
        bool modelsReady;
        string modelsProblem = "Still checking Ollama...";

        void Awake()
        {
            Instance = this;
            UI = GetComponent<ChatUI>();
            // The game is in English: show "3.9", not the Bulgarian "3,9", whatever the Windows locale.
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            DialogLog.Info = message => Debug.Log("[Dialog] " + message);
            DialogLog.Warning = message => Debug.LogWarning("[Dialog] " + message);

            startup = GetComponent<StartupUI>();
            if (startup == null)
                startup = gameObject.AddComponent<StartupUI>();

            loadErrors = new List<string>();
            Data = XmlDataLoader.LoadAll(Path.Combine(Application.streamingAssetsPath, "Dialog"), loadErrors);
            loadErrors.AddRange(LanguageChoice.Errors);
            foreach (string error in loadErrors)
                Debug.LogError("[Dialog] " + error);
            Debug.Log($"[Dialog] Loaded {Data.Characters.Count} character(s): {string.Join(", ", Data.Characters.Select(c => c.Id))}");

            if (Data.Settings == null || Data.Analysis == null)
            {
                var fatal = StartupChecks.CheckData(Data, loadErrors, new NpcPlacement[0], unavailable);
                fatal.Add(new StartupIssue(IssueLevel.Error, "settings.xml or analysis.xml is missing or invalid, so no conversation can start. Fix the file above and restart."));
                startup.Add(fatal, true);
                enabled = false;
                return;
            }

            client = new OllamaClient(Settings.OllamaUrl, Settings.KeepAlive, Settings.TimeoutSeconds);
            // Not ?? : Unity objects compare to null in their own way.
            report = GetComponent<ReportUI>();
            if (report == null)
                report = gameObject.AddComponent<ReportUI>();
            exitConfirm = GetComponent<ExitConfirmUI>();
            if (exitConfirm == null)
                exitConfirm = gameObject.AddComponent<ExitConfirmUI>();
            progress = GetComponent<ProgressUI>();
            if (progress == null)
                progress = gameObject.AddComponent<ProgressUI>();
            hourglass = gameObject.AddComponent<HourglassUI>();
            controls = gameObject.AddComponent<ControlsUI>();
            practice = gameObject.AddComponent<PracticeUI>();
            techniqueCard = gameObject.AddComponent<TechniqueCard>();
            retry = gameObject.AddComponent<RetryUI>();
            setup = gameObject.AddComponent<SetupUI>();
            Speech = GetComponent<DialogSpeech>();
            if (Speech == null)
                Speech = gameObject.AddComponent<DialogSpeech>();
            speechStartupIssue = Speech.Initialize(Data);
            if (Settings.HistoryEnabled)
            {
                history = new HistoryStore(Path.Combine(Application.persistentDataPath, "history"),
                    Path.Combine(Application.streamingAssetsPath, "Dialog", "Schemas", "session.xsd"));
                if (Settings.NpcMemory)
                {
                    memories = new MemoryKeeper(Data, client, history, new MemoryStore(Path.Combine(Application.persistentDataPath, "memory"),
                        Path.Combine(Application.streamingAssetsPath, "Dialog", "Schemas", "memory.xsd")));
                }
            }

            if (playerControls == null || playerControls.Length == 0)
            {
                playerControls = new Behaviour[]
                {
                    FindAnyObjectByType<PlayerMovement>(),
                    FindAnyObjectByType<MouseLook>(),
                    FindAnyObjectByType<PlayerInteractor>(),
                }.Where(b => b != null).ToArray();
            }
        }

        void Start()
        {
            if (client == null)
                return;
            NpcPlacement[] npcs = FindObjectsByType<NpcInteractable>(FindObjectsSortMode.None)
                .Select(n => new NpcPlacement { ObjectName = n.name, CharacterId = n.characterId, ScenarioId = n.scenarioId })
                .ToArray();
            List<StartupIssue> dataIssues = StartupChecks.CheckData(Data, loadErrors, npcs, unavailable);
            if (speechStartupIssue != null)
                dataIssues.Add(speechStartupIssue);
            if (Settings.Translator != null)
                dataIssues.Add(new StartupIssue(IssueLevel.Info, LanguageChoice.Describe()));
            startup.Add(dataIssues, false);
            if (Settings.Microphone != null && Data.Analysis.Voice.Tones.Count > 0)
            {
                var voices = new VoiceStore(Path.Combine(Application.persistentDataPath, "voice"),
                    Path.Combine(Application.streamingAssetsPath, "Dialog", "Schemas", "voice.xsd"));
                UI.Voice.SetUp(Data, client, voices);
                retry.Voice.SetUp(Data, client, voices);
            }

            CheckModels(SetupUI.CanHelp(Settings));
        }

        // offerSetup = open the setup window if Ollama or a model is missing.
        void CheckModels(bool offerSetup)
        {
            UI.ShowNotice(Lang.T("Checking Ollama..."));
            client.ListModels((installed, error) =>
            {
                if (this == null)
                    return;
                List<StartupIssue> modelIssues = StartupChecks.CheckModels(Settings, installed, error);
                bool ok = !StartupChecks.HasErrors(modelIssues);
                bool needsKokoro = SetupUI.NeedsKokoro(Settings);
                if ((!ok || needsKokoro) && offerSetup)
                {
                    OpenSetup(installed);
                    return;
                }
                if (ok)
                    modelIssues.Add(new StartupIssue(IssueLevel.Info, $"Ollama is running; models: {string.Join(", ", new[] { Settings.Actor.Model, Settings.Analyzer.Model, Settings.Evaluator.Model }.Distinct())}."));
                startup.Add(modelIssues, true);
                if (!ok)
                {
                    modelsProblem = installed == null ? "Ollama is not running (F1 for details)." : "A model is not installed (F1 for details).";
                    UI.ShowNotice(Lang.T(modelsProblem));
                    return;
                }

                UI.ShowNotice(Lang.F($"Loading {Settings.Actor.Model}..."));
                if (OwnOllama.IsNeeded(Settings))
                    StartCoroutine(UseOwnOllama());
                else
                    LoadModel();
            });
        }

        void LoadModel()
        {
            client.Warmup(Settings.Actor, warmed =>
            {
                if (this == null)
                    return;
                if (!warmed && ownOllama != null)
                {
                    LeaveOwnOllama("could not load the model");
                    LoadModel();
                    return;
                }
                modelsReady = warmed;
                modelsProblem = warmed ? null : "The model could not be loaded in Ollama (see the Console).";
                UI.ShowNotice(Lang.T(modelsProblem));
                if (warmed)
                    Debug.Log("[Ollama] The model is loaded" + (ownOllama?.Layers == null ? "." : $", {ownOllama.Layers} layers of it on the graphics card."));
            });
        }

        // Little graphics memory: the model is loaded by an Ollama with other settings. If anything about that
        // does not work, the player's own Ollama does it, only slower.
        IEnumerator UseOwnOllama()
        {
            ownOllama = OwnOllama.Start(Settings.SmallCard);
            if (ownOllama == null)
            {
                LoadModel();
                yield break;
            }
            // An earlier version of the game may have left the model there, and there is no room for two.
            bool unloaded = false;
            client.Unload(Settings.Actor.Model, () => unloaded = true);
            while (!unloaded)
                yield return null;

            client.UseServer(ownOllama.Url);
            List<string> models = null;
            float end = Time.realtimeSinceStartup + OwnOllamaWait;
            while (models == null && ownOllama.IsRunning && Time.realtimeSinceStartup < end)
            {
                bool answered = false;
                client.ListModels((installed, _) =>
                {
                    models = installed;
                    answered = true;
                });
                while (!answered)
                    yield return null;
                if (models == null)
                    yield return new WaitForSecondsRealtime(0.3f);
            }
            // The player may keep the models in a folder that only their own Ollama knows.
            if (models == null || StartupChecks.MissingModels(Settings, models).Count > 0)
                LeaveOwnOllama(models == null ? "does not answer" : "does not find the model");
            else
            {
                string text = $"This graphics card has {SystemInfo.graphicsMemorySize / 1024f:0.#} GB of memory, so the game runs its own Ollama with settings for little memory. Its log: {Path.Combine(Application.persistentDataPath, OwnOllama.LogName)}";
                Debug.Log("[Ollama] " + text);
                startup.Add(new List<StartupIssue> { new StartupIssue(IssueLevel.Info, text) }, true);
            }
            LoadModel();
        }

        void LeaveOwnOllama(string reason)
        {
            Debug.LogWarning($"[Ollama] The game's own Ollama {reason}; using the one at {Settings.OllamaUrl}.");
            ownOllama.Dispose();
            ownOllama = null;
            client.UseServer(Settings.OllamaUrl);
        }

        void OpenSetup(List<string> installed)
        {
            // The login screen is under it, unless somebody was very quick.
            var login = FindAnyObjectByType<LoginUI>();
            if (login != null)
                login.enabled = false;
            reading = true;
            SetPlayerControls(false);
            startup.Hide();
            setup.Open(Settings, client, installed, () =>
            {
                if (Speech != null && !Speech.UsingKokoro && KokoroPaths.IsInstalled(Settings))
                {
                    StartupIssue reloaded = Speech.Initialize(Data);
                    if (reloaded != null)
                        startup.Add(new List<StartupIssue> { reloaded }, false);
                }
                if (login != null)
                {
                    login.enabled = true;
                    reading = false;
                }
                else
                    CloseScreen();
                CheckModels(false);
            });
        }

        void Update()
        {
            if (analysing)
                estimate.Tick(Time.realtimeSinceStartup);
            // No login, conversation or other window is open.
            bool free = !IsInConversation && !IsExitPromptOpen && playerControls.All(b => b == null || b.enabled);
            controls.Follow(free, PlayerId);
            if (unread != null && !offered && free)
                OfferReport();
            // Nobody is talking and no report is being written: time to note what the last conversations were about.
            if (memories != null && modelsReady && current == null && !analysing && !retry.IsOpen)
                memories.WorkWhenIdle(AuthService.CurrentUserId, AuthService.CurrentUserName);
        }

        // Why this NPC cannot be talked to right now, or null if it can.
        public string UnavailableReason(string characterId)
        {
            if (client == null)
                return "The game data failed to load (F1 for details).";
            if (unavailable.Contains(characterId) || FindCharacter(characterId) == null)
                return "Setup problem with this character (F1 for details).";
            if (analysing)
                return "Your last conversation is still being analysed.";
            return modelsReady ? null : modelsProblem;
        }

        void OnDestroy()
        {
            currentNpcAnimator?.EndConversation();
            currentNpcAnimator = null;
            Speech?.StopAndDetach();
            memories?.Pause();
            current?.Close("quit");
            reportCall?.Abort();
            saveUnfinished?.Invoke();
            ownOllama?.Dispose();
            if (Instance == this)
                Instance = null;
        }

        public CharacterDefinition FindCharacter(string id)
        {
            return Data?.FindCharacter(id);
        }

        public void StartConversation(NpcInteractable npc)
        {
            // While the coach is busy the prompt in front of the character says so.
            if (IsInConversation || IsExitPromptOpen || analysing || client == null)
                return;

            string problem = UnavailableReason(npc.characterId);
            if (problem != null)
            {
                UI.ShowNotice(Lang.T(problem));
                return;
            }
            CharacterDefinition character = FindCharacter(npc.characterId);

            npc.FaceTowards(Camera.main != null ? Camera.main.transform.position : npc.transform.position);

            if (Data.Analysis.Techniques.Count == 0)
            {
                BeginConversation(npc, character, null);
                return;
            }
            reading = true;
            UI.SetInteractPrompt(null);
            SetPlayerControls(false);
            string preference = TechniquePreference + PlayerId;
            practice.Show(Data.Analysis, character.Name, Data.Analysis.FindTechnique(PlayerPrefs.GetString(preference)), technique =>
            {
                reading = false;
                PlayerPrefs.SetString(preference, technique?.Id ?? "");
                BeginConversation(npc, character, technique);
            }, CloseScreen);
        }

        // technique: what the player wants to practise, null = just talk.
        void BeginConversation(NpcInteractable npc, CharacterDefinition character, TechniqueDefinition technique)
        {
            ScenarioDefinition scenario = Data.FindScenario(npc.scenarioId, character.Id);
            memories?.Pause();
            hourglass.Hide();
            controls.Learned();
            currentTape = new ConversationTape(character, scenario, Data, client, RecallMemory(character), technique);
            current = currentTape.Session;
            SetPlayerControls(false);
            UI.Open(current, LanguageChoice.Translator);
            techniqueCard.Show(current, UI.Chat);
            // The voices only speak English, so in Bulgarian the mouth moves without sound.
            DialogSpeech speech = Lang.IsBulgarian ? null : Speech;
            speech?.Attach(current);
            currentNpcAnimator = npc.ConversationAnimator != null ? npc.ConversationAnimator : npc.GetComponent<NpcConversationAnimator>();
            currentNpcAnimator?.BeginConversation(current, speech, Camera.main != null ? Camera.main.transform : null);
        }

        // What this character remembers of the logged-in player, or null (guest, first meeting, memory off).
        MemoryRecall RecallMemory(CharacterDefinition character)
        {
            if (memories == null || string.IsNullOrEmpty(AuthService.CurrentUserId))
                return null;
            MemoryRecall memory = memories.Recall(AuthService.CurrentUserId, character);
            if (memory != null)
                Debug.Log($"[Dialog] {character.Name} remembers {memory.Memory.MeetingCount} earlier conversation(s) and {memory.Memory.Items.Count} thing(s), parted {memory.Feeling}, start {memory.StartChange:+0;-0;0}.");
            return memory;
        }

        // Called by ChatUI when the player closes the conversation window.
        public void EndConversation(string reason)
        {
            if (current == null)
                return;
            ConversationSession session = current;
            ConversationTape tape = currentTape;
            current = null;
            currentTape = null;
            techniqueCard.Hide();
            currentNpcAnimator?.EndConversation();
            currentNpcAnimator = null;
            Speech?.StopAndDetach();
            UI.Close();
            StartCoroutine(EnableControlsNextFrame());
            StartCoroutine(Analyse(session, tape, reason));
        }

        // Waits for the last turn's analysis, then evaluates and saves the conversation. The player walks around meanwhile.
        IEnumerator Analyse(ConversationSession session, ConversationTape tape, string reason)
        {
            string playerId = PlayerId;
            var reporter = new ConversationReporter(Data, client, history);
            estimate = new WaitEstimate(PlayerPrefs.GetString(EstimatePreference), LanguageChoice.Translator != null, Time.realtimeSinceStartup);
            if (session.IsAnalyzing)
            {
                StartAnalysing(session, () =>
                {
                    session.Close(reason);
                    Save(reporter.Build(ReportInput.FromSession(session, playerId), null, null), session.Character);
                });
                float giveUp = Time.realtimeSinceStartup + 60f;
                while (session.IsAnalyzing && Time.realtimeSinceStartup < giveUp)
                    yield return null;
            }
            session.Close(reason);
            Debug.Log($"[Dialog] Conversation with {session.Character.Name} ended ({session.EndReason}) after " +
                      $"{session.PlayerTurns} turn(s), rapport {session.Rapport.Value:0}, strikes {session.Rapport.Strikes}.");

            // Nothing was said: no report. An older one can still be opened.
            if (session.PlayerTurns == 0)
            {
                analysing = false;
                saveUnfinished = null;
                if (unread != null)
                    hourglass.ShowReady();
                else
                    hourglass.Hide();
                yield break;
            }

            ReportInput input = ReportInput.FromSession(session, playerId);
            StartAnalysing(session, () => Save(reporter.Build(input, null, null), session.Character));
            reportCall = reporter.Run(input, estimate.Wrote, result =>
            {
                reportCall = null;
                saveUnfinished = null;
                Debug.Log($"[Report] {result.CharacterName}: {result.Total}/{result.MaxTotal} " +
                          $"({string.Join(", ", result.Criteria.Select(c => $"{c.Id} {c.Score:0.0} [llm {(c.EvaluatorScore.HasValue ? c.EvaluatorScore.Value.ToString("0") : "-")}, labels {c.LabelScore:0.0}]"))})");
                Save(result, session.Character);
                Translate(result, () => FinishAnalysing(result, tape, playerId));
            });
        }

        void StartAnalysing(ConversationSession session, System.Action onQuit)
        {
            analysing = true;
            unread = null;
            saveUnfinished = onQuit;
            hourglass.ShowWaiting(session.Character.Name, estimate);
        }

        void FinishAnalysing(SessionReport result, ConversationTape tape, string playerId)
        {
            analysing = false;
            string times = estimate.Learn(result.EvaluatorOk);
            Debug.Log($"[Report] Next estimate (reading | per piece | pieces | translating): {times}");
            PlayerPrefs.SetString(EstimatePreference, times);
            // Logged out in the meantime: the report is saved, but it is nobody else's business.
            if (playerId != PlayerId)
            {
                hourglass.Hide();
                return;
            }
            unread = result;
            unreadTape = tape;
            offered = false;
            hourglass.ShowReady();
        }

        // The pop-up when a report is ready. "Later" leaves the card in the corner.
        void OfferReport()
        {
            offered = true;
            SetPlayerControls(false);
            exitConfirm.Ask(Lang.T("REPORT"), Lang.T("Your report is ready"), Lang.F($"Do you want to see how it went with {unread.CharacterName}?"),
                Lang.T("Later"), Lang.T("Open"), Lang.T("Enter  open      Esc  later"), () => OpenReport(), CloseExitConfirm);
        }

        // R during free play, or from the pop-up.
        public bool OpenReport()
        {
            if (unread == null || IsInConversation || IsExitPromptOpen)
                return false;
            reading = true;
            SetPlayerControls(false);
            hourglass.Hide();
            SessionReport shown = unread;
            ConversationTape tape = unreadTape;
            report.Show(shown, Data.Analysis, CloseScreen, line => TryAgain(shown, tape, line));
            unread = null;
            unreadTape = null;
            return true;
        }

        // From the report: the player says one of their lines differently. Nothing of it is saved.
        void TryAgain(SessionReport shown, ConversationTape tape, TurnRecord line)
        {
            // The characters' memory would share the model with it.
            memories?.Pause();
            report.Covered = true;
            retry.Show(Data, tape, shown, line, LanguageChoice.Translator, Lang.IsBulgarian ? null : Speech, () => report.Covered = false);
        }

        void Save(SessionReport result, CharacterDefinition character)
        {
            if (history == null)
                return;
            string path = history.Save(result, Settings.StoreTranscripts, out string error);
            if (path == null)
            {
                Debug.LogWarning("[Report] Session not saved: " + error);
                return;
            }
            Debug.Log("[Report] Saved " + path);
            if (result.PlayerId != HistoryStore.GuestId)
                memories?.Remember(result.PlayerId, character);
        }

        static string PlayerId => string.IsNullOrEmpty(AuthService.CurrentUserId) ? HistoryStore.GuestId : AuthService.CurrentUserId;

        // The coach writes in English; a Bulgarian player gets the feedback translated first.
        void Translate(SessionReport result, System.Action onDone)
        {
            if (LanguageChoice.Translator == null)
            {
                onDone();
                return;
            }
            estimate?.Translating();
            reportCall = ReportTranslator.Translate(LanguageChoice.Translator, result, () =>
            {
                reportCall = null;
                onDone();
            });
        }

        // Debug helper (Dialog > Debug > Show Last Report): reopens the newest saved session
        // so report layout changes can be checked without playing a whole conversation.
        public bool ShowLastReport()
        {
            // Logged in only: closing the report re-enables the player, which must not skip the login.
            if (history == null || IsInConversation || IsExitPromptOpen || analysing || string.IsNullOrEmpty(AuthService.CurrentUserId))
                return false;
            string playerId = AuthService.CurrentUserId;
            SessionReport last = history.LoadRecent(playerId, 1).FirstOrDefault();
            if (last == null)
                return false;
            last.CharacterName = FindCharacter(last.CharacterId)?.Name ?? last.CharacterId;
            last.PreviousTotal = history.LoadRecent(playerId, 2, last.CharacterId).Skip(1).Select(r => (int?)r.Total).FirstOrDefault();
            reading = true;
            SetPlayerControls(false);
            Translate(last, () => report.Show(last, Data.Analysis, CloseScreen));
            return true;
        }

        public void OpenExitConfirm()
        {
            if (IsInConversation || IsExitPromptOpen || exitConfirm == null)
                return;
            UI.SetInteractPrompt(null);
            SetPlayerControls(false);
            exitConfirm.Show(ReturnToLogin, CloseExitConfirm);
        }

        void CloseExitConfirm()
        {
            // Wait a frame so the Esc that closed the prompt isn't also seen by PlayerInteractor/MouseLook.
            StartCoroutine(EnableControlsNextFrame());
        }

        void ReturnToLogin()
        {
            Debug.Log("[Dialog] Returning to login menu from the bar door.");
            memories?.Pause();
            if (!analysing)
                hourglass.Hide();
            unread = null;
            unreadTape = null;
            AuthService.Logout();
            SetPlayerControls(false);
            if (FindAnyObjectByType<LoginUI>() == null)
                gameObject.AddComponent<LoginUI>();
        }

        // Progress over all saved sessions (P during free play). Logged-in players only, like
        // ShowLastReport: guests have no lasting history.
        public bool ShowProgress()
        {
            if (history == null || IsInConversation || IsExitPromptOpen || string.IsNullOrEmpty(AuthService.CurrentUserId))
                return false;
            List<SessionReport> sessions = history.LoadRecent(AuthService.CurrentUserId, int.MaxValue);
            reading = true;
            SetPlayerControls(false);
            string playerId = AuthService.CurrentUserId;
            // A conversation that is still being analysed would be remembered again right after forgetting.
            progress.Show(sessions, Data, Data.Analysis, CloseScreen,
                memories == null || analysing ? (System.Action)null : () => memories.ForgetPlayer(playerId));
            return true;
        }

        void CloseScreen()
        {
            reading = false;
            // Wait a frame so the key that closed the screen isn't also seen by MouseLook.
            StartCoroutine(EnableControlsNextFrame());
        }

        IEnumerator EnableControlsNextFrame()
        {
            yield return null;
            SetPlayerControls(true);
        }

        void SetPlayerControls(bool on)
        {
            foreach (Behaviour behaviour in playerControls)
            {
                if (behaviour != null)
                    behaviour.enabled = on;
            }
            if (!on)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }
    }
}
