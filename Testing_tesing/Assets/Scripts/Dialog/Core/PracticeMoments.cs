using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // The player chose a technique to practise, and the character gives them something to use it on: every few
    // turns they tell something that calls for it (<Moment> in the character's XML). They do not know that it is
    // an exercise, and the player is not told either. Only somebody who has let a few moments go by gets a sign
    // when the next one comes (ShouldGlow).
    //
    // A moment is open from the reply that brings it up until the player's next line has been analysed. A line that
    // stays with it without using the technique ("oh no, what happened?") keeps it open for one more.
    public class PracticeMoments
    {
        public const string Taken = "taken";
        public const string Passed = "missed";

        readonly TechniqueDefinition technique;
        readonly CharacterDefinition character;
        readonly AnalysisDefinition analysis;
        readonly ToldTracker told;
        // Brought up in this conversation, or given up on.
        readonly HashSet<string> used = new HashSet<string>();
        // What weighs on the character is a moment as well, but only the first time it shows.
        readonly HashSet<EmotionalCue> felt = new HashSet<EmotionalCue>();
        // What the reply that is being written should bring up.
        PracticeMoment asked;
        string failed;
        // The player's first line after it, when that one only stayed with it.
        TurnAnalysis stayed;

        public PracticeMoments(TechniqueDefinition technique, CharacterDefinition character, AnalysisDefinition analysis, ToldTracker told)
        {
            this.technique = technique;
            this.character = character;
            this.analysis = analysis;
            this.told = told;
        }

        PracticeRules Rules => analysis.Practice;

        // The character has told something to use the technique on, and the player has not answered it yet.
        public bool IsOpen { get; private set; }
        // Turn of the reply that opened the latest moment; 0 = there was none yet. And what it was, for the tests.
        public int OpenedIn { get; private set; }
        public string Latest { get; private set; }
        // What the character said there; null for a feeling, which has its own rules.
        public string Told { get; private set; }
        public int Missed { get; private set; }
        // Lines with the technique in them, whether there was a moment for it or not.
        public int Uses { get; private set; }
        int taken;

        // Whoever keeps going past them is shown the next one.
        public bool ShouldGlow => IsOpen && Missed >= Rules.GlowAfterMisses;

        // From this turn on the character may bring up the next one.
        public int DueFrom => OpenedIn == 0 ? Rules.FirstTurn : OpenedIn + Rules.Every;

        // Once the player has shown that they can do it, the character just talks.
        bool Done => taken >= Rules.Enough;

        // levels: how much the character trusts the player with. Told to them in an earlier conversation = only if
        // there is nothing else left.
        IEnumerable<PracticeMoment> Left(IReadOnlyList<string> levels) => character.Moments
            .Where(m => m.For.Contains(technique.Id) && levels.Contains(m.Level) && !used.Contains(m.Id)).OrderBy(told.IsTold);

        public bool HasMore(IReadOnlyList<string> levels) => !Done && Left(levels).Any();

        // What the character could bring up in this turn, or null. invited: the player asked how they are.
        public PracticeMoment Next(int turn, IReadOnlyList<string> levels, bool invited)
        {
            return IsOpen || Done || !invited && turn < DueFrom ? null : Left(levels).FirstOrDefault();
        }

        // The next reply should bring it up; null = nothing.
        public void Ask(PracticeMoment moment) => asked = moment;

        // Small models forget their stage directions: a moment that did not come up is not the player's to miss.
        // feeling: what weighs on the character, if this reply showed it by itself.
        public void ReadReply(string reply, int turn, EmotionalCue feeling)
        {
            bool came = asked != null && ToldTracker.Mentions(reply, asked.Signs, asked.Text);
            if (asked != null && (came || failed == asked.Id))
                used.Add(asked.Id); // it failed twice: enough
            failed = came ? null : asked?.Id ?? failed;
            string id = came ? asked.Id : feeling?.Id, text = came ? asked.Text : null;
            asked = null;
            if (IsOpen || Done)
                return;
            came |= feeling != null && technique.HearsFeelings && felt.Add(feeling);
            if (!came)
                return;
            IsOpen = true;
            OpenedIn = turn;
            Latest = id;
            Told = text;
            stayed = null;
        }

        // Before the line is scored: what the labels of a single line cannot know. before: what it answers.
        public void Correct(TurnAnalysis line, string before)
        {
            if (!technique.IsUsedIn(line))
                return;
            // Saying a feeling back or taking it seriously is not missing it.
            if (technique.HearsFeelings && line.Cue == "missed")
                line.Cue = "none";
            // Used in nearly every line it is a trick, and a trick earns nothing. At a moment it is always right.
            BehaviourDefinition trick = analysis.FindBehaviour(BehaviourDefinition.Trick);
            if (trick == null || IsOpen && line.Turn > OpenedIn || !TechniqueUse.IsTooOften(technique, Uses + 1, line.Turn, Rules)
                || AddsTheirOwn(line, before, trick.Unless))
                return;
            line.ShowsTechnique = true; // still counts as used, without the label that showed it
            line.Behaviours.RemoveAll(b => analysis.FindBehaviour(b.Tag)?.Polarity == "positive");
            line.Triggers.RemoveAll(t => t.HandledWell);
            if (line.Cue == "noticed")
                line.Cue = "none";
            line.Behaviours.Add(new BehaviourHit { Tag = trick.Id, Evidence = line.PlayerMessage, EvidenceFound = true });
        }

        // More than the technique itself: many words that the character has not just said, or a label that shows it.
        // Repeated word for word, "i am worried about it" looks like the player's own story: most of it has to be new.
        bool AddsTheirOwn(TurnAnalysis line, string before, List<string> labels)
        {
            IEnumerable<string> Words(string text) => Regex.Matches((text ?? "").ToLowerInvariant().Replace("'", "").Replace("\u2019", ""), @"\w+").Cast<Match>().Select(m => m.Value);
            var said = new HashSet<string>(Words(before));
            List<string> words = Words(line.PlayerMessage).ToList();
            int own = words.Count(w => !said.Contains(w));
            return own >= Rules.OwnWords || own * 2 >= words.Count && line.Behaviours.Any(b => labels.Contains(b.Tag));
        }

        // The player's line has been analysed. leaves: they are saying goodbye, which misses nothing.
        public void Judge(TurnAnalysis line, bool leaves)
        {
            bool uses = technique.IsUsedIn(line);
            if (uses)
                Uses++;
            // The line before the moment is analysed after the reply that opened it.
            if (!IsOpen || line.Turn <= OpenedIn)
                return;
            if (!uses && stayed == null && !line.Failed && !leaves && StaysWithIt(line))
            {
                stayed = line;
                return;
            }
            IsOpen = false;
            if (uses)
            {
                taken++;
                line.Moment = Taken;
            }
            else if (!line.Failed && !leaves)
            {
                Missed++;
                (stayed ?? line).Moment = Passed;
            }
        }

        // They asked about it or showed some other understanding. Talking about themselves is not that.
        bool StaysWithIt(TurnAnalysis line)
        {
            return line.Cue == "noticed" || line.Behaviours.Select(b => analysis.FindBehaviour(b.Tag))
                .Any(b => b != null && b.Polarity == "positive" && b.Criterion != "clarity");
        }
    }

    // <Moment> in a character's XML: something they can tell that calls for certain techniques.
    public class PracticeMoment
    {
        public string Id;
        // Ids of the techniques it suits.
        public List<string> For = new List<string>();
        // surface | personal | private, as for Disclosure.
        public string Level;
        // What they say, nearly word for word: retold by the model it loses its point.
        public string Text;
        // Words in a reply that show it has come up.
        public List<string> Signs = new List<string>();
    }

    // Attributes of <Techniques> in analysis.xml.
    public class PracticeRules
    {
        // The first moment, and the turns from one to the next.
        public int FirstTurn = 2;
        public int Every = 3;
        // After this many moments in which it was used the character just talks.
        public int Enough = 2;
        // Moments that went by before the next one is shown to the player.
        public int GlowAfterMisses = 2;
        // Used in more than this share of the lines, a technique sounds like a trick (see TechniqueUse).
        public float TooOften = 0.5f;
        // ...but not a line with this many words of the player's own.
        public int OwnWords = 12;
    }
}
