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
        public bool IsInConversation => current != null || reporting;
        public bool IsExitPromptOpen => exitConfirm != null && exitConfirm.IsOpen;

        // Disabled while a conversation is open.
        [SerializeField] private Behaviour[] playerControls;

        OllamaClient client;
        ConversationSession current;
        NpcConversationAnimator currentNpcAnimator;
        ReportUI report;
        ExitConfirmUI exitConfirm;
        ProgressUI progress;
        HistoryStore history;
        // What the characters remember of the player; null when switched off in settings.xml.
        MemoryKeeper memories;
        // Between the end of a conversation and closing its report.
        bool reporting;
        // The models are still working on the report.
        bool evaluating;
        ILlmCall reportCall;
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
                UI.Voice.SetUp(Data, client, new VoiceStore(Path.Combine(Application.persistentDataPath, "voice"),
                    Path.Combine(Application.streamingAssetsPath, "Dialog", "Schemas", "voice.xsd")));
            }

            UI.ShowNotice(Lang.T("Checking Ollama..."));
            client.ListModels((installed, error) =>
            {
                if (this == null)
                    return;
                List<StartupIssue> modelIssues = StartupChecks.CheckModels(Settings, installed, error);
                bool ok = !StartupChecks.HasErrors(modelIssues);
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
                client.Warmup(Settings.Actor, warmed =>
                {
                    if (this == null)
                        return;
                    modelsReady = warmed;
                    modelsProblem = warmed ? null : "The model could not be loaded in Ollama (see the Console).";
                    UI.ShowNotice(Lang.T(modelsProblem));
                });
            });
        }

        // Nobody is talking and no report is being written: time to note what the last conversations were about.
        void Update()
        {
            if (memories != null && modelsReady && current == null && !evaluating)
                memories.WorkWhenIdle(AuthService.CurrentUserId, AuthService.CurrentUserName);
        }

        // Why this NPC cannot be talked to right now, or null if it can.
        public string UnavailableReason(string characterId)
        {
            if (client == null)
                return "The game data failed to load (F1 for details).";
            if (unavailable.Contains(characterId) || FindCharacter(characterId) == null)
                return "Setup problem with this character (F1 for details).";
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
            if (Instance == this)
                Instance = null;
        }

        public CharacterDefinition FindCharacter(string id)
        {
            return Data?.FindCharacter(id);
        }

        public void StartConversation(NpcInteractable npc)
        {
            if (IsInConversation || IsExitPromptOpen || client == null)
                return;

            string problem = UnavailableReason(npc.characterId);
            if (problem != null)
            {
                UI.ShowNotice(Lang.T(problem));
                return;
            }
            CharacterDefinition character = FindCharacter(npc.characterId);

            npc.FaceTowards(Camera.main != null ? Camera.main.transform.position : npc.transform.position);

            ScenarioDefinition scenario = Data.FindScenario(npc.scenarioId, character.Id);
            memories?.Pause();
            current = new ConversationSession(character, scenario, Data, client, RecallMemory(character));
            SetPlayerControls(false);
            UI.Open(current, LanguageChoice.Translator);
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
            current = null;
            reporting = evaluating = true;
            currentNpcAnimator?.EndConversation();
            currentNpcAnimator = null;
            Speech?.StopAndDetach();
            UI.Close();
            StartCoroutine(FinishConversation(session, reason));
        }

        // Waits for the last turn's analysis, then evaluates, saves and shows the report.
        IEnumerator FinishConversation(ConversationSession session, string reason)
        {
            report.ShowProgress(session.Character.Name);
            if (session.IsAnalyzing)
            {
                report.SetProgressStatus("Finishing the last message");
                float giveUp = Time.realtimeSinceStartup + 60f;
                while (session.IsAnalyzing && Time.realtimeSinceStartup < giveUp)
                    yield return null;
            }
            session.Close(reason);
            Debug.Log($"[Dialog] Conversation with {session.Character.Name} ended ({session.EndReason}) after " +
                      $"{session.PlayerTurns} turn(s), rapport {session.Rapport.Value:0}, strikes {session.Rapport.Strikes}.");

            // Nothing was said: no report.
            if (session.PlayerTurns == 0)
            {
                report.Hide();
                evaluating = false;
                FinishReporting();
                yield break;
            }

            string playerId = string.IsNullOrEmpty(AuthService.CurrentUserId) ? HistoryStore.GuestId : AuthService.CurrentUserId;
            var reporter = new ConversationReporter(Data, client, history);
            report.SetProgressStatus("Reading the transcript");
            reportCall = reporter.Run(ReportInput.FromSession(session, playerId), report.SetProgress, result =>
            {
                reportCall = null;
                evaluating = false;
                Debug.Log($"[Report] {result.CharacterName}: {result.Total}/{result.MaxTotal} " +
                          $"({string.Join(", ", result.Criteria.Select(c => $"{c.Id} {c.Score:0.0} [llm {(c.EvaluatorScore.HasValue ? c.EvaluatorScore.Value.ToString("0") : "-")}, labels {c.LabelScore:0.0}]"))})");
                if (history != null)
                {
                    string path = history.Save(result, Settings.StoreTranscripts, out string error);
                    if (path != null)
                        Debug.Log("[Report] Saved " + path);
                    else
                        Debug.LogWarning("[Report] Session not saved: " + error);
                    if (path != null && playerId != HistoryStore.GuestId)
                        memories?.Remember(playerId, session.Character);
                }
                ShowReport(result);
            });
        }

        // The coach writes in English; a Bulgarian player gets the feedback translated first.
        void ShowReport(SessionReport result)
        {
            if (LanguageChoice.Translator == null)
            {
                report.Show(result, Data.Analysis, FinishReporting);
                return;
            }
            report.SetProgressStatus("Translating the feedback");
            reportCall = ReportTranslator.Translate(LanguageChoice.Translator, result, () =>
            {
                reportCall = null;
                report.Show(result, Data.Analysis, FinishReporting);
            });
        }

        // Debug helper (Dialog > Debug > Show Last Report): reopens the newest saved session
        // so report layout changes can be checked without playing a whole conversation.
        public bool ShowLastReport()
        {
            // Logged in only: closing the report re-enables the player, which must not skip the login.
            if (history == null || IsInConversation || IsExitPromptOpen || string.IsNullOrEmpty(AuthService.CurrentUserId))
                return false;
            string playerId = AuthService.CurrentUserId;
            SessionReport last = history.LoadRecent(playerId, 1).FirstOrDefault();
            if (last == null)
                return false;
            last.CharacterName = FindCharacter(last.CharacterId)?.Name ?? last.CharacterId;
            last.PreviousTotal = history.LoadRecent(playerId, 2, last.CharacterId).Skip(1).Select(r => (int?)r.Total).FirstOrDefault();
            reporting = true;
            SetPlayerControls(false);
            report.ShowProgress(last.CharacterName);
            ShowReport(last);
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
            reporting = true;
            SetPlayerControls(false);
            string playerId = AuthService.CurrentUserId;
            progress.Show(sessions, Data, Data.Analysis, FinishReporting,
                memories == null ? (System.Action)null : () => memories.ForgetPlayer(playerId));
            return true;
        }

        void FinishReporting()
        {
            reporting = false;
            // Wait a frame so the key that closed the report isn't also seen by MouseLook.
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
