using System.Collections.Generic;

namespace Dialog
{
    // In-memory form of a scenario XML file (see Schemas/scenario.xsd): where and why
    // a conversation with a character takes place.
    public class ScenarioDefinition
    {
        public string Id;
        public string CharacterId;
        public string SourceFile;
        public string Title;
        public string Setting;
        public string Situation;
        public string PlayerBrief;
        // null = use the character's own greeting
        public string Greeting;
        // Greetings for returning players by how they parted (cold | neutral | warm); "" = any other.
        public Dictionary<string, string> ReturnGreetings = new Dictionary<string, string>();

        // null = Greeting is used for returning players too
        public string ReturnGreeting(string feeling)
        {
            return ReturnGreetings.TryGetValue(feeling, out string text) || ReturnGreetings.TryGetValue("", out text) ? text : null;
        }
    }
}
