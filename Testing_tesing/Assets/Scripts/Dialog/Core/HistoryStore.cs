using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace Dialog
{
    // Local session history: one XML file per conversation under
    // {root}/{playerId}/session-{yyyyMMdd-HHmmss}-{character}.xml, validated against
    // Schemas/session.xsd when written and when read. Nothing leaves the machine.
    public class HistoryStore
    {
        public const string GuestId = "guest";

        readonly string root;
        readonly XmlSchemaSet schema;

        // root: e.g. Application.persistentDataPath/history. xsdPath: Schemas/session.xsd.
        public HistoryStore(string root, string xsdPath)
        {
            this.root = root;
            schema = new XmlSchemaSet();
            schema.Add(null, xsdPath);
        }

        // Writes the report. Returns the file path, or null (and an error) if it doesn't validate.
        public string Save(SessionReport report, bool storeTranscripts, out string error)
        {
            XDocument doc = ToXml(report, storeTranscripts);
            error = Validate(doc);
            if (error != null)
                return null;

            string dir = Path.Combine(root, SafeId(report.PlayerId));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, $"session-{report.Started:yyyyMMdd-HHmmss}-{report.CharacterId}.xml");
            doc.Save(path);
            return path;
        }

        // The player's most recent sessions, newest first (optionally only with one character).
        // Files that fail validation are skipped, never half-read.
        // after: only sessions newer than the one with this id; older files are not even opened.
        public List<SessionReport> LoadRecent(string playerId, int count, string characterId = null, string after = null)
        {
            var reports = new List<SessionReport>();
            string dir = Path.Combine(root, SafeId(playerId));
            if (!Directory.Exists(dir))
                return reports;

            // File names start with the timestamp, so name order is time order.
            foreach (string file in Directory.GetFiles(dir, characterId == null ? "session-*.xml" : $"session-*-{characterId}.xml").OrderByDescending(f => f))
            {
                if (reports.Count >= count || (after != null && string.CompareOrdinal(Path.GetFileName(file), "session-" + after + ".xml") <= 0))
                    break;
                SessionReport report = Load(file, out string error);
                if (report == null)
                {
                    DialogLog.Warning($"History file {Path.GetFileName(file)} skipped: {error}");
                    continue;
                }
                if (characterId == null || report.CharacterId == characterId)
                    reports.Add(report);
            }
            return reports;
        }

        // One session by its id, or null.
        public SessionReport Find(string playerId, string sessionId)
        {
            string path = Path.Combine(root, SafeId(playerId), "session-" + sessionId + ".xml");
            return File.Exists(path) ? Load(path, out _) : null;
        }

        public SessionReport Load(string path, out string error)
        {
            try
            {
                XDocument doc = XDocument.Load(path);
                error = Validate(doc);
                return error == null ? FromXml(doc.Root) : null;
            }
            catch (Exception e) when (e is XmlException || e is IOException)
            {
                error = e.Message;
                return null;
            }
        }

        string Validate(XDocument doc)
        {
            string error = null;
            doc.Validate(schema, (sender, e) => error = error ?? e.Message);
            return error;
        }

        // The player id becomes a folder name: keep it to the characters the XSD allows.
        public static string SafeId(string playerId)
        {
            string id = Regex.Replace(playerId ?? "", "[^A-Za-z0-9_-]", "");
            return id.Length == 0 ? GuestId : id.Length > 64 ? id.Substring(0, 64) : id;
        }

        // ---------- XML <-> SessionReport ----------

        static XDocument ToXml(SessionReport r, bool storeTranscripts)
        {
            var session = new XElement("Session",
                new XAttribute("id", r.Id),
                new XAttribute("player", SafeId(r.PlayerId)),
                new XAttribute("character", r.CharacterId),
                r.ScenarioId != null ? new XAttribute("scenario", r.ScenarioId) : null,
                r.Difficulty != null ? new XAttribute("difficulty", r.Difficulty) : null,
                r.Technique != null ? new XAttribute("technique", r.Technique) : null,
                new XAttribute("started", Date(r.Started)),
                new XAttribute("ended", Date(r.Ended)),
                new XAttribute("endReason", r.EndReason ?? "unknown"),
                new XAttribute("turns", r.PlayerTurns),
                new XAttribute("minTurns", r.MinTurns),
                new XAttribute("maxTurns", r.MaxTurns));

            session.Add(new XElement("Rapport",
                new XAttribute("start", Num(r.StartRapport)),
                r.StartChange != 0 ? new XAttribute("startChange", r.StartChange) : null,
                new XAttribute("final", Num(r.FinalRapport)),
                new XAttribute("strikes", r.Strikes),
                new XAttribute("maxStrikes", r.MaxStrikes),
                new XAttribute("coldBelow", r.ColdBelow),
                new XAttribute("warmAbove", r.WarmAbove)));

            var scores = new XElement("Scores",
                new XAttribute("total", r.Total),
                new XAttribute("max", r.MaxTotal),
                new XAttribute("evaluator", r.EvaluatorOk));
            foreach (CriterionScore c in r.Criteria)
            {
                var e = new XElement("Criterion",
                    new XAttribute("id", c.Id),
                    new XAttribute("label", c.Label ?? c.Id),
                    new XAttribute("weight", Num(c.Weight, "0.###")),
                    new XAttribute("score", Num(c.Score)),
                    new XAttribute("labelScore", Num(c.LabelScore)),
                    c.EvaluatorScore.HasValue ? new XAttribute("evaluatorScore", Num(c.EvaluatorScore.Value)) : null);
                if (!string.IsNullOrEmpty(c.Comment))
                    e.Add(new XElement("Comment", c.Comment));
                if (c.EvidenceLine > 0)
                    e.Add(new XElement("Evidence", storeTranscripts ? c.EvidenceQuote ?? "" : "",
                        new XAttribute("line", c.EvidenceLine),
                        new XAttribute("verified", c.EvidenceVerified)));
                scores.Add(e);
            }
            session.Add(scores);

            if (r.EvaluatorOk)
            {
                var feedback = new XElement("Feedback");
                if (!string.IsNullOrEmpty(r.Overview))
                    feedback.Add(new XElement("Overview", r.Overview));
                feedback.Add(r.Strengths.Select(s => new XElement("Strength", s)));
                feedback.Add(r.Weaknesses.Select(s => new XElement("Weakness", s)));
                if (!string.IsNullOrEmpty(r.Recommendation))
                    feedback.Add(new XElement("Recommendation", r.Recommendation));
                if (r.RewriteLine > 0 && !string.IsNullOrEmpty(r.RewriteText))
                    feedback.Add(new XElement("Rewrite", r.RewriteText, new XAttribute("line", r.RewriteLine)));
                session.Add(feedback);
            }
            else if (!string.IsNullOrEmpty(r.EvaluatorError))
            {
                session.Add(new XElement("EvaluatorError", r.EvaluatorError));
            }

            if (r.Patterns.Count > 0)
            {
                session.Add(new XElement("Patterns", r.Patterns.Select(p => new XElement("Pattern",
                    new XAttribute("behaviour", p.Behaviour),
                    new XAttribute("sessions", p.Sessions),
                    new XAttribute("outOf", p.OutOf),
                    new XAttribute("repeated", p.Repeated)))));
            }

            if (storeTranscripts && r.Opening != null)
                session.Add(new XElement("Opening", r.Opening));

            var turns = new XElement("Turns");
            foreach (TurnRecord t in r.Turns)
            {
                var e = new XElement("Turn",
                    new XAttribute("n", t.Number),
                    new XAttribute("line", t.Line),
                    new XAttribute("rapport", Num(t.RapportAfter)),
                    new XAttribute("delta", t.Delta),
                    new XAttribute("strike", t.Strike),
                    new XAttribute("cue", t.Cue ?? "none"),
                    t.Boundary != null ? new XAttribute("boundary", t.Boundary) : null,
                    t.Technique ? new XAttribute("technique", true) : null,
                    t.Moment != null ? new XAttribute("moment", t.Moment) : null,
                    new XAttribute("flagged", t.Flagged),
                    new XAttribute("analysisFailed", t.AnalysisFailed));
                if (storeTranscripts)
                {
                    e.Add(new XElement("Player", t.Player ?? ""));
                    if (t.PlayerShown != null)
                        e.Add(new XElement("PlayerShown", t.PlayerShown));
                    if (t.Npc != null)
                        e.Add(new XElement("Npc", t.Npc));
                    if (t.NpcShown != null)
                        e.Add(new XElement("NpcShown", t.NpcShown));
                }
                if (t.Voice?.Change != null)
                {
                    e.Add(new XElement("Voice",
                        new XAttribute("heard", t.Voice.Heard ?? ""),
                        new XAttribute("tone", t.Voice.Tone ?? "none"),
                        new XAttribute("pitch", Num(t.Voice.Change.Pitch)),
                        new XAttribute("volume", Num(t.Voice.Change.Volume)),
                        new XAttribute("speed", Num(t.Voice.Change.Speed, "0.##")),
                        new XAttribute("pauses", Num(t.Voice.Change.Pauses)),
                        new XAttribute("melody", Num(t.Voice.Change.Melody, "0.##"))));
                }
                e.Add(t.Tags.Select(tag => new XElement("Tag", new XAttribute("id", tag))));
                e.Add(t.Triggers.Select(h => new XElement("Trigger",
                    new XAttribute("id", h.Id),
                    new XAttribute("handled", h.HandledWell ? "well" : "badly"))));
                e.Add(t.Flags.Select(f => new XElement("Flag", f)));
                turns.Add(e);
            }
            session.Add(turns);

            session.Add(new XElement("TagCounts", r.TagCounts.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key)
                .Select(kv => new XElement("Tag", new XAttribute("id", kv.Key), new XAttribute("count", kv.Value)))));

            return new XDocument(new XDeclaration("1.0", "utf-8", null), session);
        }

        static SessionReport FromXml(XElement s)
        {
            XElement rapport = s.Element("Rapport");
            XElement scores = s.Element("Scores");
            XElement feedback = s.Element("Feedback");
            XElement rewrite = feedback?.Element("Rewrite");

            var r = new SessionReport
            {
                Id = (string)s.Attribute("id"),
                PlayerId = (string)s.Attribute("player"),
                CharacterId = (string)s.Attribute("character"),
                ScenarioId = (string)s.Attribute("scenario"),
                Difficulty = (string)s.Attribute("difficulty"),
                Technique = (string)s.Attribute("technique"),
                Started = (DateTime)s.Attribute("started"),
                Ended = (DateTime)s.Attribute("ended"),
                EndReason = (string)s.Attribute("endReason"),
                PlayerTurns = (int)s.Attribute("turns"),
                MinTurns = (int)s.Attribute("minTurns"),
                MaxTurns = (int)s.Attribute("maxTurns"),
                StartRapport = ParseFloat(rapport, "start"),
                StartChange = (int?)rapport.Attribute("startChange") ?? 0,
                FinalRapport = ParseFloat(rapport, "final"),
                Strikes = (int)rapport.Attribute("strikes"),
                MaxStrikes = (int)rapport.Attribute("maxStrikes"),
                ColdBelow = (int)ParseFloat(rapport, "coldBelow"),
                WarmAbove = (int)ParseFloat(rapport, "warmAbove"),
                Total = (int)scores.Attribute("total"),
                MaxTotal = (int)scores.Attribute("max"),
                EvaluatorOk = (bool)scores.Attribute("evaluator"),
                EvaluatorError = (string)s.Element("EvaluatorError"),
                Overview = (string)feedback?.Element("Overview"),
                Strengths = feedback?.Elements("Strength").Select(e => e.Value).ToList() ?? new List<string>(),
                Weaknesses = feedback?.Elements("Weakness").Select(e => e.Value).ToList() ?? new List<string>(),
                Recommendation = (string)feedback?.Element("Recommendation"),
                RewriteLine = (int?)rewrite?.Attribute("line") ?? 0,
                RewriteText = rewrite?.Value,
                Opening = (string)s.Element("Opening"),
                HasTranscript = s.Element("Opening") != null,
            };

            r.Criteria = scores.Elements("Criterion").Select(e => new CriterionScore
            {
                Id = (string)e.Attribute("id"),
                Label = (string)e.Attribute("label"),
                Weight = ParseFloat(e, "weight"),
                Score = ParseFloat(e, "score"),
                LabelScore = ParseFloat(e, "labelScore"),
                EvaluatorScore = e.Attribute("evaluatorScore") != null ? ParseFloat(e, "evaluatorScore") : (float?)null,
                Comment = (string)e.Element("Comment"),
                EvidenceLine = (int?)e.Element("Evidence")?.Attribute("line") ?? 0,
                EvidenceQuote = (string)e.Element("Evidence"),
                EvidenceVerified = (bool?)e.Element("Evidence")?.Attribute("verified") ?? false,
            }).ToList();

            r.Patterns = s.Element("Patterns")?.Elements("Pattern").Select(e => new PatternInfo
            {
                Behaviour = (string)e.Attribute("behaviour"),
                Sessions = (int)e.Attribute("sessions"),
                OutOf = (int)e.Attribute("outOf"),
                Repeated = (bool)e.Attribute("repeated"),
            }).ToList() ?? new List<PatternInfo>();

            r.Turns = s.Element("Turns").Elements("Turn").Select(e => new TurnRecord
            {
                Number = (int)e.Attribute("n"),
                Line = (int)e.Attribute("line"),
                RapportAfter = ParseFloat(e, "rapport"),
                Delta = (int)e.Attribute("delta"),
                Strike = (bool?)e.Attribute("strike") ?? false,
                Cue = (string)e.Attribute("cue") ?? "none",
                Boundary = (string)e.Attribute("boundary"),
                Technique = (bool?)e.Attribute("technique") ?? false,
                Moment = (string)e.Attribute("moment"),
                Flagged = (bool?)e.Attribute("flagged") ?? false,
                AnalysisFailed = (bool?)e.Attribute("analysisFailed") ?? false,
                Player = (string)e.Element("Player"),
                PlayerShown = (string)e.Element("PlayerShown"),
                Npc = (string)e.Element("Npc"),
                NpcShown = (string)e.Element("NpcShown"),
                Voice = e.Element("Voice") is XElement v ? new VoiceReading
                {
                    Heard = (string)v.Attribute("heard"),
                    Tone = (string)v.Attribute("tone") == "none" ? null : (string)v.Attribute("tone"),
                    Change = new VoiceChange
                    {
                        Pitch = ParseFloat(v, "pitch"),
                        Volume = ParseFloat(v, "volume"),
                        Speed = ParseFloat(v, "speed"),
                        Pauses = ParseFloat(v, "pauses"),
                        Melody = ParseFloat(v, "melody"),
                    },
                } : null,
                Tags = e.Elements("Tag").Select(t => (string)t.Attribute("id")).ToList(),
                Triggers = e.Elements("Trigger").Select(t => new TriggerHit
                {
                    Id = (string)t.Attribute("id"),
                    HandledWell = (string)t.Attribute("handled") == "well",
                }).ToList(),
                Flags = e.Elements("Flag").Select(f => f.Value).ToList(),
            }).ToList();

            foreach (XElement tag in s.Element("TagCounts").Elements("Tag"))
                r.TagCounts[(string)tag.Attribute("id")] = (int)tag.Attribute("count");
            return r;
        }

        // Invariant culture everywhere: the XSD expects "3.5", not the Bulgarian "3,5".
        static string Num(float value, string format = "0.#")
        {
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        static float ParseFloat(XElement e, string attribute)
        {
            return float.Parse((string)e.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Date(DateTime value)
        {
            return XmlConvert.ToString(value, XmlDateTimeSerializationMode.Local);
        }
    }
}
