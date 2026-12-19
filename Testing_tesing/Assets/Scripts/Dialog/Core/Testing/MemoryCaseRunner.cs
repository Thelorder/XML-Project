using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Dialog.Testing
{
    // Runs memory-cases.xml: finished conversations from which the character has to remember the
    // right things and nothing else. First a few checks of the rules that need no model (what is
    // forgotten first, how the next conversation starts), then one model call per <Case>.
    //
    //   <Case id="..." character="marcus" maxItems="2" playerName="the login">
    //     <Memory .../>                              what was known before (optional, memory.xsd)
    //     <Npc>...</Npc> <Player>...</Player>        the conversation
    //     <Fact words="peanut|nut" kind="care"/>     must be remembered ("a|b" = either word)
    //     <Promise words="call" by="npc"/>
    //     <Settled id="p1"/>
    //     <Not words="guitar"/>                      must not be in any fact or promise
    public class MemoryCaseRunner
    {
        readonly GameData data;
        readonly ILlmClient client;
        readonly Action<string> log;
        readonly string schemas;
        int passed, total;

        // schemas: the folder with session.xsd and memory.xsd.
        public MemoryCaseRunner(GameData data, ILlmClient client, Action<string> log, string schemas)
        {
            this.schemas = schemas;
            this.data = data;
            this.client = client;
            this.log = log;
        }

        // only = ids to run, empty or null = all. onDone(passed, total)
        public void Run(XElement root, ICollection<string> only, Action<int, int> onDone)
        {
            CheckRules();
            CheckKeeper();
            List<XElement> cases = root.Elements("Case")
                .Where(c => only == null || only.Count == 0 || only.Contains((string)c.Attribute("id"))).ToList();
            Next(cases, 0, () => onDone(passed, total));
        }

        void Result(string id, List<string> problems, string extra = "")
        {
            total++;
            if (problems.Count == 0)
                passed++;
            log($"{(problems.Count == 0 ? "PASS" : "FAIL")}  {id,-28} {extra}");
            problems.ForEach(p => log("        - " + p));
        }

        // ---------- rules, without a model ----------

        void CheckRules()
        {
            MemoryRules rules = data.Analysis.Memory;
            void Check(string id, bool ok, string problem) => Result("rule_" + id, ok ? new List<string>() : new List<string> { problem });

            MemoryItem Fact(string id, string kind, int meeting) =>
                new MemoryItem { Id = id, Kind = kind, Text = id, LastMeeting = meeting };
            var memory = new NpcMemory { PlayerId = "test", CharacterId = "marcus", MeetingCount = 8 };
            memory.Items.Add(Fact("allergy", "care", 1));
            memory.Items.Add(Fact("daughter", "people", 1));
            memory.Items.Add(Fact("dream", "life", 1));
            memory.Items.Add(new MemoryItem { Id = "promise", PromisedBy = MemoryItem.Npc, Text = "promise", LastMeeting = 1 });
            for (int i = 0; i < rules.MaxItems + 3; i++)
                memory.Items.Add(Fact("drink" + i, "taste", 8));
            memory.Prune(rules);
            Check("limit", memory.Items.Count == rules.MaxItems, $"{memory.Items.Count} items kept, expected {rules.MaxItems}");
            Check("important_stays", new[] { "allergy", "daughter", "dream", "promise" }.All(id => memory.Find(id) != null),
                "something important made room for a favourite drink");

            memory.Items.Clear();
            for (int i = 0; i < rules.MaxItems + 2; i++)
                memory.Items.Add(Fact("allergy" + i, "care", 1));
            memory.Items.Add(Fact("drink", "taste", 8));
            memory.Prune(rules);
            Check("care_is_never_dropped", memory.Items.Count == rules.MaxItems + 2 && memory.Find("drink") == null,
                "care facts were dropped, or a taste stayed in their place");

            CharacterDefinition marcus = data.FindCharacter("marcus");
            MemoryRecall After(string reason, float rapport, string feeling)
            {
                var m = new NpcMemory { PlayerId = "test", CharacterId = "marcus", MeetingCount = 1 };
                m.Meetings.Add(new MemoryMeeting { Session = "x", Number = 1, Ended = DateTime.Now, EndReason = reason, FinalRapport = rapport, Feeling = feeling });
                return MemoryRecall.Create(m, marcus, rules, DateTime.Now);
            }
            int good = After("player_ended", 100, RapportModel.Warm).StartChange;
            int same = After("player_ended", marcus.Rapport.Start, RapportModel.Neutral).StartChange;
            int bad = After(ConversationSession.EndBoundaryStrikes, 30, RapportModel.Cold).StartChange;
            Check("start_change", good == rules.MaxStartChange && same == 0 && bad == -rules.MaxStartChange, $"good {good}, same {same}, bad {bad}");
            Check("never_met", MemoryRecall.Create(new NpcMemory(), marcus, rules, DateTime.Now) == null, "remembers a stranger");

            foreach (ScenarioDefinition s in data.Scenarios.Where(s => s.ReturnGreetings.Count > 1))
                Check("greetings_" + s.Id, new[] { "cold", "neutral", "warm" }.Select(s.ReturnGreeting).Distinct().Count() == 3, "the greeting does not depend on how they parted");

            // What is written can be read again, unchanged.
            var full = new NpcMemory { PlayerId = "test", CharacterId = "marcus", MeetingCount = 2, LastSession = "20261220-120000-marcus" };
            full.Meetings.Add(new MemoryMeeting
            {
                Session = "20261220-120000-marcus", Number = 2, Ended = new DateTime(2026, 12, 20, 12, 0, 0), EndReason = "player_ended", Feeling = "warm",
                FinalRapport = 72.5f, Summary = "They talked.", Moment = "You'd be <great> & kind", Pending = true,
                Topics = new List<TriggerHit> { new TriggerHit { Id = "baseball", HandledWell = true } },
            });
            full.Told.Add("chicago");
            full.Items.Add(new MemoryItem { Id = "f1", Kind = "care", Text = "is allergic to nuts", Quote = "nuts kill me", Keywords = { "nuts", "food" }, Mentions = 2, LastMeeting = 2 });
            full.Items.Add(new MemoryItem { Id = "p1", PromisedBy = MemoryItem.Npc, Text = "call them", Settled = true, LastMeeting = 1 });
            string before = MemoryStore.ToXml(full).ToString();
            string after = MemoryStore.ToXml(MemoryStore.FromXml(XElement.Parse(before))).ToString();
            Check("xml_round_trip", before == after, "the memory changed when it was saved and loaded");
        }

        // ---------- the files, with a model that gives prepared answers ----------

        class FakeClient : ILlmClient, ILlmCall
        {
            public int Calls;
            // null = no answer yet
            public string Answer;
            public ILlmCall Chat(LlmRequest request, Action<string> onToken, Action<string> onComplete, Action<string> onError)
            {
                Calls++;
                if (Answer != null)
                    onComplete(Answer);
                return this;
            }
            public void Warmup(ModelRole role, Action<bool> onDone) => onDone(true);
            public void Abort() { }
        }

        void CheckKeeper()
        {
            string folder = Path.Combine(Path.GetTempPath(), "dialog-memory-test-" + Guid.NewGuid().ToString("N"));
            var problems = new List<string>();
            void Expect(bool ok, string problem)
            {
                if (!ok)
                    problems.Add(problem);
            }
            try
            {
                CharacterDefinition marcus = data.FindCharacter("marcus");
                var history = new HistoryStore(Path.Combine(folder, "history"), Path.Combine(schemas, "session.xsd"));
                var store = new MemoryStore(Path.Combine(folder, "memory"), Path.Combine(schemas, "memory.xsd"));
                var fake = new FakeClient();
                MemoryKeeper Started() => new MemoryKeeper(data, fake, history, store);
                void Play(int day)
                {
                    var started = new DateTime(2026, 12, day, 20, 0, 0);
                    SessionReport r = ReportFrom(XElement.Parse("<Case><Npc>Hey!</Npc><Player>I play the saxophone.</Player><Npc>Nice.</Npc></Case>"), marcus);
                    r.Id = $"{started:yyyyMMdd-HHmmss}-marcus";
                    r.PlayerId = "test";
                    r.CharacterName = marcus.Name;
                    r.MinTurns = r.MaxTurns = r.MaxTotal = r.MaxStrikes = r.Turns[0].Line = 1;
                    r.Criteria.Add(new CriterionScore { Id = "empathy", Label = "Empathy", Weight = 1, Score = 3, LabelScore = 3 });
                    r.Turns[0].Number = 1;
                    r.Started = started;
                    r.Ended = started.AddMinutes(5);
                    Expect(history.Save(r, true, out string error) != null, "test session not saved: " + error);
                }

                MemoryKeeper keeper = Started();
                Expect(keeper.Recall("test", marcus) == null, "remembers a player who was never there");
                Play(1);
                keeper.Remember("test", marcus);
                Expect(keeper.Recall("test", marcus)?.Memory.MeetingCount == 1, "the first conversation is not remembered");

                // Interrupted by the next conversation: the late answer is ignored, the work is done later.
                keeper.WorkWhenIdle("test", null);
                keeper.WorkWhenIdle("test", null);
                Expect(fake.Calls == 1, $"{fake.Calls} requests at the same time");
                keeper.Pause();
                fake.Answer = "{\"kindest\":\"none\",\"meanest\":\"none\",\"settled\":{},\"facts\":[{\"quote\":\"I play the saxophone\",\"fact\":\"plays the saxophone\",\"kind\":\"passion\",\"keywords\":[\"saxophone\"],\"known\":\"none\"}],\"promises\":[],\"summary\":\"They talked.\"}";
                Play(2);
                for (int i = 0; i < 10; i++)
                    keeper.WorkWhenIdle("test", null);
                NpcMemory memory = keeper.Recall("test", marcus).Memory;
                Expect(memory.MeetingCount == 2 && memory.Meetings.All(m => !m.Pending), "a conversation was not read");
                Expect(memory.Items.Count == 1 && memory.Items[0].Mentions == 2, "the same fact twice should be one fact, mentioned twice");
                Expect(fake.Calls == 3, $"{fake.Calls} requests for two conversations and one interruption");

                // An answer that makes no sense must not be asked for again and again.
                Play(3);
                keeper.Remember("test", marcus);
                fake.Answer = "{\"facts\":[3],\"promises\":\"x\"}";
                for (int i = 0; i < 10; i++)
                    keeper.WorkWhenIdle("test", null);
                Expect(fake.Calls == 4, $"a broken answer was asked for {fake.Calls - 3} times");

                keeper.ForgetPlayer("test");
                Expect(keeper.Recall("test", marcus) == null, "still remembers after being told to forget");
                Expect(Started().Recall("test", marcus) == null, "remembers again after a restart");
                Play(4);
                Expect(keeper.Recall("test", marcus)?.Memory.MeetingCount == 1, "does not remember what came after forgetting");
            }
            catch (Exception e)
            {
                problems.Add(e.ToString());
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
            Result("rule_files", problems);
        }

        // ---------- what the model remembers ----------

        void Next(List<XElement> cases, int index, Action done)
        {
            if (index >= cases.Count)
            {
                done();
                return;
            }
            XElement c = cases[index];
            string id = (string)c.Attribute("id");
            CharacterDefinition character = data.FindCharacter((string)c.Attribute("character"));
            MemoryRules rules = data.Analysis.Memory;
            NpcMemory memory = c.Element("Memory") != null ? MemoryStore.FromXml(c.Element("Memory"))
                : new NpcMemory { PlayerId = "test", CharacterId = character.Id };
            SessionReport report = ReportFrom(c, character);
            MemoryWriter.Record(memory, report, character, rules);

            var timer = Stopwatch.StartNew();
            new MemoryWriter(client, data.Settings.Evaluator, character, rules, playerName: (string)c.Attribute("playerName")).ReadDetails(memory, report, apply =>
            {
                var problems = new List<string>();
                if (apply == null)
                    problems.Add("the model failed");
                else
                {
                    apply(memory);
                    Check(c, memory, problems);
                }
                Result(id, problems, $"{timer.ElapsedMilliseconds} ms");
                Print(memory, log);
                Next(cases, index + 1, done);
            });
        }

        static SessionReport ReportFrom(XElement c, CharacterDefinition character)
        {
            var report = new SessionReport
            {
                Id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{character.Id}",
                CharacterId = character.Id,
                Ended = DateTime.Now,
                EndReason = "player_ended",
                StartRapport = character.Rapport.Start,
                FinalRapport = character.Rapport.WarmAbove,
                ColdBelow = character.Rapport.ColdBelow,
                WarmAbove = character.Rapport.WarmAbove,
                Opening = character.Greeting,
            };
            foreach (XElement line in c.Elements().Where(e => e.Name == "Npc" || e.Name == "Player"))
            {
                if (line.Name == "Player")
                    report.Turns.Add(new TurnRecord { Player = line.Value.Trim() });
                else if (report.Turns.Count == 0)
                    report.Opening = line.Value.Trim();
                else
                    report.Turns.Last().Npc = line.Value.Trim();
            }
            return report;
        }

        static void Check(XElement c, NpcMemory memory, List<string> problems)
        {
            bool Has(MemoryItem i, XElement e) => ((string)e.Attribute("words")).Split('|')
                .Any(w => (i.Text + " " + i.Quote + " " + string.Join(" ", i.Keywords)).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

            foreach (XElement e in c.Elements("Fact"))
            {
                MemoryItem item = memory.Items.Find(i => !i.IsPromise && Has(i, e));
                string kind = (string)e.Attribute("kind");
                if (item == null)
                    problems.Add($"forgot: {(string)e.Attribute("words")}");
                else if (kind != null && !kind.Split('|').Contains(item.Kind))
                    problems.Add($"\"{item.Text}\" is {item.Kind} (expected {kind})");
            }
            foreach (XElement e in c.Elements("Promise"))
            {
                if (!memory.Items.Any(i => i.IsPromise && Has(i, e) && i.PromisedBy == (string)e.Attribute("by")))
                    problems.Add($"forgot the promise: {(string)e.Attribute("words")}");
            }
            foreach (XElement e in c.Elements("Settled"))
            {
                if (memory.Find((string)e.Attribute("id"))?.Settled != true)
                    problems.Add($"promise {(string)e.Attribute("id")} is still open");
            }
            foreach (XElement e in c.Elements("Not"))
            {
                foreach (MemoryItem i in memory.Items.Where(i => Has(i, e)))
                    problems.Add($"should not be remembered: {i.Text}");
            }
            int max = (int?)c.Attribute("maxItems") ?? int.MaxValue;
            if (memory.Items.Count > max)
                problems.Add($"{memory.Items.Count} things remembered (expected at most {max})");
            bool? moment = (bool?)c.Attribute("moment");
            if (moment != null && moment != (memory.Last.Moment != null))
                problems.Add(memory.Last.Moment == null ? "no moment stayed" : $"unexpected moment: {memory.Last.Moment}");
            string effect = (string)c.Attribute("effect");
            if (effect != null && memory.Last.Moment != null && (effect == "hurt") != memory.Last.MomentHurt)
                problems.Add($"the moment should be \"{effect}\"");
        }

        public static void Print(NpcMemory memory, Action<string> log)
        {
            log($"        summary: {memory.Last.Summary}");
            if (memory.Last.Moment != null)
                log($"        moment ({(memory.Last.MomentHurt ? "hurt" : "kind")}): \"{memory.Last.Moment}\"");
            foreach (MemoryItem i in memory.Items)
                log($"        {i.Id} [{(i.IsPromise ? "promise by " + i.PromisedBy : i.Kind)}{(i.Settled ? ", settled" : "")}] {i.Text}  <- \"{i.Quote}\"  ({string.Join(", ", i.Keywords)})");
            if (memory.Told.Count > 0)
                log($"        told: {string.Join(", ", memory.Told)}");
        }
    }
}
