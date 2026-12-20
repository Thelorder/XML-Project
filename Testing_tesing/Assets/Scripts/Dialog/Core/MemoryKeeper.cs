using System;
using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // Looks after the memory files during the game. Right after a conversation it notes what the
    // game knows; the model reads the conversation later, while nobody is talking (WorkWhenIdle),
    // so the player never waits for it. What was interrupted is picked up again, also after a
    // restart and for conversations from before there was a memory: the session history has it all.
    public class MemoryKeeper
    {
        readonly GameData data;
        readonly ILlmClient client;
        readonly HistoryStore history;
        readonly MemoryStore store;

        ILlmCall call;
        // Goes up whenever running work becomes void; an answer that still arrives is ignored.
        int generation;
        // Everything of this player has been read; nothing to do until the next conversation.
        string finishedPlayer;
        // Failed in this run of the game; tried again after the next start.
        readonly HashSet<string> failed = new HashSet<string>();

        public MemoryKeeper(GameData data, ILlmClient client, HistoryStore history, MemoryStore store)
        {
            this.data = data;
            this.client = client;
            this.history = history;
            this.store = store;
        }

        // The memory for a new conversation, or null if the two have never met.
        public MemoryRecall Recall(string playerId, CharacterDefinition character)
        {
            return MemoryRecall.Create(UpToDate(playerId, character), character, data.Analysis.Memory, DateTime.Now);
        }

        // After a conversation has been saved to the history.
        public void Remember(string playerId, CharacterDefinition character)
        {
            UpToDate(playerId, character);
            finishedPlayer = null;
        }

        // Adds every saved session the memory does not know yet, oldest first.
        NpcMemory UpToDate(string playerId, CharacterDefinition character)
        {
            NpcMemory memory = store.Load(playerId, character.Id);
            bool changed = false;
            foreach (SessionReport r in history.LoadRecent(playerId, int.MaxValue, character.Id, memory.LastSession).OrderBy(r => r.Id, StringComparer.Ordinal))
                changed |= MemoryWriter.Record(memory, r, character, data.Analysis.Memory);
            if (changed)
                store.Save(memory);
            return memory;
        }

        // Call this often while nobody is talking; it does nothing when there is nothing to do.
        // playerName is only used to keep it out of the memory.
        public void WorkWhenIdle(string playerId, string playerName)
        {
            if (call != null || string.IsNullOrEmpty(playerId) || finishedPlayer == playerId)
                return;
            foreach (CharacterDefinition character in data.Characters)
            {
                NpcMemory memory = UpToDate(playerId, character);
                // Oldest first, so that newer information replaces older.
                MemoryMeeting next = memory.Meetings.Where(m => m.Pending && !failed.Contains(playerId + m.Session))
                    .OrderBy(m => m.Number).FirstOrDefault();
                if (next != null)
                {
                    Read(playerId, playerName, character, memory, next.Session);
                    return;
                }
            }
            finishedPlayer = playerId;
        }

        void Read(string playerId, string playerName, CharacterDefinition character, NpcMemory memory, string session)
        {
            SessionReport report = history.Find(playerId, session);
            if (report == null || !report.HasTranscript)
            {
                failed.Add(playerId + session);
                return;
            }
            int started = generation;
            bool answered = false;
            var writer = new MemoryWriter(client, data.Settings.Evaluator, character, data.Analysis.Memory, data.Settings.StoreTranscripts, playerName);
            ILlmCall running = writer.ReadDetails(memory, report, apply =>
            {
                answered = true;
                if (started != generation)
                    return;
                call = null;
                // Counts as failed until it is saved, or the same conversation would be read over and over.
                failed.Add(playerId + session);
                if (apply == null)
                    return;
                NpcMemory latest = store.Load(playerId, character.Id);
                try
                {
                    apply(latest);
                }
                catch (Exception e)
                {
                    DialogLog.Warning($"[Memory] The answer about {session} makes no sense: {e.Message}");
                    return;
                }
                if (store.Save(latest))
                {
                    failed.Remove(playerId + session);
                    DialogLog.Info($"[Memory] {character.Name} now remembers {latest.Items.Count} thing(s) about the player.");
                }
            });
            if (!answered)
                call = running;
        }

        // A conversation starts: it gets the model for itself. The reading starts again later.
        public void Pause()
        {
            generation++;
            call?.Abort();
            call = null;
        }

        // Erases what all characters know about this player. The sessions stay for the progress
        // screen but count as read, or the memories would simply come back.
        public void ForgetPlayer(string playerId)
        {
            Pause();
            foreach (CharacterDefinition character in data.Characters)
            {
                SessionReport newest = history.LoadRecent(playerId, 1, character.Id).FirstOrDefault();
                if (newest != null)
                    store.Save(new NpcMemory { PlayerId = playerId, CharacterId = character.Id, LastSession = newest.Id });
            }
        }
    }
}
