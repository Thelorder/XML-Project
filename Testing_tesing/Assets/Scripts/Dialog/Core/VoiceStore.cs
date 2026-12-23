using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace Dialog
{
    // The player's normal voice, as five numbers: {root}/{playerId}.xml (see Schemas/voice.xsd).
    // Recordings themselves are thrown away, unless settings.xml says keepRecordings="true".
    public class VoiceStore
    {
        readonly string root;
        readonly XmlSchemaSet schema = new XmlSchemaSet();
        // Guests have no file; their voice is known until the game closes.
        readonly Dictionary<string, VoiceMeasure> known = new Dictionary<string, VoiceMeasure>();

        // root: e.g. Application.persistentDataPath/voice. xsdPath: Schemas/voice.xsd.
        public VoiceStore(string root, string xsdPath)
        {
            this.root = root;
            schema.Add(null, xsdPath);
        }

        // null = this player has not done the voice check yet.
        public VoiceMeasure Load(string playerId)
        {
            playerId = playerId ?? "";
            if (known.TryGetValue(playerId, out VoiceMeasure voice) || playerId == "" || !File.Exists(PathFor(playerId)))
                return voice;
            try
            {
                XDocument doc = XDocument.Load(PathFor(playerId));
                string error = Validate(doc);
                if (error == null)
                    return known[playerId] = FromXml(doc.Root);
                DialogLog.Warning("[Voice] The saved voice cannot be read, a new voice check is needed: " + error);
            }
            catch (Exception e) when (e is XmlException || e is IOException || e is UnauthorizedAccessException)
            {
                DialogLog.Warning("[Voice] The saved voice cannot be read, a new voice check is needed: " + e.Message);
            }
            return null;
        }

        public void Save(string playerId, VoiceMeasure voice)
        {
            playerId = playerId ?? "";
            known[playerId] = voice;
            if (playerId != "")
                Write(ToXml("Voice", voice, new XAttribute("player", HistoryStore.SafeId(playerId))), PathFor(playerId));
        }

        // For testing speech models on the same clips later: the sound and what the game made of it.
        public void KeepRecording(byte[] wav, VoiceReading reading)
        {
            string path = Path.Combine(root, "recordings", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            XElement e = ToXml("Recording", reading.Measure, new XAttribute("heard", reading.Heard ?? ""), new XAttribute("tone", reading.Tone ?? "none"));
            e.Add(new XElement("Text", reading.Text));
            if (reading.Change != null)
                e.Add(new XElement("Change", $"{reading.Change} ({reading.Why})"));
            if (Write(e, path + ".xml"))
                File.WriteAllBytes(path + ".wav", wav);
        }

        bool Write(XElement e, string path)
        {
            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), e);
            string error = Validate(doc);
            try
            {
                if (error == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    doc.Save(path);
                    return true;
                }
            }
            catch (Exception x) when (x is IOException || x is UnauthorizedAccessException)
            {
                error = x.Message;
            }
            DialogLog.Warning($"[Voice] {Path.GetFileName(path)} not saved: {error}");
            return false;
        }

        string Validate(XDocument doc)
        {
            string error = null;
            doc.Validate(schema, (sender, e) => error = error ?? e.Message);
            return error;
        }

        string PathFor(string playerId) => Path.Combine(root, HistoryStore.SafeId(playerId) + ".xml");

        static XElement ToXml(string name, VoiceMeasure v, params XAttribute[] first)
        {
            XAttribute Number(string id, float value) => new XAttribute(id, value.ToString("0.##", CultureInfo.InvariantCulture));
            return new XElement(name, first,
                Number("pitch", v.Pitch), Number("melody", v.Melody), Number("volume", v.Volume),
                Number("speed", v.Speed), Number("pauses", v.SecondsPerBreak));
        }

        static VoiceMeasure FromXml(XElement e)
        {
            return new VoiceMeasure
            {
                Pitch = (float)e.Attribute("pitch"),
                Melody = (float)e.Attribute("melody"),
                Volume = (float)e.Attribute("volume"),
                Speed = (float)e.Attribute("speed"),
                PauseSeconds = (float)e.Attribute("pauses"),
                Breaks = 1,
            };
        }
    }
}
