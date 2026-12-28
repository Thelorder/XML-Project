using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    public enum IssueLevel { Info, Warning, Error }

    public class StartupIssue
    {
        public IssueLevel Level;
        public string Text;

        public StartupIssue(IssueLevel level, string text)
        {
            Level = level;
            Text = text;
        }
    }

    // An NPC placed in the scene (NpcInteractable), described without Unity types.
    public struct NpcPlacement
    {
        public string ObjectName;
        public string CharacterId;
        public string ScenarioId;
    }

    // What can go wrong before the first conversation, in words a player can act on:
    // invalid XML, an NPC pointing at a character that did not load, Ollama not running,
    // a model in settings.xml that was never pulled. Nothing here throws; the game keeps
    // running and only the affected NPCs become unavailable.
    public static class StartupChecks
    {
        public const string TagsPath = "/api/tags";

        // Problems in the XML data and the scene wiring. Fills unavailable with the character
        // ids that cannot be talked to.
        public static List<StartupIssue> CheckData(GameData data, IEnumerable<string> loadErrors,
            IEnumerable<NpcPlacement> npcs, ISet<string> unavailable)
        {
            var issues = loadErrors.Select(e => new StartupIssue(IssueLevel.Error, "XML: " + e)).ToList();

            var placed = new HashSet<string>();
            foreach (NpcPlacement npc in npcs)
            {
                placed.Add(npc.CharacterId);
                CharacterDefinition character = data.FindCharacter(npc.CharacterId);
                if (character == null)
                {
                    issues.Add(new StartupIssue(IssueLevel.Error,
                        $"NPC '{npc.ObjectName}' uses character '{npc.CharacterId}', but no valid Characters/{npc.CharacterId}.xml was loaded. That NPC is unavailable."));
                    unavailable.Add(npc.CharacterId);
                    continue;
                }

                ScenarioDefinition scenario = data.FindScenario(npc.ScenarioId, character.Id);
                if (!string.IsNullOrEmpty(npc.ScenarioId) && (scenario == null || scenario.Id != npc.ScenarioId))
                {
                    string fallback = scenario != null ? $"'{scenario.Id}' is used instead" : $"{character.Name}'s own greeting is used";
                    issues.Add(new StartupIssue(IssueLevel.Warning,
                        $"NPC '{npc.ObjectName}' asks for scenario '{npc.ScenarioId}', which does not exist for {character.Name}; {fallback}."));
                }
                else if (scenario == null)
                {
                    issues.Add(new StartupIssue(IssueLevel.Warning, $"{character.Name} has no scenario file; the character's own greeting is used."));
                }
            }

            foreach (CharacterDefinition c in data.Characters.Where(c => !placed.Contains(c.Id)))
                issues.Add(new StartupIssue(IssueLevel.Info, $"{c.Name} ({c.SourceFile}) loaded but has no NPC in this scene."));
            return issues;
        }

        // installed = model names from Ollama's /api/tags, or null if Ollama did not answer.
        public static List<StartupIssue> CheckModels(GameSettings settings, IReadOnlyCollection<string> installed, string connectionError)
        {
            var issues = new List<StartupIssue>();
            if (installed == null)
            {
                issues.Add(new StartupIssue(IssueLevel.Error,
                    $"Ollama is not reachable at {settings.OllamaUrl} ({connectionError}). Start or install Ollama, then restart the game. Nobody can be talked to until then."));
                return issues;
            }

            foreach (var group in MissingRoles(settings, installed))
            {
                string uses = string.Join(", ", group.Select(r => r.Use));
                issues.Add(new StartupIssue(IssueLevel.Error,
                    $"Model '{group.Key}' ({uses}, from settings.xml) is not installed. Run: ollama pull {group.Key}"));
            }
            return issues;
        }

        // The models from settings.xml that Ollama does not have.
        public static List<string> MissingModels(GameSettings settings, IReadOnlyCollection<string> installed)
        {
            return MissingRoles(settings, installed).Select(g => g.Key).ToList();
        }

        // Per model, what it is used for.
        static IEnumerable<IGrouping<string, (string Use, ModelRole Role)>> MissingRoles(GameSettings settings, IReadOnlyCollection<string> installed)
        {
            var roles = new List<(string Use, ModelRole Role)> { ("Actor", settings.Actor), ("Analyzer", settings.Analyzer), ("Evaluator", settings.Evaluator) };
            if (settings.Microphone != null)
                roles.Add(("Microphone", settings.Microphone.Role));
            return roles.GroupBy(r => r.Role.Model).Where(g => !IsInstalled(g.Key, installed));
        }

        // Ollama treats "gemma4" and "gemma4:latest" as the same model.
        public static bool IsInstalled(string model, IEnumerable<string> installed)
        {
            string wanted = Normalise(model);
            return installed.Any(m => Normalise(m) == wanted);
        }

        static string Normalise(string model)
        {
            string m = (model ?? "").Trim().ToLowerInvariant();
            return m.Contains(":") ? m : m + ":latest";
        }

        // Body of GET /api/tags: {"models":[{"name":"gemma4:e4b", ...}, ...]}. Null if unreadable.
        public static List<string> ParseTags(string json)
        {
            try
            {
                return JObject.Parse(json)["models"]?
                    .Select(m => (string)m["name"] ?? (string)m["model"])
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToList() ?? new List<string>();
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return null;
            }
        }

        public static bool HasErrors(IEnumerable<StartupIssue> issues)
        {
            return issues.Any(i => i.Level == IssueLevel.Error);
        }
    }
}
