using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace Dialog
{
    // Everything the game reads from XML.
    public class GameData
    {
        public GameSettings Settings;
        public AnalysisDefinition Analysis;
        public List<CharacterDefinition> Characters = new List<CharacterDefinition>();
        public List<ScenarioDefinition> Scenarios = new List<ScenarioDefinition>();

        public CharacterDefinition FindCharacter(string id)
        {
            return Characters.FirstOrDefault(c => c.Id == id);
        }

        // The scenario with this id, or else the first scenario for the character, or null.
        public ScenarioDefinition FindScenario(string scenarioId, string characterId)
        {
            return Scenarios.FirstOrDefault(s => s.Id == scenarioId && s.CharacterId == characterId)
                ?? Scenarios.FirstOrDefault(s => s.CharacterId == characterId);
        }
    }

    // Reads the game's XML data (StreamingAssets/Dialog in Unity), validating every file
    // against its XSD first. Invalid files are skipped and reported, never half-loaded.
    // The data folder is passed in, so the console harness can load the same files.
    public static class XmlDataLoader
    {
        public static GameData LoadAll(string dataRoot, List<string> errors)
        {
            var data = new GameData
            {
                Settings = LoadSettings(dataRoot, errors),
                Analysis = LoadAnalysis(dataRoot, errors),
                Characters = LoadCharacters(dataRoot, errors),
                Scenarios = LoadScenarios(dataRoot, errors),
            };
            if (data.Analysis != null)
                CheckCrossReferences(data, errors);

            // A scenario must point at a character that actually loaded.
            foreach (ScenarioDefinition s in data.Scenarios.ToList())
            {
                if (data.FindCharacter(s.CharacterId) != null)
                    continue;
                errors.Add($"{s.SourceFile}: unknown character '{s.CharacterId}', scenario skipped.");
                data.Scenarios.Remove(s);
            }
            return data;
        }

        // Scenarios are optional: no folder simply means characters use their own greeting.
        public static List<ScenarioDefinition> LoadScenarios(string dataRoot, List<string> errors)
        {
            var scenarios = new List<ScenarioDefinition>();
            string dir = Path.Combine(dataRoot, "Scenarios");
            if (!Directory.Exists(dir))
                return scenarios;

            string xsd = Schema(dataRoot, "scenario.xsd");
            foreach (string file in Directory.GetFiles(dir, "*.xml").OrderBy(f => f))
            {
                XDocument doc = LoadValidated(file, xsd, errors);
                if (doc == null)
                    continue;

                XElement root = doc.Root;
                var scenario = new ScenarioDefinition
                {
                    Id = (string)root.Attribute("id"),
                    CharacterId = (string)root.Attribute("character"),
                    SourceFile = Path.GetFileName(file),
                    Title = Text(root, "Title"),
                    Setting = Text(root, "Setting"),
                    Situation = Text(root, "Situation"),
                    PlayerBrief = Text(root, "PlayerBrief"),
                    Greeting = Text(root, "Greeting"),
                    ReturnGreetings = root.Elements("ReturnGreeting")
                        .GroupBy(e => (string)e.Attribute("feeling") ?? "").ToDictionary(g => g.Key, g => g.First().Value.Trim()),
                };
                if (scenarios.Any(s => s.Id == scenario.Id))
                {
                    errors.Add($"{scenario.SourceFile}: duplicate scenario id '{scenario.Id}', skipped.");
                    continue;
                }
                scenarios.Add(scenario);
            }
            return scenarios;
        }

        public static GameSettings LoadSettings(string dataRoot, List<string> errors)
        {
            string path = Path.Combine(dataRoot, "settings.xml");
            XDocument doc = LoadValidated(path, Schema(dataRoot, "settings.xsd"), errors);
            if (doc == null)
                return null;

            XElement root = doc.Root;
            XElement ollama = root.Element("Ollama");
            XElement history = root.Element("History");
            XElement speech = root.Element("Speech");
            XElement microphone = root.Element("Microphone");
            XElement translator = root.Element("Translator");
            XElement setup = root.Element("Setup");
            XElement smallCard = root.Element("SmallCard");
            return new GameSettings
            {
                OllamaUrl = ((string)ollama.Attribute("url")).TrimEnd('/'),
                KeepAlive = (string)ollama.Attribute("keepAlive") ?? "30m",
                TimeoutSeconds = (int?)ollama.Attribute("timeoutSeconds") ?? 180,
                Setup = setup == null ? null : new SetupSettings
                {
                    InstallerUrl = (string)setup.Attribute("installer"),
                    Publisher = (string)setup.Attribute("publisher"),
                    DownloadSize = (double)setup.Attribute("downloadSize"),
                    InstalledSize = (double)setup.Attribute("installedSize"),
                    ModelSize = (double)setup.Attribute("modelSize"),
                },
                SmallCard = smallCard == null ? null : new SmallCardSettings
                {
                    UnderMegabytes = (int)smallCard.Attribute("underMB"),
                    KeepFreeMegabytes = (int?)smallCard.Attribute("keepFreeMB") ?? 500,
                    AudioOnProcessor = (bool?)smallCard.Attribute("audioOnProcessor") ?? true,
                    HelperOnProcessor = (bool?)smallCard.Attribute("helperOnProcessor") ?? true,
                },
                Actor = ReadModelRole(root.Element("Actor")),
                Analyzer = ReadModelRole(root.Element("Analyzer")),
                Evaluator = ReadModelRole(root.Element("Evaluator")),
                Microphone = microphone == null ? null : new MicrophoneSettings
                {
                    Role = ReadModelRole(microphone),
                    ShowDetails = (bool?)microphone.Attribute("showDetails") ?? false,
                    KeepRecordings = (bool?)microphone.Attribute("keepRecordings") ?? false,
                },
                HistoryEnabled = (bool?)history?.Attribute("enabled") ?? true,
                StoreTranscripts = (bool?)history?.Attribute("storeTranscripts") ?? true,
                NpcMemory = (bool?)history?.Attribute("npcMemory") ?? true,
                SpeechEnabled = (bool?)speech?.Attribute("enabled") ?? true,
                SpeechVolume = Math.Max(0, Math.Min(100, (int?)speech?.Attribute("volume") ?? 100)),
                SpeechEngine = (string)speech?.Attribute("engine") ?? "auto",
                KokoroModel = (string)speech?.Attribute("kokoroModel") ?? "kokoro-multi-lang-v1_0",
                KokoroUrl = (string)speech?.Attribute("kokoroUrl"),
                KokoroDownloadSize = speech?.Attribute("kokoroDownloadSize") != null ? (double)speech.Attribute("kokoroDownloadSize") : 0.35,
                KokoroInstalledSize = speech?.Attribute("kokoroInstalledSize") != null ? (double)speech.Attribute("kokoroInstalledSize") : 0.45,
                SpeechThreads = Math.Max(1, Math.Min(16, (int?)speech?.Attribute("threads") ?? 2)),
                Translator = translator == null ? null : new TranslatorSettings
                {
                    Url = (string)translator.Attribute("url"),
                    TimeoutSeconds = (int?)translator.Attribute("timeoutSeconds") ?? 10,
                },
            };
        }

        // The fixed texts in another language: English -> translation. null if the file is missing or invalid.
        public static Dictionary<string, string> LoadTexts(string dataRoot, string fileName, List<string> errors)
        {
            XDocument doc = LoadValidated(Path.Combine(dataRoot, "Languages", fileName), Schema(dataRoot, "texts.xsd"), errors);
            if (doc == null)
                return null;

            var texts = new Dictionary<string, string>();
            foreach (XElement e in doc.Root.Descendants("Text"))
            {
                string english = (string)e.Attribute("en");
                if (Lang.SameValues(english, e.Value))
                    texts[english] = e.Value;
                else
                    errors.Add($"{fileName}: \"{english}\" and its translation do not have the same {{values}}, skipped.");
            }
            return texts;
        }

        public static AnalysisDefinition LoadAnalysis(string dataRoot, List<string> errors)
        {
            string path = Path.Combine(dataRoot, "analysis.xml");
            XDocument doc = LoadValidated(path, Schema(dataRoot, "analysis.xsd"), errors);
            if (doc == null)
                return null;

            XElement root = doc.Root;
            XElement scoring = root.Element("Scoring");
            XElement moods = root.Element("Moods");
            return new AnalysisDefinition
            {
                Behaviours = root.Element("Behaviours").Elements("Behaviour").Select(e => new BehaviourDefinition
                {
                    Id = (string)e.Attribute("id"),
                    Polarity = (string)e.Attribute("polarity"),
                    Rapport = (int)e.Attribute("rapport"),
                    Criterion = (string)e.Attribute("criterion"),
                    AutoMaxWords = (int?)e.Attribute("autoMaxWords") ?? 0,
                    AutoMinQuestions = (int?)e.Attribute("autoMinQuestions") ?? 0,
                    Once = (bool?)e.Attribute("once") ?? false,
                    AutoInARow = (int?)e.Attribute("autoInARow") ?? 1,
                    RequiresOpenQuestion = (bool?)e.Attribute("requiresOpenQuestion") ?? false,
                    Strike = (bool?)e.Attribute("strike") ?? false,
                    RuleOnly = (bool?)e.Attribute("ruleOnly") ?? false,
                    Unless = Tokens(e, "unless"),
                    IfAboutPlayer = (string)e.Attribute("ifAboutPlayer"),
                    AboutThem = (bool?)e.Attribute("aboutThem") ?? false,
                    Description = Text(e, "Description"),
                    Explain = Text(e, "Explain"),
                    Examples = e.Elements("Example").Select(x => x.Value.Trim()).ToList(),
                }).ToList(),
                Scoring = new AnalysisScoring
                {
                    MaxTurnChange = (int?)scoring.Attribute("maxTurnChange") ?? 15,
                    ColdGain = scoring.Attribute("coldGain") != null ? Float(scoring, "coldGain") : 1f,
                    WarmGain = scoring.Attribute("warmGain") != null ? Float(scoring, "warmGain") : 1f,
                    TopGain = scoring.Attribute("topGain") != null ? Float(scoring, "topGain") : 1f,
                    TriggerWell = (int)scoring.Element("Trigger").Attribute("well"),
                    TriggerRepeatWell = (int?)scoring.Element("Trigger").Attribute("repeatWell") ?? 0,
                    TriggerBadly = (int)scoring.Element("Trigger").Attribute("badly"),
                    TriggerForgiveFirst = (bool?)scoring.Element("Trigger").Attribute("forgiveFirst") ?? false,
                    BoundaryLow = (int)scoring.Element("Boundary").Attribute("low"),
                    BoundaryMedium = (int)scoring.Element("Boundary").Attribute("medium"),
                    BoundaryHigh = (int)scoring.Element("Boundary").Attribute("high"),
                    WarnFirst = Tokens(scoring.Element("Boundary"), "warnFirst"),
                    CueNoticed = (int)scoring.Element("Cue").Attribute("noticed"),
                    CueMissed = (int)scoring.Element("Cue").Attribute("missed"),
                    TriggerCriterion = (string)scoring.Element("Trigger").Attribute("criterion"),
                    BoundaryCriterion = (string)scoring.Element("Boundary").Attribute("criterion"),
                    CueCriterion = (string)scoring.Element("Cue").Attribute("criterion"),
                },
                Report = ReadReportRules(root.Element("Report")),
                Memory = ReadMemoryRules(root.Element("Memory")),
                TechniqueQuestion = (string)root.Element("Techniques")?.Attribute("question"),
                Practice = ReadPracticeRules(root.Element("Techniques")),
                Techniques = root.Elements("Techniques").Elements("Group").Elements("Technique").Select(e => new TechniqueDefinition
                {
                    Id = (string)e.Attribute("id"),
                    Name = (string)e.Attribute("name"),
                    Group = (string)e.Parent.Attribute("name"),
                    Tip = Text(e, "Tip"),
                    Example = Text(e, "Example"),
                    Shows = e.Elements("Shows").Select(s => (string)s.Attribute("behaviour")).ToList(),
                    Against = e.Elements("Against").Select(s => (string)s.Attribute("behaviour")).ToList(),
                    Check = e.Element("Check")?.Value.Trim(),
                    Opening = Text(e, "Opening"),
                    HearsFeelings = (bool?)e.Attribute("hearsFeelings") ?? false,
                    Sparing = (bool?)e.Attribute("sparing") ?? false,
                }).ToList(),
                ActionRules = ReadActionRules(root.Element("ActionRules")),
                Voice = ReadVoiceRules(root.Element("Voice")),
                SecondLooks = root.Elements("SecondLook").Select(e => new SecondLook
                {
                    Question = (string)e.Attribute("question"),
                    For = Tokens(e, "for"),
                    Boundaries = (bool?)e.Attribute("boundaries") ?? false,
                    Alone = (bool?)e.Attribute("alone") ?? false,
                    Options = e.Elements("Option").Select(o => new LineOption { Id = (string)o.Attribute("id"), Description = o.Value.Trim() }).ToList(),
                    Clears = e.Elements("Option").Where(o => (bool?)o.Attribute("clears") ?? false).Select(o => (string)o.Attribute("id")).ToList(),
                }).ToList(),
                Asks = root.Element("Recognition")?.Element("Asks")?.Value.Trim(),
                Wants = root.Element("Recognition")?.Element("Wants")?.Value.Trim(),
                Kinds = (root.Element("Recognition")?.Elements("Kind") ?? Enumerable.Empty<XElement>()).Select(k => new LineKind
                {
                    Id = (string)k.Attribute("id"),
                    Thread = (string)k.Attribute("thread"),
                    Sure = (float?)k.Attribute("sure") ?? 0f,
                    SureAfterHurt = (float?)k.Attribute("sureAfterHurt") ?? (float?)k.Attribute("sure") ?? 0f,
                    Description = Text(k, "Description"),
                    Examples = k.Elements("Example").Select(x => x.Value.Trim()).ToList(),
                    Check = k.Element("Check") is XElement check ? new LineCheck
                    {
                        Question = (string)check.Attribute("question"),
                        Confirms = (string)check.Attribute("confirms"),
                        Sure = (float?)check.Attribute("sure") ?? 0f,
                        Options = check.Elements("Option").Select(o => new LineOption { Id = (string)o.Attribute("id"), Description = o.Value.Trim() }).ToList(),
                    } : null,
                }).ToList(),
                Agenda = ReadAgenda(root.Element("Agenda")),
                States = ReadStates(root.Element("States")),
                Moods = new MoodNotes
                {
                    Cold = Text(moods, "Cold"),
                    Neutral = Text(moods, "Neutral"),
                    Warm = Text(moods, "Warm"),
                    StrongChange = (int?)moods.Attribute("strongChange") ?? 5,
                    Hurt = Text(moods, "Hurt"),
                    Touched = Text(moods, "Touched"),
                    Warning = Text(moods, "Warning"),
                    LastWarning = Text(moods, "LastWarning"),
                    Wary = Text(moods, "Wary"),
                    Leave = Text(moods, "Leave"),
                },
            };
        }

        static PracticeRules ReadPracticeRules(XElement e)
        {
            var rules = new PracticeRules();
            rules.FirstTurn = (int?)e?.Attribute("firstTurn") ?? rules.FirstTurn;
            rules.Every = (int?)e?.Attribute("every") ?? rules.Every;
            rules.Enough = (int?)e?.Attribute("enough") ?? rules.Enough;
            rules.GlowAfterMisses = (int?)e?.Attribute("glowAfterMisses") ?? rules.GlowAfterMisses;
            rules.TooOften = (float?)e?.Attribute("tooOften") ?? rules.TooOften;
            rules.OwnWords = (int?)e?.Attribute("ownWords") ?? rules.OwnWords;
            return rules;
        }

        static AgendaRules ReadAgenda(XElement e)
        {
            AgendaItem Item(XElement i) => new AgendaItem
            {
                Id = (string)i.Attribute("id"),
                Priority = Float(i, "priority"),
                Fades = (bool?)i.Attribute("fades") ?? true,
                Holds = (bool?)i.Attribute("holds") ?? false,
                HoldsFrom = (int?)i.Attribute("holdsFrom") ?? 0,
                Grow = i.Attribute("grow") != null ? Float(i, "grow") : 0,
                Asks = (bool?)i.Attribute("asks") ?? false,
                Text = i.Value.Trim(),
            };
            return new AgendaRules
            {
                Fade = Float(e, "fade"),
                Closeness = e.Attribute("closeness") != null ? Float(e, "closeness") : 0,
                Goodbye = Text(e, "Goodbye"),
                Insult = Text(e, "Insult"),
                React = Text(e, "React"),
                AnswerFirst = Text(e, "AnswerFirst"),
                Threads = e.Elements("Thread").Select(Item).ToList(),
                Own = e.Elements("Own").Select(Item).ToList(),
            };
        }

        static StateRules ReadStates(XElement e)
        {
            List<StateGo> Go(XElement from) => from.Elements("Go").Select(g => new StateGo
            {
                To = (string)g.Attribute("to"),
                Beat = (int?)g.Attribute("beat") ?? 1,
                If = Tokens(g, "if"),
                After = (int?)g.Attribute("after") ?? 0,
            }).ToList();
            return new StateRules
            {
                Start = (string)e.Attribute("start"),
                Always = Go(e),
                States = e.Elements("State").Select(s => new ConversationState
                {
                    Id = (string)s.Attribute("id"),
                    Aside = (bool?)s.Attribute("aside") ?? false,
                    Offers = Tokens(s, "offers"),
                    Text = Text(s, "Text"),
                    Beats = s.Elements("Beat").Select(b => new StateBeat
                    {
                        Offers = Tokens(b, "offers"),
                        Asks = (bool?)b.Attribute("asks") ?? false,
                        Text = string.IsNullOrWhiteSpace(b.Value) ? null : b.Value.Trim(),
                    }).ToList(),
                    Go = Go(s),
                }).ToList(),
            };
        }

        static List<StateChange> ReadStateChanges(XElement e)
        {
            return (e?.Elements("State") ?? Enumerable.Empty<XElement>()).Select(s => new StateChange
            {
                Id = (string)s.Attribute("id"),
                Text = Text(s, "Text"),
                Beats = s.Elements("Beat").ToDictionary(b => (int)b.Attribute("number"), b => b.Value.Trim()),
            }).ToList();
        }

        static AgendaChanges ReadAgendaChanges(XElement e)
        {
            if (e == null)
                return null;
            return new AgendaChanges
            {
                Fade = (float?)e.Attribute("fade"),
                Goodbye = Text(e, "Goodbye"),
                Insult = Text(e, "Insult"),
                Items = e.Elements("Thread").Concat(e.Elements("Own")).Select(i => new AgendaChange
                {
                    Id = (string)i.Attribute("id"),
                    Priority = (float?)i.Attribute("priority"),
                    Asks = (bool?)i.Attribute("asks"),
                    Grow = (float?)i.Attribute("grow"),
                    Text = string.IsNullOrWhiteSpace(i.Value) ? null : i.Value.Trim(),
                }).ToList(),
            };
        }

        // Without <Memory> there are no kinds of facts: characters then remember only how it went.
        static MemoryRules ReadMemoryRules(XElement e)
        {
            var rules = new MemoryRules();
            if (e == null)
                return rules;
            rules.MaxMeetings = (int?)e.Attribute("maxMeetings") ?? rules.MaxMeetings;
            rules.MaxItems = (int?)e.Attribute("maxItems") ?? rules.MaxItems;
            rules.PromptItems = (int?)e.Attribute("promptItems") ?? rules.PromptItems;
            rules.PromiseImportance = (int?)e.Attribute("promiseImportance") ?? rules.PromiseImportance;
            rules.Fade = (float?)e.Attribute("fade") ?? rules.Fade;
            rules.MaxStartChange = (int?)e.Attribute("maxStartChange") ?? rules.MaxStartChange;
            rules.StartChangeDivisor = (int?)e.Attribute("startChangeDivisor") ?? rules.StartChangeDivisor;
            rules.Kinds = e.Elements("Kind").Select(k => new MemoryKind
            {
                Id = (string)k.Attribute("id"),
                Importance = (int)k.Attribute("importance"),
                Keep = (bool?)k.Attribute("keep") ?? false,
                Signs = Signs(k),
                Description = k.Value.Trim(),
            }).ToList();
            return rules;
        }

        public static List<CharacterDefinition> LoadCharacters(string dataRoot, List<string> errors)
        {
            var characters = new List<CharacterDefinition>();
            string dir = Path.Combine(dataRoot, "Characters");
            if (!Directory.Exists(dir))
            {
                errors.Add($"Character folder not found: {dir}");
                return characters;
            }

            string xsd = Schema(dataRoot, "character.xsd");
            foreach (string file in Directory.GetFiles(dir, "*.xml").OrderBy(f => f))
            {
                XDocument doc = LoadValidated(file, xsd, errors);
                if (doc == null)
                    continue;

                CharacterDefinition character = ReadCharacter(doc.Root);
                character.SourceFile = Path.GetFileName(file);

                if (!CheckRules(character, errors))
                    continue;
                if (characters.Any(c => c.Id == character.Id))
                {
                    errors.Add($"{character.SourceFile}: duplicate character id '{character.Id}', skipped.");
                    continue;
                }
                characters.Add(character);
            }
            return characters;
        }

        static string Schema(string dataRoot, string file)
        {
            return Path.Combine(dataRoot, "Schemas", file);
        }

        // References between files, which a single-document XSD cannot check.
        static void CheckCrossReferences(GameData data, List<string> errors)
        {
            foreach (CharacterDefinition c in data.Characters)
            {
                foreach (string id in c.BehaviourOverrides.Keys.ToList())
                {
                    if (data.Analysis.FindBehaviour(id) != null)
                        continue;
                    errors.Add($"{c.SourceFile}: override for unknown behaviour '{id}' (not in analysis.xml), ignored.");
                    c.BehaviourOverrides.Remove(id);
                }
                foreach (StateChange change in c.States)
                {
                    ConversationState state = data.Analysis.States.Find(change.Id);
                    if (state == null)
                        errors.Add($"{c.SourceFile}: there is no state '{change.Id}' in analysis.xml.");
                    else if (change.Beats.Keys.Any(n => n > state.Beats.Count))
                        errors.Add($"{c.SourceFile}: the state '{change.Id}' has only {state.Beats.Count} beats.");
                }
                foreach (PracticeMoment m in c.Moments)
                {
                    foreach (string id in m.For.Where(id => data.Analysis.FindTechnique(id) == null))
                        errors.Add($"{c.SourceFile}: moment '{m.Id}' is for the technique '{id}', which is not in analysis.xml.");
                }

                var criteria = new HashSet<string>(c.Rubric.Criteria.Select(cr => cr.Id));
                foreach (BehaviourDefinition b in data.Analysis.Behaviours)
                {
                    if (b.Criterion != null && !criteria.Contains(b.Criterion))
                        DialogLog.Warning($"{c.SourceFile}: rubric has no criterion '{b.Criterion}', behaviour '{b.Id}' will not count towards a criterion.");
                }
                if (!string.IsNullOrEmpty(c.Voice?.KokoroVoice) && KokoroCatalog.Find(c.Voice.KokoroVoice) == null)
                    DialogLog.Warning($"{c.SourceFile}: unknown Kokoro voice '{c.Voice.KokoroVoice}', falling back to default for gender '{c.Voice.Gender}'.");
                if (c.Voice?.Tones != null)
                {
                    foreach (SpeechTone t in c.Voice.Tones)
                    {
                        if (!string.IsNullOrEmpty(t.BlendVoice) && KokoroCatalog.Find(t.BlendVoice) == null)
                            DialogLog.Warning($"{c.SourceFile}: tone '{t.Id}' uses unknown Kokoro blend voice '{t.BlendVoice}', blend will be ignored.");
                    }
                }
            }
        }

        // Returns null (and adds to errors) if the file is missing, malformed or breaks the schema.
        static XDocument LoadValidated(string xmlPath, string xsdPath, List<string> errors)
        {
            string fileName = Path.GetFileName(xmlPath);
            if (!File.Exists(xmlPath))
            {
                errors.Add($"Missing file: {xmlPath}");
                return null;
            }

            var schemaErrors = new List<string>();
            var settings = new XmlReaderSettings { ValidationType = ValidationType.Schema };
            settings.ValidationEventHandler += (sender, e) =>
                schemaErrors.Add($"{fileName}:{e.Exception?.LineNumber}: {e.Message}");

            try
            {
                settings.Schemas.Add(null, xsdPath);
                XDocument doc;
                using (XmlReader reader = XmlReader.Create(xmlPath, settings))
                    doc = XDocument.Load(reader, LoadOptions.SetLineInfo);

                if (schemaErrors.Count > 0)
                {
                    errors.AddRange(schemaErrors);
                    return null;
                }
                return doc;
            }
            catch (Exception e) when (e is XmlException || e is XmlSchemaException || e is IOException)
            {
                errors.Add($"{fileName}: {e.Message}");
                return null;
            }
        }

        // Checks the schema cannot express (XSD 1.0 has no cross-attribute assertions).
        static bool CheckRules(CharacterDefinition c, List<string> errors)
        {
            bool ok = true;
            if (c.Rules.MinTurns > c.Rules.MaxTurns)
            {
                errors.Add($"{c.SourceFile}: minTurns ({c.Rules.MinTurns}) is greater than maxTurns ({c.Rules.MaxTurns}).");
                ok = false;
            }

            if (c.Rapport.LeaveBelow >= c.Rapport.Start || c.Rapport.LeaveBelow >= c.Rapport.ColdBelow)
            {
                errors.Add($"{c.SourceFile}: RapportRules leaveBelow ({c.Rapport.LeaveBelow}) must be lower than start and coldBelow.");
                ok = false;
            }
            if (c.Rapport.ColdBelow >= c.Rapport.WarmAbove)
            {
                errors.Add($"{c.SourceFile}: RapportRules coldBelow ({c.Rapport.ColdBelow}) must be lower than warmAbove ({c.Rapport.WarmAbove}).");
                ok = false;
            }

            foreach (string id in c.EmotionalCues.SelectMany(q => q.Reveals).Where(id => c.Disclosures.All(d => d.Id != id)))
            {
                errors.Add($"{c.SourceFile}: a cue reveals \"{id}\", but there is no detail with that id.");
                ok = false;
            }

            float weightSum = c.Rubric.Criteria.Sum(cr => cr.Weight);
            if (Math.Abs(weightSum - 1f) > 0.01f)
            {
                errors.Add($"{c.SourceFile}: rubric weights add up to {weightSum:0.00}, expected 1.00.");
                ok = false;
            }
            return ok;
        }

        static CharacterDefinition ReadCharacter(XElement root)
        {
            var c = new CharacterDefinition
            {
                Id = (string)root.Attribute("id"),
                Language = (string)root.Attribute("lang") ?? "en",
                Difficulty = (string)root.Attribute("difficulty"),
                Name = Text(root, "Name"),
                Age = (int)root.Element("Age"),
                Occupation = Text(root, "Occupation"),
                Background = Text(root, "Background"),
                SecretGoal = Text(root.Element("Goals"), "SecretGoal"),
                Incentive = Text(root.Element("Goals"), "Incentive"),
                Greeting = Text(root, "Greeting"),
            };

            XElement personality = root.Element("Personality");
            XElement ocean = personality.Element("OCEAN");
            c.Ocean = new Ocean
            {
                Openness = Float(ocean, "O"),
                Conscientiousness = Float(ocean, "C"),
                Extraversion = Float(ocean, "E"),
                Agreeableness = Float(ocean, "A"),
                Neuroticism = Float(ocean, "N"),
            };
            c.PersonalityDescription = Text(personality, "Description");

            XElement style = root.Element("CommunicationStyle");
            c.Style = new CommunicationStyle
            {
                Directness = (string)style.Attribute("directness"),
                Humor = (string)style.Attribute("humor"),
                Verbosity = (string)style.Attribute("verbosity"),
                BoundaryStrictness = (string)style.Attribute("boundaries"),
                Guesses = (bool?)style.Attribute("guesses") ?? false,
                Description = style.Value.Trim(),
            };

            XElement voice = root.Element("Voice");
            if (voice != null)
            {
                c.Voice = new VoiceProfile
                {
                    PreferredVoices = ((string)voice.Attribute("preferred") ?? "")
                        .Split(',')
                        .Select(s => s.Trim())
                        .Where(s => s.Length > 0)
                        .ToList(),
                    Gender = (string)voice.Attribute("gender") ?? "neutral",
                    Rate = Math.Max(-10, Math.Min(10, (int?)voice.Attribute("rate") ?? 0)),
                    Pitch = Math.Max(-10, Math.Min(10, (int?)voice.Attribute("pitch") ?? 0)),
                    Volume = Math.Max(0, Math.Min(100, (int?)voice.Attribute("volume") ?? 100)),
                    KokoroVoice = ((string)voice.Attribute("kokoro") ?? "").Trim(),
                    Speed = voice.Attribute("speed") != null ? Math.Max(0.5f, Math.Min(2f, Float(voice, "speed"))) : 1f,
                    Tones = voice.Elements("Tone").Select(ReadSpeechTone).ToList(),
                };
            }

            XElement interests = root.Element("Interests");
            c.Likes = interests.Elements("Like").Select(e => e.Value.Trim()).ToList();
            c.Dislikes = interests.Elements("Dislike").Select(e => e.Value.Trim()).ToList();

            c.Boundaries = root.Element("Boundaries").Elements("Boundary").Select(e => new Boundary
            {
                Id = (string)e.Attribute("id"),
                Severity = (string)e.Attribute("severity") ?? "medium",
                OnceIsFine = (bool?)e.Attribute("onceIsFine") ?? false,
                Description = e.Value.Trim(),
            }).ToList();

            XElement triggers = root.Element("Triggers");
            if (triggers != null)
            {
                c.Triggers = triggers.Elements("Trigger").Select(e => new Trigger
                {
                    Id = (string)e.Attribute("id"),
                    Kind = (string)e.Attribute("kind"),
                    Effect = (string)e.Attribute("effect"),
                    Strength = (int?)e.Attribute("strength") ?? 1,
                    Topics = Text(e, "Topics"),
                    Reaction = Text(e, "Reaction"),
                }).ToList();
            }

            XElement cues = root.Element("EmotionalCues");
            if (cues != null)
            {
                c.EmotionalCues = cues.Elements("Cue").Select(e => new EmotionalCue
                {
                    Id = (string)e.Attribute("id"),
                    Topic = (string)e.Attribute("topic"),
                    Description = e.Value.Trim(),
                    Says = cues.Elements("Says").Where(s => (string)s.Attribute("cue") == (string)e.Attribute("id")).Select(s => s.Value.Trim()).ToList(),
                    Signs = Signs(e),
                    Named = Signs(e, "named"),
                    ByTurn = (int?)e.Attribute("byTurn") ?? 0,
                    Reveals = Tokens(e, "reveals"),
                }).ToList();
            }

            XElement disclosures = root.Element("Disclosures");
            if (disclosures != null)
            {
                c.Disclosures = disclosures.Elements("Detail").Select(e => new Disclosure
                {
                    Id = (string)e.Attribute("id"),
                    Level = (string)e.Attribute("level"),
                    Topic = (string)e.Attribute("topic") ?? "",
                    Text = e.Value.Trim(),
                    Signs = Signs(e),
                }).ToList();
            }

            if (root.Element("Today") != null)
                c.Today = root.Element("Today").Elements("Event").Select(e => new Disclosure
                {
                    Id = (string)e.Attribute("id"),
                    Level = PromptBuilder.Surface,
                    Topic = "today",
                    Text = e.Value.Trim(),
                    Signs = Signs(e),
                    IsToday = true,
                }).ToList();
            if (root.Element("Initiative") != null)
                c.Initiative = root.Element("Initiative").Elements("Move")
                    .Select(e => new InitiativeMove { Text = e.Value.Trim(), Asks = (bool?)e.Attribute("asks") ?? false }).ToList();

            if (root.Element("Moments") != null)
                c.Moments = root.Element("Moments").Elements("Moment").Select(e => new PracticeMoment
                {
                    Id = (string)e.Attribute("id"),
                    For = Tokens(e, "for"),
                    Level = (string)e.Attribute("level"),
                    Text = e.Value.Trim(),
                    Signs = Signs(e),
                }).ToList();

            c.Agenda = ReadAgendaChanges(root.Element("Agenda"));
            c.States = ReadStateChanges(root.Element("States"));

            XElement curiosity = root.Element("Curiosity");
            if (curiosity != null)
            {
                c.Curiosity = curiosity.Elements("Ask").Select(e => new CuriosityAsk
                {
                    Level = (string)e.Attribute("level"),
                    UntilTurn = (int?)e.Attribute("untilTurn") ?? 0,
                    Text = e.Value.Trim(),
                    Signs = Signs(e),
                }).ToList();
            }

            XElement rules = root.Element("ConversationRules");
            c.Rules = new ConversationRules
            {
                MinTurns = (int)rules.Attribute("minTurns"),
                MaxTurns = (int)rules.Attribute("maxTurns"),
                MaxBoundaryStrikes = (int?)rules.Attribute("maxBoundaryStrikes") ?? 2,
            };

            XElement rapport = root.Element("RapportRules");
            c.Rapport = new RapportRules
            {
                Start = (int?)rapport?.Attribute("start") ?? 40,
                LeaveBelow = (int?)rapport?.Attribute("leaveBelow") ?? 5,
                ColdBelow = (int?)rapport?.Attribute("coldBelow") ?? 25,
                WarmAbove = (int?)rapport?.Attribute("warmAbove") ?? 65,
                Gain = (float?)rapport?.Attribute("gain") ?? 1f,
                MaxReturnBonus = (int?)rapport?.Attribute("maxReturnBonus") ?? 0,
                ReturnDivisor = (int?)rapport?.Attribute("returnDivisor") ?? 0,
            };

            XElement moods = root.Element("Moods");
            if (moods != null)
                c.Moods = new MoodNotes { Cold = Text(moods, "Cold"), Neutral = Text(moods, "Neutral"), Warm = Text(moods, "Warm"),
                    Hurt = Text(moods, "Hurt"), Touched = Text(moods, "Touched") };

            if (root.Element("VoiceSamples") != null)
                c.VoiceSamples = root.Element("VoiceSamples").Elements("Sample")
                    .Select(v => new KeyValuePair<string, string>((string)v.Attribute("to"), v.Value.Trim())).ToList();

            XElement overrides = root.Element("BehaviourOverrides");
            if (overrides != null)
            {
                foreach (XElement o in overrides.Elements("Override"))
                    c.BehaviourOverrides[(string)o.Attribute("behaviour")] = (int)o.Attribute("rapport");
            }

            XElement rubric = root.Element("EvaluationRubric");
            c.Rubric = new EvaluationRubric
            {
                TotalScore = (int?)rubric.Attribute("totalScore") ?? 100,
                Criteria = rubric.Elements("Criterion").Select(e => new Criterion
                {
                    Id = (string)e.Attribute("id"),
                    Label = (string)e.Attribute("label"),
                    Weight = Float(e, "weight"),
                    Scale = (string)e.Attribute("scale") ?? "1-5",
                    Description = Text(e, "Description"),
                }).ToList(),
            };

            return c;
        }

        // <ActionRules> is optional: without it, messages with *actions* are scored like any other.
        // That each tag exists is checked by the XSD (xs:keyref).
        // Attribute with several words: unless="hostile dismissive".
        static List<string> Tokens(XElement e, string attribute)
        {
            return ((string)e.Attribute(attribute) ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        // Comma-separated phrases: signs="Cubs game, Wrigley Field".
        static List<string> Signs(XElement e, string attribute = "signs")
        {
            return ((string)e.Attribute(attribute) ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }

        static List<ActionRule> ReadActionRules(XElement e)
        {
            if (e == null)
                return new List<ActionRule>();
            return e.Elements("Rule").Select(r => new ActionRule
            {
                Id = (string)r.Attribute("id"),
                Words = Tokens(r, "words"),
                Action = Tokens(r, "action"),
                Touch = Tokens(r, "touch"),
                Mood = Tokens(r, "mood"),
                Voice = Tokens(r, "voice"),
                Controls = (bool?)r.Attribute("controls"),
                Earned = Tokens(r, "earned"),
                Tag = (string)r.Attribute("tag"),
                Unless = Tokens(r, "unless"),
                Drop = Tokens(r, "drop"),
                DropPositive = (bool?)r.Attribute("dropPositive") ?? false,
            }).ToList();
        }

        static SpeechTone ReadSpeechTone(XElement e)
        {
            string blendVoice = null;
            float blendWeight = 0f;
            string blendRaw = ((string)e.Attribute("blend") ?? "").Trim();
            if (blendRaw.Length > 0)
            {
                int colon = blendRaw.IndexOf(':');
                if (colon > 0 && colon < blendRaw.Length - 1)
                {
                    blendVoice = blendRaw.Substring(0, colon).Trim();
                    if (float.TryParse(blendRaw.Substring(colon + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float w))
                        blendWeight = Math.Max(0f, Math.Min(0.55f, w));
                }
            }

            return new SpeechTone
            {
                Id = (string)e.Attribute("id"),
                IsDefault = (bool?)e.Attribute("default") ?? false,
                Description = e.Value.Trim(),
                Speed = e.Attribute("speed") != null ? Math.Max(0.65f, Math.Min(1.45f, Float(e, "speed"))) : 1f,
                PitchSemitones = e.Attribute("pitch") != null ? Math.Max(-4f, Math.Min(4f, Float(e, "pitch"))) : 0f,
                WarmthDb = e.Attribute("warmth") != null ? Math.Max(-8f, Math.Min(8f, Float(e, "warmth"))) : 0f,
                PresenceDb = e.Attribute("presence") != null ? Math.Max(-8f, Math.Min(8f, Float(e, "presence"))) : 0f,
                VolumePercent = Math.Max(50, Math.Min(120, (int?)e.Attribute("volume") ?? 100)),
                PauseSeconds = e.Attribute("pause") != null ? Math.Max(0f, Math.Min(1f, Float(e, "pause"))) : 0f,
                BlendVoice = blendVoice,
                BlendWeight = blendWeight,
                Posture = (string)e.Attribute("posture") ?? "composed",
            };
        }

        // Without <Voice> spoken lines are only written down.
        static VoiceRules ReadVoiceRules(XElement e)
        {
            var rules = new VoiceRules();
            if (e == null)
                return rules;
            if (e.Attribute("minSeconds") != null)
                rules.MinSeconds = Float(e, "minSeconds");
            rules.ModelMustAgree = (bool?)e.Attribute("modelMustAgree") ?? false;
            rules.CheckText = Text(e, "Check");
            rules.FirstTime = Text(e, "FirstTime");
            rules.Tones = e.Elements("Tone").Select(t => new VoiceTone
            {
                Id = (string)t.Attribute("id"),
                Needs = (int?)t.Attribute("needs") ?? 1,
                Leads = (bool?)t.Attribute("leads") ?? false,
                Description = Text(t, "Description"),
                Hint = Text(t, "Hint"),
                Signs = t.Elements("Sign").Select(s => new VoiceSign
                {
                    Measure = (string)s.Attribute("measure"),
                    Above = (float?)s.Attribute("above"),
                    Below = (float?)s.Attribute("below"),
                    Required = (bool?)s.Attribute("required") ?? false,
                }).ToList(),
            }).ToList();
            return rules;
        }

        // <Report> is optional; missing attributes keep the defaults from the XSD.
        static ReportRules ReadReportRules(XElement e)
        {
            var rules = new ReportRules();
            if (e == null)
                return rules;
            if (e.Attribute("evaluatorWeight") != null) rules.EvaluatorWeight = Float(e, "evaluatorWeight");
            if (e.Attribute("neutralScore") != null) rules.NeutralScore = Float(e, "neutralScore");
            if (e.Attribute("cleanScore") != null) rules.CleanScore = Float(e, "cleanScore");
            if (e.Attribute("strikePenalty") != null) rules.StrikePenalty = Float(e, "strikePenalty");
            foreach (XElement start in e.Elements("Start"))
                rules.StartScores[(string)start.Attribute("criterion")] = Float(start, "score");
            rules.PointsPerStep = (int?)e.Attribute("pointsPerStep") ?? rules.PointsPerStep;
            rules.PatternSessions = (int?)e.Attribute("patternSessions") ?? rules.PatternSessions;
            rules.PatternMinSessions = (int?)e.Attribute("patternMinSessions") ?? rules.PatternMinSessions;
            return rules;
        }

        static ModelRole ReadModelRole(XElement e)
        {
            return new ModelRole
            {
                Model = (string)e.Attribute("model"),
                Temperature = Float(e, "temperature"),
                ContextLength = (int?)e.Attribute("contextLength") ?? 8192,
                MaxTokens = (int?)e.Attribute("maxTokens") ?? 256,
                RepeatPenalty = e.Attribute("repeatPenalty") != null ? Float(e, "repeatPenalty") : 0f,
            };
        }

        static string Text(XElement parent, string name)
        {
            return parent?.Element(name)?.Value.Trim();
        }

        // Invariant culture: a Bulgarian Windows locale would otherwise expect "0,8".
        static float Float(XElement e, string attribute)
        {
            return float.Parse((string)e.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
