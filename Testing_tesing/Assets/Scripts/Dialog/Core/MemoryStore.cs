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
    // Reads and writes the characters' memories, one file per player and character:
    // {root}/{playerId}/{characterId}.xml, checked against Schemas/memory.xsd both ways.
    // The anonymous player id is the only link to the login.
    public class MemoryStore
    {
        readonly string root;
        readonly XmlSchemaSet schema;

        // root: e.g. Application.persistentDataPath/memory. xsdPath: Schemas/memory.xsd.
        public MemoryStore(string root, string xsdPath)
        {
            this.root = root;
            schema = new XmlSchemaSet();
            schema.Add(null, xsdPath);
        }

        // An empty memory if there is none yet, or if the file is damaged (it is then rebuilt from the session history).
        public NpcMemory Load(string playerId, string characterId)
        {
            string path = PathFor(playerId, characterId);
            if (File.Exists(path))
            {
                NpcMemory memory = null;
                string error;
                try
                {
                    memory = Read(XDocument.Load(path), out error);
                }
                catch (Exception e) when (e is XmlException || e is IOException || e is UnauthorizedAccessException)
                {
                    error = e.Message;
                }
                if (memory != null)
                    return memory;
                DialogLog.Warning($"[Memory] {Path.GetFileName(path)} cannot be read, starting again: {error}");
            }
            return new NpcMemory { PlayerId = HistoryStore.SafeId(playerId), CharacterId = characterId };
        }

        public bool Save(NpcMemory memory)
        {
            XDocument doc = ToXml(memory);
            string error = Validate(doc);
            if (error != null)
            {
                DialogLog.Warning("[Memory] Not saved: " + error);
                return false;
            }
            string path = PathFor(memory.PlayerId, memory.CharacterId);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                // First a new file, then the swap: closing the game halfway never leaves half a memory or none.
                string temp = path + ".tmp";
                doc.Save(temp);
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Not lost: the session history still has the conversation.
                DialogLog.Warning("[Memory] Not saved: " + e.Message);
                return false;
            }
        }

        // null (and an error) if the document does not follow memory.xsd.
        public NpcMemory Read(XDocument doc, out string error)
        {
            error = Validate(doc);
            return error == null ? FromXml(doc.Root) : null;
        }

        string PathFor(string playerId, string characterId)
        {
            return Path.Combine(root, HistoryStore.SafeId(playerId), characterId + ".xml");
        }

        string Validate(XDocument doc)
        {
            string error = null;
            doc.Validate(schema, (sender, e) => error = error ?? e.Message);
            return error;
        }

        // ---------- XML <-> NpcMemory ----------

        public static XDocument ToXml(NpcMemory m)
        {
            var root = new XElement("Memory",
                new XAttribute("player", HistoryStore.SafeId(m.PlayerId)),
                new XAttribute("character", m.CharacterId),
                new XAttribute("meetings", m.MeetingCount),
                new XAttribute("lastSession", m.LastSession ?? ""));

            foreach (MemoryMeeting x in m.Meetings)
            {
                root.Add(new XElement("Meeting",
                    new XAttribute("number", x.Number),
                    new XAttribute("session", x.Session),
                    new XAttribute("ended", XmlConvert.ToString(x.Ended, XmlDateTimeSerializationMode.Local)),
                    new XAttribute("endReason", x.EndReason ?? "unknown"),
                    new XAttribute("feeling", x.Feeling),
                    new XAttribute("rapport", x.FinalRapport.ToString("0.#", CultureInfo.InvariantCulture)),
                    new XAttribute("strikes", x.Strikes),
                    x.Boundary != null ? new XAttribute("boundary", x.Boundary) : null,
                    x.Pending ? new XAttribute("pending", true) : null,
                    !string.IsNullOrEmpty(x.Summary) ? new XElement("Summary", x.Summary) : null,
                    !string.IsNullOrEmpty(x.Moment) ? new XElement("Moment", new XAttribute("effect", x.MomentHurt ? "hurt" : "kind"), x.Moment) : null,
                    x.Topics.Select(t => new XElement("Topic", new XAttribute("id", t.Id), new XAttribute("handled", t.HandledWell ? "well" : "badly")))));
            }
            foreach (string id in m.Told)
                root.Add(new XElement("Told", new XAttribute("id", id)));
            foreach (MemoryItem i in m.Items.OrderBy(i => i.IsPromise))
            {
                root.Add(new XElement(i.IsPromise ? "Promise" : "Fact",
                    new XAttribute("id", i.Id),
                    i.IsPromise ? new XAttribute("by", i.PromisedBy) : new XAttribute("kind", i.Kind),
                    i.Settled ? new XAttribute("settled", true) : null,
                    new XAttribute("mentions", i.Mentions),
                    new XAttribute("lastMeeting", i.LastMeeting),
                    new XAttribute("keywords", string.Join(", ", i.Keywords)),
                    new XElement("Text", i.Text),
                    !string.IsNullOrEmpty(i.Quote) ? new XElement("Quote", i.Quote) : null));
            }
            return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        }

        // For a document that has been validated, or a test.
        public static NpcMemory FromXml(XElement root)
        {
            return new NpcMemory
            {
                PlayerId = (string)root.Attribute("player"),
                CharacterId = (string)root.Attribute("character"),
                MeetingCount = (int)root.Attribute("meetings"),
                LastSession = (string)root.Attribute("lastSession"),
                Meetings = root.Elements("Meeting").Select(e => new MemoryMeeting
                {
                    Number = (int)e.Attribute("number"),
                    Session = (string)e.Attribute("session"),
                    Ended = (DateTime)e.Attribute("ended"),
                    EndReason = (string)e.Attribute("endReason"),
                    Feeling = (string)e.Attribute("feeling"),
                    FinalRapport = float.Parse((string)e.Attribute("rapport"), NumberStyles.Float, CultureInfo.InvariantCulture),
                    Strikes = (int?)e.Attribute("strikes") ?? 0,
                    Boundary = (string)e.Attribute("boundary"),
                    Pending = (bool?)e.Attribute("pending") ?? false,
                    Summary = e.Element("Summary")?.Value.Trim(),
                    Moment = e.Element("Moment")?.Value.Trim(),
                    MomentHurt = (string)e.Element("Moment")?.Attribute("effect") == "hurt",
                    Topics = e.Elements("Topic").Select(t => new TriggerHit
                    {
                        Id = (string)t.Attribute("id"),
                        HandledWell = (string)t.Attribute("handled") == "well",
                    }).ToList(),
                }).OrderByDescending(x => x.Number).ToList(),
                Told = root.Elements("Told").Select(e => (string)e.Attribute("id")).ToList(),
                Items = root.Elements().Where(e => e.Name == "Fact" || e.Name == "Promise").Select(e => new MemoryItem
                {
                    Id = (string)e.Attribute("id"),
                    PromisedBy = (string)e.Attribute("by"),
                    Kind = (string)e.Attribute("kind"),
                    Settled = (bool?)e.Attribute("settled") ?? false,
                    Mentions = (int?)e.Attribute("mentions") ?? 1,
                    LastMeeting = (int?)e.Attribute("lastMeeting") ?? 1,
                    Keywords = ((string)e.Attribute("keywords") ?? "").Split(',').Select(k => k.Trim()).Where(k => k.Length > 0).ToList(),
                    Text = e.Element("Text").Value.Trim(),
                    Quote = e.Element("Quote")?.Value.Trim(),
                }).ToList(),
            };
        }
    }
}
