using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // What one character remembers about one player: memory/{player}/{character}.xml
    // (see Schemas/memory.xsd). The session reports say what happened; this is what stuck.
    // Written by MemoryWriter, used in the next conversation by MemoryRecall.
    public class NpcMemory
    {
        public string PlayerId;
        public string CharacterId;
        // How often they have talked, including meetings that are no longer listed below.
        public int MeetingCount;
        // Newest session that is already in here. Session ids start with the date, so they sort by time.
        public string LastSession = "";
        // Newest first; only the last few are kept.
        public List<MemoryMeeting> Meetings = new List<MemoryMeeting>();
        // Facts about the player, and promises.
        public List<MemoryItem> Items = new List<MemoryItem>();
        // Ids of the character's own details and feelings the player has already heard about.
        public List<string> Told = new List<string>();

        public MemoryMeeting Last => Meetings.Count > 0 ? Meetings[0] : null;

        public MemoryItem Find(string id)
        {
            return Items.Find(i => i.Id == id);
        }

        // The next free id: f1, f2... for facts, p1, p2... for promises.
        public string NewId(bool promise)
        {
            string letter = promise ? "p" : "f";
            int n = 1;
            while (Find(letter + n) != null)
                n++;
            return letter + n;
        }

        // Forgets what does not fit any more: the least important first, however new it is. A favourite
        // drink from today never pushes out an allergy or a dream from three meetings ago.
        public void Prune(MemoryRules rules)
        {
            List<MemoryItem> forgettable = Items.Where(i => !rules.Keeps(i))
                .OrderBy(i => rules.Strength(i, MeetingCount)).ThenBy(i => i.LastMeeting).ToList();
            int tooMany = Items.Count - rules.MaxItems;
            foreach (MemoryItem item in forgettable.Take(Math.Max(0, tooMany)))
                Items.Remove(item);

            // A meeting still waiting for its details is kept, or they would be lost.
            List<MemoryMeeting> old = Meetings.Skip(rules.MaxMeetings).Where(m => !m.Pending).ToList();
            Meetings.RemoveAll(old.Contains);
        }
    }

    public class MemoryMeeting
    {
        public string Session;
        // 1 = the first time they talked.
        public int Number;
        public DateTime Ended;
        public string EndReason;
        // How the character felt at the end: cold | neutral | warm.
        public string Feeling;
        public float FinalRapport;
        public int Strikes;
        // First boundary the player crossed, or null.
        public string Boundary;
        public List<TriggerHit> Topics = new List<TriggerHit>();
        // One sentence by the model, or null.
        public string Summary;
        // Something the player said that stayed with the character, word for word.
        public string Moment;
        public bool MomentHurt;
        // The model has not read this conversation yet (game closed, or the player started a new one).
        public bool Pending;
    }

    public class MemoryItem
    {
        public const string Player = "player";
        public const string Npc = "npc";

        public string Id;
        // Who promised something, or null for a fact about the player.
        public string PromisedBy;
        public bool IsPromise => PromisedBy != null;
        // The promise has been kept or settled.
        public bool Settled;
        // Kind of fact (<Kind> in analysis.xml); it decides how important it is.
        public string Kind;
        public string Text;
        // The words it is based on, checked against the transcript.
        public string Quote;
        // Words that bring it back to mind.
        public List<string> Keywords = new List<string>();
        // In how many conversations it came up, and the number of the latest one.
        public int Mentions = 1;
        public int LastMeeting;
    }

    // <Memory> in analysis.xml: how much a character remembers and what matters most.
    public class MemoryRules
    {
        public int MaxMeetings = 3;
        public int MaxItems = 12;
        // How many items go into the prompt from the start; the others come back when the player mentions them.
        public int PromptItems = 5;
        public int PromiseImportance = 7;
        // Importance lost per conversation in which it did not come up (never below half).
        public float Fade = 0.5f;
        // The last conversation moves the starting rapport by at most this much...
        public int MaxStartChange = 10;
        // ...one point for every so many points gained or lost last time.
        public int StartChangeDivisor = 4;
        public List<MemoryKind> Kinds = new List<MemoryKind>();

        public MemoryKind FindKind(string id)
        {
            return Kinds.Find(k => k.Id == id);
        }

        // Never forgotten, whatever else there is to remember.
        public bool Keeps(MemoryItem item)
        {
            return !item.IsPromise && (FindKind(item.Kind)?.Keep ?? false);
        }

        public float Strength(MemoryItem item, int meetingCount)
        {
            if (item.Settled)
                return 0f;
            float importance = item.IsPromise ? PromiseImportance : FindKind(item.Kind)?.Importance ?? 1;
            if (Keeps(item))
                return importance;
            float faded = importance - Fade * Math.Max(0, meetingCount - item.LastMeeting);
            return Math.Max(importance / 2f, faded) + Math.Min(2, item.Mentions - 1);
        }
    }

    public class MemoryKind
    {
        public string Id;
        public int Importance;
        public bool Keep;
        // Words that always mean this kind. If the model overlooks such a sentence, the game notes it itself.
        public List<string> Signs = new List<string>();
        public string Description;
    }
}
