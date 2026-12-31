using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Says what the player DOES with a line (apologises, admits something, is unkind, asks, ...), before
    // the character answers it. Word rules only know the wordings somebody thought of: they miss
    // "that was a dumb thing to say, i take it back". The model picks one of the kinds in analysis.xml
    // and writes down, in clean words, everything the player wants to know or have: people type without question
    // marks ("may i at least watch") and ask two things at once. What the reply is about is still decided by ConversationAgenda.
    //
    // A small model also guesses. Its own probabilities tell the guesses from the rest, so each kind says
    // how sure it has to be. Telling a kind player "that stung" is worse than missing a jab: a kind can
    // also have a <Check>, a second question that has to confirm it. That one is asked about the line alone:
    // after a quarrel, what was said before makes every friendly question look like the next jab.
    public class LineRecognizer
    {
        readonly LineChooser chooser;
        readonly List<LineKind> kinds;
        readonly string wants, asks;
        readonly string name;

        public LineRecognizer(ILlmClient client, ModelRole analyzer, AnalysisDefinition analysis, string characterName)
        {
            chooser = new LineChooser(client, analyzer, characterName);
            kinds = analysis.Kinds;
            wants = analysis.Wants;
            asks = analysis.Asks;
            name = characterName;
        }

        // Without kinds in the XML the game goes by its word rules alone.
        public bool Enabled => kinds.Count > 0;

        // The kind the model leaned to for the latest line without being sure enough, or null.
        public LineKind Leaning { get; private set; }

        // Everything the model answered to the latest line, with how sure it was; for the tests.
        public string Answers { get; private set; }

        // What the player wants to know or have with the latest line, one or more full questions; null = nothing.
        public string Wants { get; private set; }

        // onDone(null) if the model did not answer or was not sure enough: the word rules then decide.
        // afterHurt: their line before this one was hurtful, so an apology is what one would expect.
        public ILlmCall Recognize(string before, string playerMessage, Action<LineKind> onDone, bool afterHurt = false)
        {
            string line = $"{name}: \"{before}\"\nStranger: \"{playerMessage}\"";
            var call = new CallChain();
            Leaning = null;
            Wants = null;
            Answers = "";
            void Unsure(LineKind kind)
            {
                Leaning = kind;
                onDone(null);
            }
            call.Current = chooser.Choose("You read a conversation between {name} and a stranger. Decide what the stranger is doing with their latest message. "
                + "Choose the ONE kind that {name} would have to answer first.", kinds, line, (id, sure, asked) =>
            {
                Wants = Complete(asked, playerMessage, before);
                Answers = $"{id} {sure:0.00}";
                LineKind kind = kinds.Find(k => k.Id == id);
                if (kind == null || sure < (afterHurt ? kind.SureAfterHurt : kind.Sure))
                    Unsure(kind);
                else if (kind.Check == null)
                    onDone(kind);
                else
                    call.Current = chooser.Choose(kind.Check.Question, kind.Check.Options, $"Stranger to {name}: \"{playerMessage}\"",
                        (answer, sureAgain, _) =>
                        {
                            Answers += $", {answer} {sureAgain:0.00}";
                            if (answer == kind.Check.Confirms && sureAgain >= kind.Check.Sure)
                                onDone(kind);
                            else
                                Unsure(answer == kind.Check.Confirms ? kind : null);
                        });
            }, wants, asks);
            return call;
        }

        const int MaxWants = 3;

        // What they asked or ordered, as they typed it; null = nothing.
        public static string InTheirWords(string spoken)
        {
            List<string> all = ConversationAgenda.Questions(spoken);
            return all.Count == 0 ? null : string.Join(" ", all.Take(MaxWants));
        }

        // The model sometimes writes down a question of its own ("What can I get you?"), often the character's last
        // one: something of it has to be the player's. And it overlooks one now and then, mostly an order between
        // two questions: that one is added as they typed it.
        static string Complete(string wants, string playerMessage, string before)
        {
            if (string.IsNullOrWhiteSpace(wants))
                return null;
            string spoken = ActionText.Spoken(playerMessage);
            HashSet<string> theirs = Stems(spoken), last = Stems(before ?? "");
            bool asks = ConversationAgenda.Asks(spoken);
            // "I'd really like to hear you" is no "Would you like to hear me?"
            if (!asks)
                wants = Regex.Replace(wants, @"\bwould you\b[^?]*\??", "", RegexOptions.IgnoreCase);
            List<string> all = Regex.Matches(wants, @"[^?]+\??").Cast<Match>().Select(m => m.Value.Trim()).Where(w => w.Length > 1)
                .Where(w => Stems(w).Any(theirs.Contains) || asks && !(before ?? "").Contains(w) && !(Stems(w).Any() && Stems(w).All(last.Contains))).ToList();
            var known = new HashSet<string>(all.SelectMany(Stems));
            all.AddRange(ConversationAgenda.Questions(spoken).Where(q => Stems(q).Any() && !Stems(q).Any(known.Contains)));
            return all.Count == 0 ? null : string.Join(" ", all.Take(MaxWants));
        }

        static readonly HashSet<string> Common = new HashSet<string>("you your the and what how who why when where can are does did for with this that have has would could will about from get got".Split(' '));

        // The words that carry the meaning, cut to four letters so that typing mistakes at the end do not matter.
        static HashSet<string> Stems(string text) => new HashSet<string>(Regex.Matches(ActionText.Spoken(text).ToLowerInvariant(), @"\p{L}{3,}").Cast<Match>()
            .Select(m => m.Value).Where(w => !Common.Contains(w)).Select(w => w.Substring(0, Math.Min(4, w.Length))));
    }

    // <Recognition><Kind> in analysis.xml.
    public class LineKind : LineOption
    {
        // The <Thread> of <Agenda> it leads to ("goodbye" = <Goodbye>); null = the word rules decide.
        public string Thread;
        // The game only believes the model from this probability on (0..1).
        public float Sure;
        // The same right after a hurtful line.
        public float SureAfterHurt;
        // null = no second question.
        public LineCheck Check;
    }

    // <Check>: a second question about the same line.
    public class LineCheck
    {
        public string Question;
        // The answer that confirms the kind.
        public string Confirms;
        public float Sure;
        public List<LineOption> Options;
    }
}
