using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // Where the conversation stands: a finite state machine (<States> in analysis.xml).
    //
    // The queue (ConversationAgenda) decides from line to line, and on its own it never led anywhere: a character
    // answered question after question and said nothing of their own, or came out with their worry in the middle of
    // somebody's order. A state is the kind of moment the two are in: getting to know each other, telling a story,
    // opening up. It says what the character may bring up now (Offers), and some states have beats, small steps in a
    // fixed order: a story begins, and with the next reply it ends and is handed over. Inside a state the queue
    // still picks the one thing.
    //
    // Before every reply the game collects the facts about the player's line and about what the character has left to
    // tell, and the first transition (<Go>) whose facts are all true is taken. The states are the same for everybody;
    // what is said in them comes from the character (<Agenda> and <States> in their XML).
    public class ConversationStates
    {
        // ---------- facts a <Go if="..."> can ask for ----------

        // The player's line...
        public const string Last = "last";            // ...is the last one of the conversation
        public const string Hurt = "hurt";            // ...was unkind
        public const string Leaves = "leaves";        // ...says goodbye
        public const string AsksWorry = "asks_worry"; // ...asks whether something is wrong
        public const string AsksNews = "asks_news";   // ...asks how their day was, or for a story, and there is one to tell
        public const string Shares = "shares";        // ...tells something about the player
        public const string Calm = "calm";            // ...does not ask several things at once
        // The character...
        public const string Showed = "showed";        // ...has just let a worry show that the player does not know yet
        public const string Worry = "worry";          // ...has one that is due
        public const string News = "news";            // ...has something to tell
        public const string Moment = "moment";        // ...has something to tell that the player's practice needs now
        public const string PassedOver = "passed_over"; // ...started to open up, and the player talked about something else
        // The state; these are found out here.
        public const string Done = "done";            // all beats have been told
        public const string Strayed = "strayed";      // a beat had to wait twice in a row

        const int StrayedAfter = 2;

        readonly StateRules rules;
        // Where an aside (being hurt, a goodbye) goes back to.
        ConversationState back;
        // Replies given in the current state, and lines in a row that left no room for its beat.
        int replies, waited;

        public ConversationStates(StateRules rules)
        {
            this.rules = rules;
            Current = rules.Find(rules.Start);
        }

        public ConversationState Current { get; private set; }

        // To go back to when the model did not answer and the player sends their line again.
        public ConversationStates Copy() => (ConversationStates)MemberwiseClone();

        // Beats told so far in this state.
        public int Told { get; private set; }

        // The beat that is next, or null if the state has none (left).
        public StateBeat Beat => Told < Current.Beats.Count ? Current.Beats[Told] : null;

        // "tell 1/2", for the tests.
        public override string ToString() => Current.Beats.Count == 0 ? Current.Id : $"{Current.Id} {Math.Min(Told + 1, Current.Beats.Count)}/{Current.Beats.Count}";

        // The transitions that are open with these facts, best one first. If the rules ever turn out to be too stiff,
        // this is the list a model could choose from.
        public List<StateGo> Open(ICollection<string> facts)
        {
            return rules.Always.Concat(Current.Go).Where(g => replies >= g.After && g.If.All(facts.Contains)).ToList();
        }

        // The player has said something: moves on, or stays. Called once for every line, before the reply.
        public void Step(ICollection<string> facts)
        {
            // Hurt, or already saying goodbye, they pick up again where they were.
            if (Current.Aside && back != null)
            {
                Current = back;
                back = null;
            }
            var all = new HashSet<string>(facts);
            if (Current.Beats.Count > 0 && Beat == null)
                all.Add(Done);
            if (waited >= StrayedAfter)
                all.Add(Strayed);

            StateGo go = Open(all).FirstOrDefault();
            if (go != null)
                Take(go);
            if (!Current.Aside)
                replies++;
        }

        void Take(StateGo go)
        {
            ConversationState next = rules.Find(go.To);
            if (next.Aside)
            {
                back = Current;
                Current = next;
                return;
            }
            // Asked about it while they are already telling it: only skips ahead.
            if (next == Current && Beat != null)
            {
                Told = Math.Max(Told, go.Beat - 1);
                return;
            }
            Current = next;
            Told = go.Beat - 1;
            replies = waited = 0;
        }

        // The reply that is being written tells the beat.
        public void Tell()
        {
            Told++;
            waited = 0;
        }

        // The line is too full for it: what the player said comes first.
        public void Wait() => waited++;

        // The beat before this one did not come out the way it should have (small models forget their stage
        // directions). Trying again at once sounds like nagging: the next line leads somewhere else.
        public void GiveUp()
        {
            Told = Math.Max(0, Told - 1);
            waited = StrayedAfter;
        }
    }

    // <States> in analysis.xml.
    public class StateRules
    {
        public string Start;
        // Transitions from every state; they come before the state's own.
        public List<StateGo> Always = new List<StateGo>();
        public List<ConversationState> States = new List<ConversationState>();

        // The schema makes sure that every id exists.
        public ConversationState Find(string id) => States.Find(s => s.Id == id);

        // These states with what a character says differently in them; null = nothing.
        public StateRules With(List<StateChange> changes)
        {
            if (changes == null || changes.Count == 0)
                return this;
            return new StateRules { Start = Start, Always = Always, States = States.Select(s => changes.Find(c => c.Id == s.Id)?.Apply(s) ?? s).ToList() };
        }
    }

    public class ConversationState
    {
        public string Id;
        // Leaves the state the conversation was in as it is; the next line goes on from there.
        public bool Aside;
        // Ids of the <Own> things the character may bring up here.
        public List<string> Offers = new List<string>();
        // Goes into the note of every reply in this state; usually null.
        public string Text;
        public List<StateBeat> Beats = new List<StateBeat>();
        public List<StateGo> Go = new List<StateGo>();
    }

    // One step of a state.
    public class StateBeat
    {
        // It is told with one of these <Own> things; empty = with its text.
        public List<string> Offers = new List<string>();
        // Whether the reply may contain a question.
        public bool Asks;
        // What the hidden note tells the model to do; null = nothing more than the thread already says.
        public string Text;
    }

    // A transition.
    public class StateGo
    {
        public string To;
        // The beat to begin with, from 1.
        public int Beat = 1;
        // Facts that all have to be true.
        public List<string> If = new List<string>();
        // Only after so many replies in the state.
        public int After;
    }

    // <State> in a character's XML: only the texts.
    public class StateChange
    {
        public string Id;
        public string Text;
        // Number of the beat, from 1 -> its text.
        public Dictionary<int, string> Beats = new Dictionary<int, string>();

        public ConversationState Apply(ConversationState s)
        {
            return new ConversationState
            {
                Id = s.Id,
                Aside = s.Aside,
                Offers = s.Offers,
                Go = s.Go,
                Text = Text ?? s.Text,
                Beats = s.Beats.Select((b, i) => new StateBeat { Offers = b.Offers, Asks = b.Asks, Text = Beats.TryGetValue(i + 1, out string own) ? own : b.Text }).ToList(),
            };
        }
    }
}
