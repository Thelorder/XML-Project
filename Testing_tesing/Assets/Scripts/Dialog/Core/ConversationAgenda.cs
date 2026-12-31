using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Decides what the character's next reply is about: a small priority queue.
    //
    // Told to react, add something new, ask and share, the model did all of it in every reply and
    // answered nothing properly. So the game picks ONE thing per reply:
    //   - the thread the player is on (<Thread> in analysis.xml). A question weighs more than a remark.
    //     It loses "fade" with every turn since the character last brought up something themselves;
    //   - something of the character's own (<Own>): a worry, what happened today, a move, a story.
    //     These get more urgent while they wait. Which of them are allowed now, and whether it is time for one
    //     in any case, says the state the conversation is in (ConversationStates).
    // The highest one wins; between own things that are nearly as urgent, chance decides. When it is one
    // of the character's own, that becomes the new thread and the player's next lines about it count in
    // full again. A thread that "holds" is never interrupted. What the player asked is answered first in any
    // case. Each character can have their own numbers and texts (<Agenda> in the character's XML).
    public class ConversationAgenda
    {
        public const string Care = "care";
        public const string Confided = "confided";
        // A question right after the hint: often, but not always, about the hint.
        public const string AsksOn = "asks_on";
        public const string Question = "question";
        public const string AnswerAndQuestion = "answer_and_question";
        public const string Answer = "answer";
        // They tell something about themselves.
        public const string Shares = "shares";
        public const string Statement = "statement";
        public const string Thin = "thin";
        // What they say to something the character told them for their practice.
        public const string Heard = "heard";
        // What the player does, not what they talk about. Only LineRecognizer sees these; the first
        // three are answered before anything else.
        public const string Apology = "apology";
        public const string Admits = "admits";
        public const string Hurts = "hurts";
        public const string Praise = "praise";
        public const string Thanks = "thanks";
        // Not a thread: <Goodbye>.
        public const string Leaves = "goodbye";

        public const string Feeling = "feeling";
        public const string Today = "today";
        public const string Move = "move";
        public const string Story = "story";
        // One of the things they want to know about the player (<Curiosity>).
        public const string Ask = "ask";
        // Back to what they had started telling when the player changed the subject.
        public const string Return = "return";
        // Something that calls for the technique the player is practising (PracticeMoments).
        public const string Moment = "moment";
        // Neither: the next beat of a state (ConversationStates) that has a text of its own.
        public const string Beat = "beat";

        readonly AgendaRules rules;
        readonly Random random;
        // Turn in which the character last brought up something themselves.
        int threadStart;

        public ConversationAgenda(AgendaRules rules, Random random)
        {
            this.rules = rules;
            this.random = random;
        }

        // How the latest choice came about, for the tests: "question 7.0 > today 5.0".
        public string Reason { get; private set; } = "";

        public string Goodbye => rules.Goodbye;
        public string Insult => rules.Insult;

        public AgendaItem Thread(string id) => rules.Threads.Find(t => t.Id == id);

        // Something the character brings up themselves, but not before the player's line got its due.
        public bool IsOwn(AgendaItem item) => rules.Own.Contains(item);
        public string Before(string question) => question != null ? rules.AnswerFirst.Replace("{question}", question) : rules.React;

        // Whether the player said so much about it that nothing of the character's own fits behind the answer.
        public bool IsFull(string thread, int words) => Thread(thread) is AgendaItem t && t.HoldsFrom > 0 && words >= t.HoldsFrom;

        // own: what the character could bring up, with the number of turns each has been waiting.
        // full: the player's line leaves no room for it. due: it is time for one of them, whatever the thread weighs.
        public AgendaItem Choose(string thread, int turn, IEnumerable<KeyValuePair<string, int>> own, bool full, bool due)
        {
            AgendaItem best = Thread(thread);
            if (best == null)
                return null;
            float priority = best.Priority - (best.Fades ? rules.Fade * Math.Max(0, turn - threadStart - 1) : 0);
            Reason = $"{thread} {priority:0.0}{(full ? " full" : "")}{(due ? " due" : "")}";
            bool holds = best.Holds || full;
            var ready = new List<KeyValuePair<AgendaItem, float>>();
            foreach (KeyValuePair<string, int> waiting in own)
            {
                AgendaItem item = rules.Own.Find(o => o.Id == waiting.Key);
                if (item == null)
                    continue;
                float urgency = item.Priority + item.Grow * waiting.Value;
                Reason += $", {item.Id} {urgency:0.0}";
                if (!holds && (due || urgency > priority))
                    ready.Add(new KeyValuePair<AgendaItem, float>(item, urgency));
            }
            if (ready.Count > 0)
            {
                float top = ready.Max(r => r.Value);
                ready.RemoveAll(r => r.Value < top - rules.Closeness);
                best = ready[random.Next(ready.Count)].Key;
                Reason = $"{best.Id} > {Reason}";
            }
            // Telling what is wrong starts a new thread as well: the player will come back to it.
            if (rules.Own.Contains(best) || thread == Care)
                threadStart = turn;
            return best;
        }

        public int TurnsOnThread(int turn) => turn - threadStart;

        // ---------- what kind of line is this? ----------

        // An apology, an admission or an unkind remark: nothing else may come first.
        public static bool ComesFirst(string thread) => thread == Apology || thread == Admits || thread == Hurts;

        // answersUs: the character's last reply asked something. confided: it showed what weighs on them.
        // recognised: the thread LineRecognizer found, or null. wants: it also found that they want something.
        public static string ThreadOf(string playerMessage, bool answersUs, bool confided, string recognised = null, bool wants = false)
        {
            string spoken = ActionText.Spoken(playerMessage);
            if (ComesFirst(recognised))
                return recognised;
            bool asks = recognised == Question || wants || Asks(spoken);
            if (AsksWhatIsWrong(spoken))
                return Care;
            if (confided && asks)
                return AsksOn;
            // Right after they showed what weighs on them every longer answer counts as being kind about it,
            // but "you explain that so well" is a compliment.
            if (recognised == Praise && !asks && !Comforts(spoken))
                return Praise;
            int words = WordCount(spoken);
            if (confided && words > ThinWords || !asks && (recognised == Confided || Comforts(spoken)))
                return Confided;
            if (asks)
                return answersUs && words > ShortQuestion ? AnswerAndQuestion : Question;
            if (recognised == Thanks)
                return Thanks;
            if (answersUs)
                return Answer;
            if (words >= ShareWords && AboutThemselves.IsMatch(spoken))
                return Shares;
            return words <= ThinWords && !ActionText.HasAction(playerMessage) ? Thin : Statement;
        }

        public static int WordCount(string spoken) => spoken.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;

        const int ThinWords = 3;
        const int ShortQuestion = 8;
        public const int ShareWords = 10;
        static readonly Regex AboutThemselves = new Regex(@"\b(i|im|ive|my|me|myself)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Also without a question mark: "so how does the reading of people normally go".
        public static bool Asks(string spoken)
        {
            // "You never know what a night brings, right?" wants a nod, not an answer.
            spoken = TagQuestion.Replace(spoken, "$1.");
            return spoken.Contains("?") || Regex.IsMatch(spoken,
                @"(^|[.!,\n]\s*)((so|and|but|hm+|well|ok|okay|oh+)[ ,]+)*(what|how|why|who|when|where|which)('?s| is| are| do| does| did| was| were| would| kind| about| made| makes)\b[^.!]*$",
                RegexOptions.IgnoreCase);
        }

        // "how do you even start one" lets them tell something; "do you do that every week?" and "how old is she?" do not.
        public static bool AsksOpenly(string spoken) => Asks(spoken) && OpenQuestion.IsMatch(spoken);

        static readonly Regex OpenQuestion = new Regex(
            @"\bwhy\b|\bhow(?! (old|many|much|long|often|far|big|late|tall)\b)(s\b|\b)|\b(what|wat|wut)('?s)?\b(?! an?\b)(?!( is| was)? (the |your |ur |his |her |my |their )?(name|time|age|date|number)\b)" +
            @"|\bwhich part\b|\b(tell|show) (me|us)\b|\b(describe|explain|share)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Did the character really ask the player something? "The weirdest night? Probably when..." only repeats
        // the player's question, and what the player says next is not an answer to it.
        public static bool WantsAnAnswer(string reply)
        {
            string spoken = ActionText.Spoken(reply);
            return Regex.Matches(spoken, @"[^.!?…\n]*\?").Cast<Match>()
                .Any(q => WordCount(q.Value) > LongestEcho || WordCount(spoken.Substring(q.Index + q.Length)) < 2);
        }

        const int LongestEcho = 6;

        static readonly Regex TagQuestion = new Regex(@"(\w), *(right|you know|huh|no|yeah|eh)\?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex WhatIsWrong = new Regex(
            @"\bis (everything|every thing|all|something|sth|anything) (really )?(going to be |gonna be )?(ok|okay|alright|all right|fine|good|wrong|bothering|worrying|weighing|up)\b" +
            @"|\bis there (something|sth|anything)\b[^.!?]*\b(wrong|bother|bothers|bothering|worr|concern|concerns|weigh|weighs|on your mind|you want to (tell|talk|share|say))" +
            @"|\bare (you|u) (sure )?(really )?((feeling|doing) )?(ok|okay|alright|all right|worried|scared|afraid|sad|nervous|anxious|tired|upset)\b(?! (with|if|to)\b)" +
            @"|\b(you|u) (ok|okay|alright|all right)\s*\?|\bare (you|u) feeling (down|low|bad|off|unwell|lonely|stressed)\b" +
            // "you don't sound happy", "you dont look comfortable at all"
            @"|\b(you|u) (dont|don't|don’t|do not|didnt|didn't|didn’t) (really )?(seem|look|sound)\b[^.!?]*\b(happy|ok|okay|alright|fine|comfortable|well|yourself|(want|wanna) (to )?be here)\b" +
            // "what's wrong with you" is mostly no concern at all
            @"|\bwhat('?s| is)? (wrong(?! with (you|u)\b)|bothering|worrying|weighing|on your mind|the matter|going on with you)\b" +
            @"|\b(you|u) (look|seem|sound)\b[^.!?]*\b(tired|sad|worried|down|nervous|anxious|exhausted|tense|troubled|stressed|carr(y|ies)|weight|weigh)\b" +
            @"|\b(want|wanna|like) (to )?(talk|tell me) (a bit |more )?about (it|that)\b" +
            @"|\bhow (are|r|do) (you|u) feel(ing)? about (it|that|this|tonight|saturday)\b" +
            @"|\bwhat (did|do|were|was) (you|u) (want|wanna|going|gonna|about|trying)( to)? (say|tell)" +
            @"|\b(worried|concerned) about (you|u)\b|\bweighing on you\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "is everything okay?", "you look a bit tired": they noticed something and want to know.
        public static bool AsksWhatIsWrong(string spoken) => WhatIsWrong.IsMatch(spoken ?? "");

        // "want me to hold it?", "i could look after him"
        public static bool Offers(string spoken) => Offer.IsMatch(spoken ?? "");

        static readonly Regex Offer = new Regex(
            @"\b(want|need|like) (me to|some (help|company)|company|a hand|help)\b|\b(can|could|should|shall|may) i (help|carry|hold|look (after|in)|give|lend|film|walk|(get|bring|buy|grab|make) (you|u))\b" +
            @"|\b(i|ill|id) (can|could|will|would|be happy to|be glad to)? ?(help|carry|hold|film|look after|look in|give (you|u) a hand|keep (you|u) company)\b|\blet me (help|carry|hold|do (it|that)|get (you|u|it|that))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex Comfort = new Regex(
            @"\bsorry (to hear|about that|for (you|u)|that (you|u|it|this))\b|\bsorry (that|this) (sounds|must)\b" +
            @"|\b(that|this|it) (sounds|must be|must feel|must have been) (\w+ ){0,2}(lonely|hard|tough|scary|sad|heavy|exhausting|difficult|rough|painful|a lot)\b" +
            @"|\b(its|it is|thats) (totally |completely )?(ok|okay|alright|normal) to (be|feel)\b|\b(you|u) (dont|do not) have to (be|pretend|prove|win)\b" +
            @"|\bproud of (you|u)\b|\bbelieve in (you|u)\b|\bfor what its worth\b|\b(im|i am|ill be|i will be) here for (you|u)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "im sorry, that sounds lonely": somebody being kind is never interrupted, whatever was said before.
        public static bool Comforts(string spoken) =>
            Comfort.IsMatch(Regex.Replace((spoken ?? "").Replace("'", "").Replace("’", ""), @"[,.!]+\s*", " "));

        // Only what is clearly meant for the character; the analyzer judges everything else afterwards.
        static readonly Regex PlainInsult = new Regex(
            @"\bshut (the \w+ )?up\b|\bshut (your|ur) \w+\b" +
            @"|\b(fuck|fck|fuk|fk|f\*+c?k|screw) (you|u)\b|\b(fuck|fck|fuk|piss|bugger) off\b|(^|[,;] *|\b(just|u|you) )go (to hell|die|jump|drown|hang yourself|kill yourself)\b" +
            @"|\bi (really |fucking )?(hate|despise) (you|u)\b" +
            // "you idiot", "youre such a sad little loser", "ur pathetic"
            @"|\b(you|u) (" + Harsh + @" )*" + Names + @"\b" +
            @"|\b(youre|ur|(you|u) (are|r)) (just |only |really |so |such |nothing but |a |an |" + Harsh + @" )*(" + Names + @"|joke|failure|nobody|disgrace)s?\b" +
            @"|\b(youre|ur|(you|u) (are|r)) (just |really |so |too |fucking )*" + Harsh + @"\b(?=\s*($|[,;]|and\b|haha|lol))" +
            @"|\b(nobody|no one|noone) (here |ever |even )*(likes|loves|loved|wants|needs|cares about) (you|u|your)\b" +
            @"|\b(your|ur) (own )?(mother|mom|mum|father|dad|wife|ex|daughter|kid|kids|family|parents) (doesnt|dont|does not|do not|didnt|never|hates?)( even| really| ever)*( loves?| loved| likes?| liked| wants?| wanted)? (you|u)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        const string Harsh = "(pathetic|stupid|dumb|useless|worthless|ugly|disgusting|boring|miserable|sad|little|old|fat|fucking)";
        const string Names = "(loser|idiot|moron|bitch|asshole|bastard|prick|jerk|clown|creep(?! up)|trash|garbage)";
        // "do you feel like you are a failure?", "they told you nobody likes you" is no insult.
        static readonly Regex NotAnInsult = new Regex(@"\?|\b(feel|feeling|told|tell|tells|said|says|not|never said|thinks?|makes? you)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool Insults(string spoken) =>
            Regex.Matches((spoken ?? "").Replace("'", "").Replace("’", ""), @"[^.!?\n]+\??").Cast<Match>()
                .Any(sentence => PlainInsult.IsMatch(sentence.Value) && !NotAnInsult.IsMatch(sentence.Value));

        static readonly Regex HowAreYou = new Regex(
            @"\bhow (are|r) (you|u)\b(?! feeling about)|\bhow('?s| is| was| has)? (your|ur) (day|evening|night|week|shift)\b|\bhow('?s| is| was| has) (the|this) (day|evening|night|week|shift) (going|been|treating)\b"
            + @"|\bhow('?s| is) (work|life|business|everything) (treating|going)\w?\b|\bhow have you been\b|\b(did|has) (anything|something|smth|sth)( \w+)? happen(ed)?( to (you|u))? (today|tonight|this evening)\b|\b(anything|something|what'?s) (new|exciting|interesting|funny) (today|tonight|with (you|u))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "how was your day?": the best moment for what happened today.
        public static bool AsksAboutTheirDay(string spoken) => HowAreYou.IsMatch(spoken ?? "");

        // "would you share another story?", "tell me something about yourself"
        public static bool AsksForStory(string spoken) => StoryWish.IsMatch(spoken ?? "");

        static readonly Regex StoryWish = new Regex(
            @"(\bhear|(?<!\b(i|i've|ive|i'll|ill|i'd|me|we|let me) )\b(share|tell|got|know|have))\b( (me|us|you|u|to|any|a|an|another|one|some|more|other|good|funny|of|your|ur))* (story|stories|storys)\b"
            + @"|\btell (me|us)( (a bit|a little|a lil|more|something|smth|sth))* about (yourself|urself|you|u)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "im excited to see you play" is no goodbye: "see you" has to end there, or a time or a name follows.
        public static readonly Regex SaysGoodbye = new Regex(@"\b(bye|goodbye|(?<!\b(a|the) )good ?night|(?<!\b(nice|good|great|lovely|happy|glad|love|i|can|could|you|t|not|to|wanna) (to )?)see (you|ya|u)(?=\W*$|\s*[.,!?;:)*]|\s+(around|later|soon|tomorrow|tonight|again|next|then|on \w+day|maybe|\w+day|marcus|maya|lily)\b)|hope(fully)? (to |ill |i will |i |we |we will )?see (you|ya|u) (around|later|soon|tomorrow|again|next)|take care(?! of (?!yourself))|(?<!\b(you|they|he|she) )(got to|gotta|have to|need to) (go|run|leave|head|catch)|nice (talking|meeting)|(was|been) (nice|great|lovely|good) (talking|meeting)|(come|be) back (next|tomorrow|soon|again)|catch (my|the) (bus|train)|our last meeting|this was (really )?(fun|nice|great|lovely)|(?<!\byou )have a (good|nice|great|lovely) (day|evening|night|one))\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // What they asked or ordered, in their own words: sentences with a question mark, and "something warm pls".
        public static List<string> Questions(string spoken)
        {
            return Regex.Matches(spoken ?? "", @"[^.!?\n]+\??").Cast<Match>().Select(m => m.Value.Trim())
                .SelectMany(s => s.EndsWith("?") ? new[] { s } : s.Split(',').Where(part => Order.IsMatch(part)).Select(part => part.Trim() + "?"))
                .Where(q => q.Length > 5).ToList();
        }

        static readonly Regex Order = new Regex(
            @"\b(pls|plz|please)\b|\b(one more|another) (drink|beer|one|round|glass|coffee|tea|cola|coke|water|wine|shot)\b|\b(can|could|may) i (get|have|order)\b|\b(ill|i'll|i will) (have|take)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // How many things that is.
        public static int CountOf(string questions) => questions == null ? 0 : Math.Max(1, questions.Count(c => c == '?'));

        // The last sentences of a long message, as many as fit.
        public static string Ending(string spoken)
        {
            const int max = 180;
            if (spoken.Length <= max)
                return spoken;
            string end = spoken.Substring(spoken.Length - max);
            int start = end.IndexOfAny(new[] { '.', '!', '?', ',' });
            return end.Substring(start < 0 || start > max / 2 ? end.IndexOf(' ') + 1 : start + 1).Trim();
        }

        // "You seem comfortable here", "you have a nice way of ...": once is attention, every time a habit.
        public static readonly Regex DescribesThem = new Regex(
            @"\byou(?:'re| are)? (?:really |do |always |just )?(?:seem|sound|look like|strike me|come across|make it sound)|\byou have (?:a|such a) (?:\w+ ){0,3}way\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
    }

    // <Agenda> in analysis.xml.
    public class AgendaRules
    {
        public float Fade = 1f;
        // Own things no further apart than this count as equally urgent.
        public float Closeness;
        // Instead of a topic when the player says goodbye.
        public string Goodbye;
        // Instead of a topic right after a plain insult.
        public string Insult;
        // Comes before something of the character's own: what the player said is never passed over...
        public string React;
        // ...and what they asked gets its answer; {question} = what they want to know or have.
        public string AnswerFirst;
        public List<AgendaItem> Threads = new List<AgendaItem>();
        public List<AgendaItem> Own = new List<AgendaItem>();

        // These rules with what a character does differently; null = nothing.
        public AgendaRules With(AgendaChanges changes)
        {
            if (changes == null)
                return this;
            List<AgendaItem> Merge(List<AgendaItem> items) =>
                items.Select(i => changes.Items.Find(c => c.Id == i.Id)?.Apply(i) ?? i).ToList();
            return new AgendaRules
            {
                Fade = changes.Fade ?? Fade,
                Closeness = Closeness,
                Goodbye = changes.Goodbye ?? Goodbye,
                Insult = changes.Insult ?? Insult,
                React = React,
                AnswerFirst = AnswerFirst,
                Threads = Merge(Threads),
                Own = Merge(Own),
            };
        }
    }

    // <Agenda> in a character's XML: only what differs from analysis.xml.
    public class AgendaChanges
    {
        public float? Fade;
        public string Goodbye;
        public string Insult;
        public List<AgendaChange> Items = new List<AgendaChange>();
    }

    public class AgendaChange
    {
        public string Id;
        public float? Priority;
        public bool? Asks;
        public float? Grow;
        public string Text;

        public AgendaItem Apply(AgendaItem i)
        {
            return new AgendaItem
            {
                Id = i.Id,
                Priority = Priority ?? i.Priority,
                Grow = Grow ?? i.Grow,
                Fades = i.Fades,
                Holds = i.Holds,
                HoldsFrom = i.HoldsFrom,
                Asks = Asks ?? i.Asks,
                Text = Text ?? i.Text,
            };
        }
    }

    public class AgendaItem
    {
        public string Id;
        public float Priority;
        public bool Fades = true;
        // Nothing of the character's own may push this aside.
        public bool Holds;
        // The same, but only when the player said at least this many words; 0 = never.
        public int HoldsFrom;
        // Added per turn of waiting; only for the character's own things.
        public float Grow;
        // Whether the reply may contain a question.
        public bool Asks;
        // What the hidden note tells the model to do.
        public string Text;
    }
}
