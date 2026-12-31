using System;
using System.Collections.Generic;

namespace Dialog
{
    // How the character currently feels about the player (0..100) and how many times
    // the player crossed a boundary. Pure arithmetic over the analyzer's labels;
    // every number comes from analysis.xml or the character's XML.
    public class RapportModel
    {
        public const string Cold = "cold";
        public const string Neutral = "neutral";
        public const string Warm = "warm";

        public float Value { get; private set; }
        // How far the starting value differs from the character's usual one.
        public int StartChange { get; }
        public int Strikes { get; private set; }
        public int MaxStrikes => character.Rules.MaxBoundaryStrikes;
        public bool StruckOut => Strikes >= MaxStrikes;
        // The one free slip of this conversation is used up.
        public bool Warned { get; private set; }
        // Rapport fell so low the character won't continue.
        public bool Lost => Value <= character.Rapport.LeaveBelow;

        public string Band => Value < character.Rapport.ColdBelow ? Cold
            : Value > character.Rapport.WarmAbove ? Warm
            : Neutral;

        readonly CharacterDefinition character;
        readonly AnalysisDefinition analysis;
        readonly HashSet<string> rewardedTriggers = new HashSet<string>();
        // Once the player has acknowledged how the character feels, later "missed" verdicts are
        // ignored: the analyzer tends to keep reporting the same old hint as missed.
        bool cueNoticed;
        // Behaviours with once="true" that already had their effect.
        readonly HashSet<string> paidOnce = new HashSet<string>();
        // Boundaries with onceIsFine that were touched once.
        readonly HashSet<string> touched = new HashSet<string>();
        // Topics with one careless word that was let go.
        readonly HashSet<string> forgiven = new HashSet<string>();
        // They were thrown out last time.
        readonly bool partedBadly;
        bool warnedLastTurn;
        // The latest line hurt them, and they had noticed it when they answered; or it showed them real
        // understanding. A loss the character did not see coming stays out of the conversation: "I don't
        // appreciate being talked to like that" one line late, after a friendly answer, came out of nowhere.
        public bool Hurt { get; private set; }
        public bool Touched { get; private set; }
        // Gestures the player already used; repeating one earns nothing.
        readonly HashSet<string> seenGestures = new HashSet<string>();

        // startChange: what is left of the last conversation (MemoryRecall); the character starts warmer or cooler.
        public RapportModel(CharacterDefinition character, AnalysisDefinition analysis, int startChange = 0)
        {
            this.character = character;
            this.analysis = analysis;
            Value = Math.Max(character.Rapport.LeaveBelow + 5, Math.Min(100, character.Rapport.Start + startChange));
            StartChange = (int)Value - character.Rapport.Start;
            partedBadly = startChange < 0 && startChange <= -analysis.Memory.MaxStartChange;
        }

        // Applies one analysed turn, fills its Delta/Breakdown fields and returns the delta.
        public int Apply(TurnAnalysis turn)
        {
            AnalysisScoring scoring = analysis.Scoring;
            int delta = 0;
            ActionRules.Apply(turn, Band, analysis, seenGestures);
            // The first line answers a greeting: "quick question, cats or dogs?" There is no subject yet to change.
            if (turn.Turn == 1)
                turn.Behaviours.RemoveAll(h => h.Tag == "changes_subject");
            int empathy = 0;

            foreach (BehaviourHit hit in turn.Behaviours)
            {
                int points = PaysAgain(analysis, paidOnce, hit.Tag) ? PointsFor(hit.Tag) : 0;
                bool strike = analysis.FindBehaviour(hit.Tag)?.Strike ?? false;
                if (points != 0 || strike)
                    turn.Breakdown.Add($"{hit.Tag} {points:+0;-0}{(strike ? " (strike)" : "")}");
                turn.Strike |= strike;
                delta += points;
                if (scoring.CueCriterion != null && analysis.FindBehaviour(hit.Tag)?.Criterion == scoring.CueCriterion)
                    empathy += points;
            }

            // "So how did you end up here?" touches his injury, but how could they know?
            if (scoring.TriggerForgiveFirst && !turn.Strike && turn.BoundaryCrossed == null && turn.Behaviours.TrueForAll(h => PointsFor(h.Tag) >= 0))
            {
                foreach (TriggerHit hit in turn.Triggers.FindAll(t => !t.HandledWell && forgiven.Add(t.Id)))
                {
                    turn.Triggers.Remove(hit);
                    turn.Breakdown.Add($"trigger {hit.Id} (first time, no harm meant) 0");
                }
            }

            foreach (TriggerHit hit in turn.Triggers)
            {
                Trigger trigger = character.Triggers.Find(t => t.Id == hit.Id);
                // Interest pays off once; mishandling a sore spot hurts every time (but see above).
                bool repeat = hit.HandledWell && !rewardedTriggers.Add(hit.Id);
                int perStrength = !hit.HandledWell ? scoring.TriggerBadly
                    : repeat ? scoring.TriggerRepeatWell
                    : scoring.TriggerWell;
                int points = trigger.Strength * perStrength;
                if (points != 0)
                    turn.Breakdown.Add($"trigger {hit.Id} ({(hit.HandledWell ? "well" : "badly")}) {points:+0;-0}");
                delta += points;
            }

            // The model sees one message at a time and cannot count; an unkind one gets no free pass.
            if (turn.BoundaryCrossed != null && character.Boundaries.Find(b => b.Id == turn.BoundaryCrossed).OnceIsFine
                && touched.Add(turn.BoundaryCrossed) && !turn.Strike && turn.Behaviours.TrueForAll(h => PointsFor(h.Tag) >= 0))
                turn.BoundaryCrossed = null;

            if (turn.BoundaryCrossed != null)
            {
                Boundary boundary = character.Boundaries.Find(b => b.Id == turn.BoundaryCrossed);
                int points = BoundaryPoints(scoring, boundary.Severity);
                // Well-meant advice or one question too personal: the player gets to notice and
                // do better. Insults and the like in the same message still make it a strike.
                turn.Warning = !turn.Strike && !Warned && scoring.WarnFirst.Contains(boundary.Severity);
                turn.Strike |= !turn.Warning;
                turn.Breakdown.Add($"boundary {boundary.Id} {points:+0;-0} ({(turn.Warning ? "warning" : "strike")})");
                delta += points;
            }
            Warned |= turn.Warning;
            warnedLastTurn = turn.Warning;

            // At most one strike per message, even if it is both hostile and crosses a boundary.
            if (turn.Strike)
                Strikes++;

            if (turn.Cue == "missed" && cueNoticed)
                turn.Cue = "none";
            if (turn.Cue == "noticed")
                cueNoticed = true;
            // One act, one price: whoever talks about something else has missed the hint with the very same line.
            // To the character it feels as bad as before.
            int alreadyPaid = turn.Cue == "missed" && turn.Behaviours.Exists(h => h.Tag == "changes_subject" && PointsFor(h.Tag) < 0) ? scoring.CueMissed : 0;
            if (alreadyPaid != 0)
                turn.Breakdown.Add("cue missed (same line) 0");
            else if (turn.Cue == "noticed" || turn.Cue == "missed")
            {
                int points = turn.Cue == "noticed" ? scoring.CueNoticed : scoring.CueMissed;
                turn.Breakdown.Add($"cue {turn.Cue} {points:+0;-0}");
                delta += points;
            }

            Hurt = turn.Noticed && delta + alreadyPaid <= -analysis.Moods.StrongChange;
            Touched = delta > 0 && (turn.Cue == "noticed" || empathy >= analysis.Moods.StrongChange);

            float share = GainShare();
            if (delta > 0 && share != 1f)
            {
                delta = Math.Max(1, (int)Math.Round(delta * share, MidpointRounding.AwayFromZero));
                turn.Breakdown.Add($"x{share.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}");
            }
            delta = Math.Max(-scoring.MaxTurnChange, Math.Min(scoring.MaxTurnChange, delta));
            float before = Value;
            Value = Math.Max(0f, Math.Min(100f, Value + delta));

            turn.RapportDelta = (int)Math.Round(Value - before);
            turn.RapportAfter = Value;
            return turn.RapportDelta;
        }

        // How much of a gain counts right now: some characters are harder to win over, and so are the two
        // ends of the bar. Somebody on guard warms up slowly, and nobody is best friends after ten kind lines.
        float GainShare()
        {
            AnalysisScoring scoring = analysis.Scoring;
            float share = character.Rapport.Gain;
            if (Band == Cold)
                share *= scoring.ColdGain;
            if (Band == Warm)
            {
                float closeness = (Value - character.Rapport.WarmAbove) / Math.Max(1f, 100f - character.Rapport.WarmAbove);
                share *= scoring.WarmGain * (1f - closeness * (1f - scoring.TopGain));
            }
            return share;
        }

        public int PointsFor(string behaviourId)
        {
            return PointsFor(character, analysis, behaviourId);
        }

        // false when a once="true" behaviour was already counted in this conversation.
        public static bool PaysAgain(AnalysisDefinition analysis, HashSet<string> paidOnce, string behaviourId)
        {
            return !(analysis.FindBehaviour(behaviourId)?.Once ?? false) || paidOnce.Add(behaviourId);
        }

        // The character's override if it has one, otherwise the default from analysis.xml.
        public static int PointsFor(CharacterDefinition character, AnalysisDefinition analysis, string behaviourId)
        {
            if (character.BehaviourOverrides.TryGetValue(behaviourId, out int points))
                return points;
            BehaviourDefinition behaviour = analysis.FindBehaviour(behaviourId);
            return behaviour != null ? behaviour.Rapport : 0;
        }

        // Rapport points for crossing a boundary of this severity.
        public static int BoundaryPoints(AnalysisScoring scoring, string severity)
        {
            return severity == "high" ? scoring.BoundaryHigh
                : severity == "low" ? scoring.BoundaryLow
                : scoring.BoundaryMedium;
        }

        static string Own(string own, string general) => string.IsNullOrEmpty(own) ? general : own;

        // Hidden note for the Actor LLM describing how the character feels right now.
        public string MoodNote()
        {
            MoodNotes moods = analysis.Moods;
            string own = Band == Cold ? character.Moods?.Cold : Band == Warm ? character.Moods?.Warm : character.Moods?.Neutral;
            string note = !string.IsNullOrEmpty(own) ? own : Band == Cold ? moods.Cold : Band == Warm ? moods.Warm : moods.Neutral;
            // A strong moment shows at once, whatever the mood in general.
            string strong = Hurt && !warnedLastTurn ? Own(character.Moods?.Hurt, moods.Hurt) : Touched ? Own(character.Moods?.Touched, moods.Touched) : null;
            if (!string.IsNullOrEmpty(strong))
                note += " " + strong;
            if (warnedLastTurn && !string.IsNullOrEmpty(moods.Warning))
                note += " " + moods.Warning;
            if ((Strikes > 0 || partedBadly) && !Hurt && Value < character.Rapport.Start && !string.IsNullOrEmpty(moods.Wary))
                note += " " + moods.Wary;
            if (Strikes > 0 && Strikes == MaxStrikes - 1)
                note += " " + moods.LastWarning;
            return note;
        }
    }
}
