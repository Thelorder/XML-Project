using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // Everything the report needs about a finished conversation. Comes from a
    // ConversationSession in the game, or from a replayed transcript in the tests.
    public class ReportInput
    {
        public CharacterDefinition Character;
        public ScenarioDefinition Scenario;
        public IReadOnlyList<ChatMessage> Transcript;
        public IReadOnlyList<TurnAnalysis> Turns;
        public string EndReason;
        public DateTime Started;
        public DateTime Ended;
        public int PlayerTurns;
        public float FinalRapport;
        public int Strikes;
        public string PlayerId;
        // How much warmer or cooler than usual the character started, because of last time.
        public int StartChange;
        // What the evaluator should know about earlier conversations, or null.
        public string Background;
        // What the player had chosen to practise, or null.
        public TechniqueDefinition Technique;

        public static ReportInput FromSession(ConversationSession s, string playerId)
        {
            return new ReportInput
            {
                Character = s.Character,
                Scenario = s.Scenario,
                Transcript = s.Transcript,
                Turns = s.Turns,
                EndReason = s.EndReason,
                Started = s.StartedAt,
                Ended = s.EndedAt == default(DateTime) ? DateTime.Now : s.EndedAt,
                PlayerTurns = s.PlayerTurns,
                FinalRapport = s.Rapport.Value,
                Strikes = s.Rapport.Strikes,
                PlayerId = playerId,
                StartChange = s.Rapport.StartChange,
                Technique = s.Technique,
                Background = s.Memory == null ? null
                    : $"{s.Character.Name} and the player have talked before. They parted on {(s.Memory.Feeling == RapportModel.Warm ? "good" : s.Memory.Feeling == RapportModel.Cold ? "bad" : "neutral")} terms, so {s.Character.Name} started this conversation {(s.Rapport.StartChange > 0 ? "a little warmer than with a stranger" : s.Rapport.StartChange < 0 ? "more reserved than with a stranger" : "as usual")}. Judge only what the player did this time.",
            };
        }
    }

    // End of a conversation: history -> recurring patterns -> Evaluator LLM -> scores -> SessionReport.
    // If the evaluator fails, the report is still produced from the per-turn labels alone.
    public class ConversationReporter
    {
        readonly GameData data;
        readonly ILlmClient client;
        // null = no history (patterns and "last time" are skipped).
        readonly HistoryStore history;

        public ConversationReporter(GameData data, ILlmClient client, HistoryStore history)
        {
            this.data = data;
            this.client = client;
            this.history = history;
        }

        public ILlmCall Run(ReportInput input, Action<int> onProgress, Action<SessionReport> onDone)
        {
            AnalysisDefinition analysis = data.Analysis;
            List<SessionReport> previous = history?.LoadRecent(input.PlayerId, analysis.Report.PatternSessions)
                ?? new List<SessionReport>();
            List<PatternInfo> patterns = FindPatterns(previous, input.Turns, analysis);
            int? previousTotal = history?.LoadRecent(input.PlayerId, 1, input.Character.Id)
                .Select(r => (int?)r.Total).FirstOrDefault();

            var evaluator = new FinalEvaluator(client, data.Settings.Evaluator, input.Character, input.Scenario, analysis) { Background = input.Background, Technique = input.Technique };
            var call = new RetryCall();
            void Evaluate(int attempt) => call.Current = evaluator.Evaluate(input.Transcript, input.Turns, input.EndReason, patterns, onProgress, result =>
            {
                if (result.Failed)
                    DialogLog.Warning("[Evaluator] " + result.Error + (result.RawJson != null ? "\n" + result.RawJson : ""));
                // The graphics driver sometimes drops a request; without this the player gets no feedback at all.
                if (result.Failed && attempt < MaxAttempts && !call.Aborted)
                {
                    Evaluate(attempt + 1);
                    return;
                }
                SessionReport report = Build(input, result, patterns);
                report.PreviousTotal = previousTotal;
                onDone(report);
            });
            Evaluate(1);
            return call;
        }

        const int MaxAttempts = 2;

        // Aborts whichever attempt is running.
        class RetryCall : ILlmCall
        {
            public ILlmCall Current;
            public bool Aborted { get; private set; }

            public void Abort()
            {
                Aborted = true;
                Current?.Abort();
            }
        }

        // Builds the report without calling the evaluator (tests, or as a fallback).
        public SessionReport Build(ReportInput input, EvaluatorResult evaluator, List<PatternInfo> patterns)
        {
            CharacterDefinition c = input.Character;
            AnalysisDefinition analysis = data.Analysis;
            bool ok = evaluator != null && !evaluator.Failed;

            var report = new SessionReport
            {
                Id = $"{input.Started:yyyyMMdd-HHmmss}-{c.Id}",
                PlayerId = HistoryStore.SafeId(input.PlayerId),
                CharacterId = c.Id,
                CharacterName = c.Name,
                ScenarioId = input.Scenario?.Id,
                Difficulty = c.Difficulty,
                Technique = input.Technique?.Id,
                Started = input.Started,
                Ended = input.Ended,
                EndReason = input.EndReason,
                PlayerTurns = input.PlayerTurns,
                MinTurns = c.Rules.MinTurns,
                MaxTurns = c.Rules.MaxTurns,
                StartRapport = c.Rapport.Start + input.StartChange,
                StartChange = input.StartChange,
                FinalRapport = input.FinalRapport,
                Strikes = input.Strikes,
                MaxStrikes = c.Rules.MaxBoundaryStrikes,
                ColdBelow = c.Rapport.ColdBelow,
                WarmAbove = c.Rapport.WarmAbove,
                MaxTotal = c.Rubric.TotalScore,
                EvaluatorOk = ok,
                EvaluatorError = ok ? null : evaluator?.Error ?? "not run",
                Patterns = patterns ?? new List<PatternInfo>(),
                Opening = input.Transcript.Count > 0 ? input.Transcript[0].content : null,
            };

            report.Criteria = ScoreCalculator.Score(c, analysis, input.Turns, ok ? evaluator : null);
            report.Total = ScoreCalculator.Total(report.Criteria, c.Rubric.TotalScore);

            if (ok)
            {
                report.Overview = evaluator.Overview;
                report.Strengths = evaluator.Strengths;
                report.Weaknesses = evaluator.Weaknesses;
                report.Recommendation = evaluator.Recommendation;
                report.RewriteLine = evaluator.RewriteLine;
                report.RewriteText = evaluator.RewriteText;
            }

            BuildTurns(report, input, ok ? evaluator : null);
            return report;
        }

        void BuildTurns(SessionReport report, ReportInput input, EvaluatorResult evaluator)
        {
            AnalysisDefinition analysis = data.Analysis;
            var transcript = input.Transcript;
            float rapport = report.StartRapport;
            int number = 0;

            for (int i = 0; i < transcript.Count; i++)
            {
                if (transcript[i].role != "user")
                    continue;
                number++;
                TurnAnalysis t = input.Turns.FirstOrDefault(x => x.MessageIndex == i);
                var record = new TurnRecord
                {
                    Number = number,
                    Line = i + 1,
                    Player = transcript[i].content,
                    PlayerShown = transcript[i].shown,
                    Voice = transcript[i].voice,
                    Npc = i + 1 < transcript.Count && transcript[i + 1].role == "assistant" ? transcript[i + 1].content : null,
                    NpcShown = i + 1 < transcript.Count && transcript[i + 1].role == "assistant" ? transcript[i + 1].shown : null,
                    AnalysisFailed = t == null || t.Failed,
                    RapportAfter = rapport,
                };
                if (t != null && !t.Failed)
                {
                    rapport = t.RapportAfter;
                    record.RapportAfter = t.RapportAfter;
                    record.Delta = t.RapportDelta;
                    record.Strike = t.Strike;
                    record.Cue = t.Cue;
                    record.Boundary = t.BoundaryCrossed;
                    record.Tags = t.Behaviours.Select(b => b.Tag).ToList();
                    record.Triggers = t.Triggers.ToList();
                    record.Technique = input.Technique != null && input.Technique.IsUsedIn(t);
                    record.Moment = t.Moment;
                    foreach (string tag in record.Tags)
                    {
                        report.TagCounts.TryGetValue(tag, out int n);
                        report.TagCounts[tag] = n + 1;
                    }
                }
                if (evaluator != null)
                    record.Flags = evaluator.Flagged.Where(f => f.Key == record.Line).Select(f => f.Value).ToList();

                record.Flagged = record.Strike || record.Flags.Count > 0 || record.Cue == "missed"
                    || record.Boundary != null || record.Triggers.Any(h => !h.HandledWell)
                    || record.Tags.Any(tag => analysis.FindBehaviour(tag)?.Polarity == "negative");
                report.Turns.Add(record);
            }
        }

        // A negative behaviour is a pattern when it showed up in at least patternMinSessions of the
        // player's last patternSessions conversations (any character).
        public static List<PatternInfo> FindPatterns(IReadOnlyList<SessionReport> previous,
            IReadOnlyList<TurnAnalysis> current, AnalysisDefinition analysis)
        {
            var patterns = new List<PatternInfo>();
            if (previous.Count == 0)
                return patterns;
            var now = new HashSet<string>(current.Where(t => !t.Failed).SelectMany(t => t.Behaviours.Select(b => b.Tag)));
            foreach (BehaviourDefinition b in analysis.Behaviours.Where(b => b.Polarity == "negative"))
            {
                int sessions = previous.Count(r => r.TagCounts.TryGetValue(b.Id, out int n) && n > 0);
                if (sessions >= analysis.Report.PatternMinSessions)
                    patterns.Add(new PatternInfo { Behaviour = b.Id, Sessions = sessions, OutOf = previous.Count, Repeated = now.Contains(b.Id) });
            }
            return patterns.OrderByDescending(p => p.Sessions).ToList();
        }
    }
}
