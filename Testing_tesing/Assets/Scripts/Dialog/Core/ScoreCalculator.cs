using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // Turns labels and evaluator verdicts into the report's numbers. Every constant comes from
    // analysis.xml (<Report>, <Scoring>, behaviour criteria) and the character's rubric.
    //
    // Label score of a criterion (1..5):
    //   points = sum of the rapport points of every finding linked to that criterion
    //   score  = base + (points / minTurns) / pointsPerStep, clamped to 1..5
    //   base   = the criterion's own <Start>, else cleanScore for criteria that can only lose
    //            points (never crossing a boundary is full marks), else neutralScore
    //   Always the character's minTurns, never the real length: leaving early can't give a top
    //   score, and a good conversation isn't worth less for going on longer.
    // Blended score = evaluatorWeight * evaluator + (1 - evaluatorWeight) * label.
    // Every strike lowers the highest possible boundaries score (both halves) by strikePenalty.
    // Total = sum of weight * (score - 1) / 4 * totalScore, i.e. all 1s = 0, all 5s = totalScore.
    public static class ScoreCalculator
    {
        public static float LabelScore(Criterion criterion, IReadOnlyList<TurnAnalysis> turns,
            CharacterDefinition character, AnalysisDefinition analysis)
        {
            ReportRules rules = analysis.Report;
            float points = CriterionPoints(criterion.Id, turns, character, analysis);
            int divisor = Math.Max(character.Rules.MinTurns, 1);
            if (!rules.StartScores.TryGetValue(criterion.Id, out float baseScore))
                baseScore = CanGainPoints(criterion.Id, character, analysis) ? rules.NeutralScore : rules.CleanScore;
            return Math.Min(Clamp(baseScore + points / divisor / rules.PointsPerStep), Limit(criterion.Id, turns, analysis));
        }

        // A conversation that ended after two insults is not "mostly respectful", however short it was.
        static float Limit(string criterionId, IReadOnlyList<TurnAnalysis> turns, AnalysisDefinition analysis)
        {
            return criterionId == analysis.Scoring.BoundaryCriterion
                ? Clamp(5f - analysis.Report.StrikePenalty * turns.Count(t => t.Strike)) : 5f;
        }

        // evaluator may be null or failed: the scores then come from the labels only.
        public static List<CriterionScore> Score(CharacterDefinition character, AnalysisDefinition analysis,
            IReadOnlyList<TurnAnalysis> turns, EvaluatorResult evaluator)
        {
            bool useEvaluator = evaluator != null && !evaluator.Failed;
            float w = analysis.Report.EvaluatorWeight;
            var scores = new List<CriterionScore>();
            foreach (Criterion c in character.Rubric.Criteria)
            {
                var score = new CriterionScore
                {
                    Id = c.Id,
                    Label = c.Label,
                    Weight = c.Weight,
                    LabelScore = Round(LabelScore(c, turns, character, analysis)),
                };
                CriterionVerdict verdict = null;
                if (useEvaluator && evaluator.Criteria.TryGetValue(c.Id, out verdict))
                {
                    score.EvaluatorScore = Math.Min(verdict.Score, Limit(c.Id, turns, analysis));
                    score.Comment = verdict.Comment;
                    // Praise for the character's own words earns nothing.
                    if (verdict.WrongSpeaker && verdict.Score > score.LabelScore)
                    {
                        score.EvaluatorScore = score.LabelScore;
                        score.Comment = null;
                    }
                    score.EvidenceLine = verdict.Line;
                    score.EvidenceQuote = verdict.Quote;
                    score.EvidenceVerified = verdict.Verified;
                }
                score.Score = Round(verdict != null ? w * score.EvaluatorScore.Value + (1 - w) * score.LabelScore : score.LabelScore);
                scores.Add(score);
            }
            return scores;
        }

        public static int Total(IEnumerable<CriterionScore> scores, int totalScore)
        {
            float sum = scores.Sum(s => s.Weight * (s.Score - 1f) / 4f);
            return (int)Math.Round(Math.Max(0f, Math.Min(1f, sum)) * totalScore);
        }

        // Rapport points of everything in the conversation that counts towards this criterion.
        static float CriterionPoints(string criterionId, IReadOnlyList<TurnAnalysis> turns,
            CharacterDefinition character, AnalysisDefinition analysis)
        {
            AnalysisScoring scoring = analysis.Scoring;
            var rewardedTriggers = new HashSet<string>();
            var paidOnce = new HashSet<string>();
            float points = 0;
            foreach (TurnAnalysis t in turns)
            {
                if (t.Failed)
                    continue;
                foreach (BehaviourHit hit in t.Behaviours)
                {
                    if (analysis.FindBehaviour(hit.Tag)?.Criterion == criterionId && RapportModel.PaysAgain(analysis, paidOnce, hit.Tag))
                        points += RapportModel.PointsFor(character, analysis, hit.Tag);
                }
                if (scoring.TriggerCriterion == criterionId)
                {
                    foreach (TriggerHit hit in t.Triggers)
                    {
                        int strength = character.Triggers.Find(x => x.Id == hit.Id)?.Strength ?? 1;
                        bool repeat = hit.HandledWell && !rewardedTriggers.Add(hit.Id);
                        points += strength * (!hit.HandledWell ? scoring.TriggerBadly : repeat ? scoring.TriggerRepeatWell : scoring.TriggerWell);
                    }
                }
                if (scoring.BoundaryCriterion == criterionId && t.BoundaryCrossed != null)
                {
                    Boundary b = character.Boundaries.Find(x => x.Id == t.BoundaryCrossed);
                    points += RapportModel.BoundaryPoints(scoring, b?.Severity);
                }
                if (scoring.CueCriterion == criterionId)
                {
                    if (t.Cue == "noticed") points += scoring.CueNoticed;
                    if (t.Cue == "missed") points += scoring.CueMissed;
                }
            }
            return points;
        }

        // Whether anything linked to the criterion is worth positive points.
        static bool CanGainPoints(string criterionId, CharacterDefinition character, AnalysisDefinition analysis)
        {
            AnalysisScoring scoring = analysis.Scoring;
            return analysis.Behaviours.Any(b => b.Criterion == criterionId && RapportModel.PointsFor(character, analysis, b.Id) > 0)
                || (scoring.TriggerCriterion == criterionId && scoring.TriggerWell > 0)
                || (scoring.CueCriterion == criterionId && scoring.CueNoticed > 0);
        }

        static float Clamp(float score)
        {
            return Math.Max(1f, Math.Min(5f, score));
        }

        static float Round(float score)
        {
            return (float)Math.Round(score, 1);
        }
    }
}
