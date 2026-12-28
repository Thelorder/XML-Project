using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace Dialog.Testing
{
    // Evaluator calibration (calibration.xml): fixed, fully scripted transcripts (both sides),
    // replayed through the turn analyzer + RapportModel and then scored by the FinalEvaluator,
    // exactly as in the game but without the Actor. Checks that scores separate:
    //   <Calibration character="maya" scenario="maya_blue_moon" minGap="30">
    //     <Transcript id="good" expect="high">  <Npc/> <Player/> ...  </Transcript>
    //     <Transcript id="bad" expect="low"> ... </Transcript>
    //     <Transcript id="average" character="marcus" scenario="..." min="45" max="72"> ... </Transcript>
    // Passes when min(high totals) - max(low totals) >= minGap and every total is within its own
    // min/max. Extremes alone are not enough: most real conversations end up in between.
    public class CalibrationRunner
    {
        readonly GameData data;
        readonly ILlmClient client;
        readonly Action<string> log;
        int failedLines;

        public CalibrationRunner(GameData data, ILlmClient client, Action<string> log)
        {
            this.data = data;
            this.client = client;
            this.log = log;
        }

        public void Run(XElement root, Action<bool> onDone)
        {
            CharacterDefinition character = data.FindCharacter((string)root.Attribute("character"));
            if (character == null)
            {
                log($"Unknown character '{(string)root.Attribute("character")}'.");
                onDone(false);
                return;
            }
            int minGap = (int?)root.Attribute("minGap") ?? 30;
            List<XElement> scripts = root.Elements("Transcript").ToList();
            var results = new List<KeyValuePair<XElement, SessionReport>>();
            failedLines = 0;

            RunNext(character, scripts, 0, results, () =>
            {
                log("");
                var high = results.Where(r => (string)r.Key.Attribute("expect") == "high").Select(r => r.Value.Total).ToList();
                var low = results.Where(r => (string)r.Key.Attribute("expect") == "low").Select(r => r.Value.Total).ToList();
                bool ok = true;
                if (high.Count > 0 && low.Count > 0)
                {
                    int gap = high.Min() - low.Max();
                    ok = gap >= minGap;
                    log($"{(ok ? "PASS" : "FAIL")}  gap between worst 'high' ({high.Min()}) and best 'low' ({low.Max()}) = {gap} (needs {minGap})");
                }
                foreach (var r in results)
                {
                    int min = (int?)r.Key.Attribute("min") ?? 0, max = (int?)r.Key.Attribute("max") ?? int.MaxValue;
                    if (r.Value.Total >= min && r.Value.Total <= max)
                        continue;
                    ok = false;
                    log($"FAIL  {(string)r.Key.Attribute("id")}: total {r.Value.Total} is outside {min}-{(max == int.MaxValue ? "" : max.ToString())}");
                }
                int evidence = results.Sum(r => r.Value.Criteria.Count(c => c.EvidenceLine > 0));
                int verified = results.Sum(r => r.Value.Criteria.Count(c => c.EvidenceVerified));
                log($"Evidence verified: {verified}/{evidence}");
                bool evaluatorOk = results.All(r => r.Value.EvaluatorOk);
                if (!evaluatorOk)
                    log("FAIL  the evaluator failed on at least one transcript");
                if (failedLines > 0)
                    log($"FAIL  {failedLines} player lines could not be analysed");
                onDone(ok && evaluatorOk && failedLines == 0);
            });
        }

        void RunNext(CharacterDefinition standard, List<XElement> scripts, int index,
            List<KeyValuePair<XElement, SessionReport>> results, Action done)
        {
            if (index >= scripts.Count)
            {
                done();
                return;
            }
            XElement script = scripts[index];
            string id = (string)script.Attribute("id");
            CharacterDefinition character = data.FindCharacter((string)script.Attribute("character")) ?? standard;
            var transcript = script.Elements()
                .Select(e => new ChatMessage(e.Name == "Npc" ? "assistant" : "user", e.Value.Trim()))
                .ToList();
            log($"--- {id} ({transcript.Count(m => m.role == "user")} player lines): analysing turns...");

            var replay = new TranscriptReplay(data, client, character);
            replay.Run(transcript, (turns, rapport) =>
            {
                failedLines += turns.Count(t => t.Failed);
                foreach (TurnAnalysis t in turns)
                    log($"   {t.Turn,2}. [{string.Join(", ", t.Breakdown.DefaultIfEmpty(t.Failed ? "FAILED: " + t.Error : "nothing"))}] -> {t.RapportAfter:0}");
                log("   evaluating...");

                var input = new ReportInput
                {
                    Character = character,
                    // The transcripts are written for one setting; the root or the transcript names it.
                    Scenario = data.FindScenario((string)(script.Attribute("scenario") ?? script.Parent.Attribute("scenario")), character.Id),
                    Transcript = transcript,
                    Turns = turns,
                    EndReason = (string)script.Attribute("end") ?? ConversationSession.EndTurnLimit,
                    Started = DateTime.Now,
                    Ended = DateTime.Now,
                    PlayerTurns = transcript.Count(m => m.role == "user"),
                    FinalRapport = rapport.Value,
                    Strikes = rapport.Strikes,
                    PlayerId = "calibration",
                };
                new ConversationReporter(data, client, null).Run(input, null, report =>
                {
                    Print(id, (string)script.Attribute("expect") ?? $"{(string)script.Attribute("min")}-{(string)script.Attribute("max")}", report);
                    results.Add(new KeyValuePair<XElement, SessionReport>(script, report));
                    RunNext(standard, scripts, index + 1, results, done);
                });
            });
        }

        void Print(string id, string expect, SessionReport r)
        {
            log($"   {id} (expect {expect}): total {r.Total}/{r.MaxTotal}, final rapport {r.FinalRapport:0}, strikes {r.Strikes}" +
                (r.EvaluatorOk ? "" : "   EVALUATOR FAILED: " + r.EvaluatorError));
            foreach (CriterionScore c in r.Criteria)
            {
                string llm = c.EvaluatorScore.HasValue ? c.EvaluatorScore.Value.ToString("0") : "-";
                string evidence = c.EvidenceLine > 0 ? $" line {c.EvidenceLine}{(c.EvidenceVerified ? "" : " (unverified)")}" : "";
                log($"     {c.Id,-18} {c.Score:0.0}  (llm {llm}, labels {c.LabelScore:0.0}){evidence}");
            }
            if (r.EvaluatorOk)
            {
                log("     overview: " + r.Overview);
                log("     flagged: " + string.Join(", ", r.Turns.Where(t => t.Flags.Count > 0).Select(t => "#" + t.Number)));
            }
        }
    }

    // Labels every player line of a fixed transcript in order, as the game would have done
    // turn by turn, and applies the rapport model. No Actor involved.
    public class TranscriptReplay
    {
        readonly TurnAnalyzer analyzer;
        readonly RapportModel rapport;

        public TranscriptReplay(GameData data, ILlmClient client, CharacterDefinition character)
        {
            analyzer = new TurnAnalyzer(client, data.Settings.Analyzer, character, data.Analysis);
            rapport = new RapportModel(character, data.Analysis);
        }

        public void Run(IReadOnlyList<ChatMessage> transcript, Action<List<TurnAnalysis>, RapportModel> onDone)
        {
            var turns = new List<TurnAnalysis>();
            Step(transcript, 0, 0, turns, () => onDone(turns, rapport));
        }

        void Step(IReadOnlyList<ChatMessage> transcript, int index, int turn, List<TurnAnalysis> turns, Action done)
        {
            while (index < transcript.Count && transcript[index].role != "user")
                index++;
            if (index >= transcript.Count)
            {
                done();
                return;
            }
            int next = index + 1;
            int number = turn + 1;
            analyzer.Analyze(transcript, index, number, result =>
            {
                if (!result.Failed)
                    rapport.Apply(result);
                turns.Add(result);
                Step(transcript, next, number, turns, done);
            });
        }
    }
}
