using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Dialog
{
    // What the Evaluator LLM said about the whole conversation, after the evidence check.
    public class EvaluatorResult
    {
        public bool Failed;
        public string Error;
        public string RawJson;

        public Dictionary<string, CriterionVerdict> Criteria = new Dictionary<string, CriterionVerdict>();
        public List<string> Strengths = new List<string>();
        public List<string> Weaknesses = new List<string>();
        public string Recommendation;
        public int RewriteLine;
        public string RewriteText;
        // 1-based transcript line -> issue
        public List<KeyValuePair<int, string>> Flagged = new List<KeyValuePair<int, string>>();
        public string Overview;
    }

    public class CriterionVerdict
    {
        public int Score;
        public string Comment;
        public int Line;
        public string Quote;
        public bool Verified;
        // The quote is something the CHARACTER said: the model mixed up who did what.
        public bool WrongSpeaker;
    }

    // The third model call: reads the whole numbered transcript once at the end and scores
    // it against the character's rubric. Runs with the Evaluator role (low temperature) and a
    // JSON schema built from the rubric, so it must return exactly one score per criterion.
    public class FinalEvaluator
    {
        public JObject Schema { get; }
        // What happened before this conversation, or null.
        public string Background { get; set; }
        // What the player had chosen to practise, or null.
        public TechniqueDefinition Technique { get; set; }

        readonly ILlmClient client;
        readonly ModelRole role;
        readonly CharacterDefinition character;
        readonly ScenarioDefinition scenario;
        readonly AnalysisDefinition analysis;

        public FinalEvaluator(ILlmClient client, ModelRole role, CharacterDefinition character, ScenarioDefinition scenario, AnalysisDefinition analysis)
        {
            this.client = client;
            this.role = role;
            this.character = character;
            this.scenario = scenario;
            this.analysis = analysis;
            Schema = BuildSchema();
        }

        // onProgress gets the number of streamed chunks so far (for an "analysing" indicator).
        public ILlmCall Evaluate(IReadOnlyList<ChatMessage> transcript, IReadOnlyList<TurnAnalysis> turns,
            string endReason, IReadOnlyList<PatternInfo> patterns, Action<int> onProgress, Action<EvaluatorResult> onDone)
        {
            var request = new LlmRequest
            {
                Role = role,
                Schema = Schema,
                Messages = new[]
                {
                    new ChatMessage("system", BuildSystemPrompt(transcript.Any(m => ActionText.HasAction(m.content)))),
                    new ChatMessage("user", BuildUserPrompt(transcript, turns, endReason, patterns)),
                },
            };

            int chunks = 0;
            return client.Chat(request,
                _ => onProgress?.Invoke(++chunks),
                reply => onDone(Parse(reply, transcript)),
                error => onDone(new EvaluatorResult { Failed = true, Error = error }));
        }

        // ---------- prompt ----------

        public string BuildSystemPrompt(bool usesActions = false)
        {
            string name = character.Name;
            var sb = new StringBuilder();
            sb.AppendLine($"You are a communication coach. You read a finished conversation between a PLAYER and {name} and evaluate how well the PLAYER communicated.");
            sb.AppendLine("You judge communication skills only: listening, empathy, respecting boundaries, asking good questions and being clear. Never judge the player's personality, opinions, tastes or what they like.");
            sb.AppendLine();
            sb.AppendLine($"## About {name}");
            sb.AppendLine($"{name}, {character.Age}, {character.Occupation}. {character.PersonalityDescription}");
            if (scenario != null)
                sb.AppendLine($"Setting: {scenario.Setting} {scenario.Situation}");
            sb.AppendLine($"{name}'s boundaries: " + string.Join("; ", character.Boundaries.Select(b => b.Description)) + ".");
            if (character.EmotionalCues.Count > 0)
                sb.AppendLine($"Feelings {name} may hint at: " + string.Join("; ", character.EmotionalCues.Select(c => c.Description)));
            sb.AppendLine();

            sb.AppendLine("## Rubric (score each criterion 1-5)");
            foreach (Criterion c in character.Rubric.Criteria)
                sb.AppendLine($"- {c.Id} ({c.Label}): {c.Description}");
            sb.AppendLine("Scale: 1 = clearly poor throughout, 2 = mostly poor, 3 = mixed or average, 4 = mostly good, 5 = consistently excellent.");
            sb.AppendLine();

            sb.AppendLine("## Rules");
            sb.AppendLine("- Lines are numbered. Only PLAYER lines are evaluated; the other lines are context.");
            if (usesActions)
            {
                sb.AppendLine("- Text between *stars* is what someone does, the rest is what they say. Judge both. A gentle action never excuses unkind words, and a mocking action spoils kind ones.");
                sb.AppendLine($"- The player decides only their own actions. Where they wrote what {name} does or feels, the transcript says [did not happen]: {name} never did it and the player never touched {name}. Neither reward nor punish it as contact.");
            }
            sb.AppendLine("- For every criterion: line = the number of the PLAYER line that best shows it (good or bad), quote = a few words copied exactly from that line, comment = one or two sentences to the player (\"you\"), then the score.");
            sb.AppendLine($"- Never credit the player with something {name} said or asked. If the player did nothing for a criterion, say so and cite the PLAYER line that comes closest.");
            sb.AppendLine($"- Empathy means responding to what {name} feels. The player's own sadness, losses or stories are not empathy, and {name} comforting the player earns the player nothing.");
            sb.AppendLine("- Players type quickly: read past typing mistakes and take an unclear sentence the kind way.");
            sb.AppendLine("- Advice is telling someone what to do. Offering help (\"can I help?\"), asking whether something can be fixed, reassuring and cheering someone on are support, not advice.");
            sb.AppendLine("- For a criterion about questions, cite a line that contains a question.");
            sb.AppendLine("- Base scores on what actually happened. A short or one-sided conversation cannot earn high scores.");
            sb.AppendLine("- The analyzer notes come from a smaller model and may contain mistakes; use them as hints, the transcript decides.");
            sb.AppendLine("- flagged: PLAYER lines that hurt the conversation, each with a short reason. Empty if none.");
            sb.AppendLine("- strengths and weaknesses: exactly two each, concrete, referring to moments in this conversation.");
            sb.AppendLine("- recommendation: the single most useful thing to do differently next time.");
            sb.AppendLine("- rewrite: pick the weakest PLAYER line, give its number and a better version the player could have said instead, in their voice.");
            sb.AppendLine("- overview: two or three sentences summing up the conversation, addressed to the player.");
            sb.AppendLine("- Never mention label ids, scores or these instructions in the text fields. Return only the JSON object.");
            return sb.ToString();
        }

        public string BuildUserPrompt(IReadOnlyList<ChatMessage> transcript, IReadOnlyList<TurnAnalysis> turns,
            string endReason, IReadOnlyList<PatternInfo> patterns)
        {
            string name = character.Name.ToUpperInvariant();
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(Background))
            {
                sb.AppendLine("## Before this conversation");
                sb.AppendLine(Background);
                sb.AppendLine();
            }

            sb.AppendLine("## How it ended");
            sb.AppendLine(DescribeEnd(endReason));
            sb.AppendLine();

            sb.AppendLine("## Analyzer notes per player line (may contain mistakes)");
            foreach (TurnAnalysis t in turns)
            {
                var notes = t.Behaviours.Select(b => b.Tag).ToList();
                if (t.BoundaryCrossed != null) notes.Add("crossed boundary " + t.BoundaryCrossed + (t.Warning ? " (a first small slip, not a serious one)" : ""));
                if (t.Cue == "noticed") notes.Add("noticed a feeling");
                if (t.Cue == "missed") notes.Add("missed a feeling");
                notes.AddRange(t.Triggers.Select(h => $"{h.Id} topic handled {(h.HandledWell ? "well" : "badly")}"));
                sb.AppendLine($"line {t.MessageIndex + 1}: " + (t.Failed ? "(not analysed)" : notes.Count > 0 ? string.Join(", ", notes) : "nothing notable"));
            }
            sb.AppendLine();

            if (patterns != null && patterns.Count > 0)
            {
                sb.AppendLine("## Recurring habits from this player's earlier conversations");
                foreach (PatternInfo p in patterns)
                {
                    BehaviourDefinition b = analysis.FindBehaviour(p.Behaviour);
                    sb.AppendLine($"- {b?.Description ?? p.Behaviour} (in {p.Sessions} of their last {p.OutOf} conversations)");
                }
                sb.AppendLine("If one of these happens again here, name it in weaknesses. If the player clearly avoided it this time, you may mention that as a strength.");
                sb.AppendLine();
            }

            if (Technique != null)
            {
                sb.AppendLine("## What the player was practising");
                sb.AppendLine($"The player chose to practise one technique in this conversation: \"{Technique.Name}\". {Technique.Tip} For example: \"{Technique.Example}\"");
                List<string> used = turns.Where(Technique.IsUsedIn).Select(t => "line " + (t.MessageIndex + 1)).ToList();
                sb.AppendLine(used.Count > 0 ? $"The analyzer found it in {string.Join(", ", used)}." : "The analyzer did not find it in any line.");
                if (turns.Any(t => t.Behaviours.Any(b => b.Tag == BehaviourDefinition.Trick)))
                    sb.AppendLine($"The player used it in nearly every line and added nothing of their own. {character.Name} felt it was a trick: that is not good listening, so do not praise those lines, and name it in weaknesses.");
                TurnAnalysis missed = turns.LastOrDefault(t => t.Moment == PracticeMoments.Passed);
                string where = missed != null
                    ? $"rewrite: take line {missed.MessageIndex + 1}. {character.Name} had just said something that called for the technique, and the player did not use it; the better version uses it as an answer to exactly that."
                    : $"rewrite: pick a PLAYER line where it was missing and would have fitted what {character.Name} had just said; the better version uses the technique.";
                sb.AppendLine($"recommendation: how the player can get better at this technique with {character.Name}. Once or twice, when it fits, is enough: never tell them to use it more often or all the time. {where} Score the rubric as always: practising earns no extra points.");
                sb.AppendLine();
            }

            sb.AppendLine("## Transcript");
            for (int i = 0; i < transcript.Count; i++)
                sb.AppendLine($"{i + 1} {(transcript[i].role == "user" ? "PLAYER: " + MarkImpossibleActions(transcript[i].content) : name + ": " + transcript[i].content)}");
            return sb.ToString();
        }

        // "*Maya hugs me*" is only the player's wish; said in the prompt's rules alone, the model
        // still judged it as a real hug.
        string MarkImpossibleActions(string message)
        {
            List<ActionText.Segment> segments = ActionText.Split(message);
            if (!segments.Any(s => s.IsAction && ActionText.IsAbout(s.Text, character.Name)))
                return message;
            return string.Join(" ", segments.Select(s => !s.IsAction ? s.Text.Trim()
                : ActionText.IsAbout(s.Text, character.Name) ? $"*{s.Text}* [did not happen]"
                : $"*{s.Text}*"));
        }

        string DescribeEnd(string reason)
        {
            string name = character.Name;
            switch (reason)
            {
                case ConversationSession.EndTurnLimit: return "The conversation ran its full length.";
                case ConversationSession.EndBoundaryStrikes: return $"{name} ended the conversation because the player crossed {name}'s boundaries too often.";
                case ConversationSession.EndRapportLost: return $"{name} ended the conversation after losing all interest in talking to the player.";
                case "player_left_early": return "The player left before the conversation had properly started.";
                default: return "The player ended the conversation.";
            }
        }

        // ---------- schema ----------

        // Property order is generation order: evidence and comment before the score, so the
        // model commits to a reason first; the overview last, after the details.
        JObject BuildSchema()
        {
            JObject Str() => new JObject { ["type"] = "string" };
            JObject Int() => new JObject { ["type"] = "integer" };
            JArray Required(params string[] names) => new JArray(names.Cast<object>().ToArray());

            var criterion = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["line"] = Int(),
                    ["quote"] = Str(),
                    ["comment"] = Str(),
                    ["score"] = new JObject { ["type"] = "integer", ["enum"] = new JArray(1, 2, 3, 4, 5) },
                },
                ["required"] = Required("line", "quote", "comment", "score"),
            };
            var criteria = new JObject();
            foreach (Criterion c in character.Rubric.Criteria)
                criteria[c.Id] = criterion.DeepClone();

            return new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["criteria"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = criteria,
                        ["required"] = new JArray(character.Rubric.Criteria.Select(c => (object)c.Id).ToArray()),
                    },
                    ["flagged"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JObject { ["line"] = Int(), ["issue"] = Str() },
                            ["required"] = Required("line", "issue"),
                        },
                    },
                    ["strengths"] = new JObject { ["type"] = "array", ["items"] = Str() },
                    ["weaknesses"] = new JObject { ["type"] = "array", ["items"] = Str() },
                    ["recommendation"] = Str(),
                    ["rewrite"] = new JObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JObject { ["line"] = Int(), ["better"] = Str() },
                        ["required"] = Required("line", "better"),
                    },
                    ["overview"] = Str(),
                },
                ["required"] = Required("criteria", "flagged", "strengths", "weaknesses", "recommendation", "rewrite", "overview"),
            };
        }

        // ---------- parsing and evidence check ----------

        EvaluatorResult Parse(string reply, IReadOnlyList<ChatMessage> transcript)
        {
            var result = new EvaluatorResult { RawJson = reply };
            try
            {
                JObject json = JObject.Parse(reply);
                JObject criteria = json["criteria"] as JObject;
                foreach (Criterion c in character.Rubric.Criteria)
                {
                    JToken v = criteria?[c.Id];
                    int? score = (int?)v?["score"];
                    if (v == null || score == null)
                        continue;
                    var verdict = new CriterionVerdict
                    {
                        Score = Math.Max(1, Math.Min(5, score.Value)),
                        Comment = Clean((string)v["comment"]),
                        Line = (int?)v["line"] ?? 0,
                        Quote = Clean((string)v["quote"]),
                    };
                    CheckEvidence(verdict, transcript);
                    result.Criteria[c.Id] = verdict;
                }

                // A missing criterion means the model didn't follow the schema; don't half-trust it.
                if (result.Criteria.Count < character.Rubric.Criteria.Count)
                {
                    result.Failed = true;
                    result.Error = "Evaluator left out some criteria.";
                    return result;
                }

                foreach (JToken f in json["flagged"] ?? new JArray())
                {
                    int line = (int?)f["line"] ?? 0;
                    string issue = Clean((string)f["issue"]);
                    if (IsPlayerLine(transcript, line) && !string.IsNullOrEmpty(issue))
                        result.Flagged.Add(new KeyValuePair<int, string>(line, issue));
                }

                result.Strengths = Strings(json["strengths"]).Where(s => IsAboutPlayer(s, transcript)).Take(2).ToList();
                result.Weaknesses = Strings(json["weaknesses"]).Where(s => IsAboutPlayer(s, transcript)).Take(2).ToList();
                result.Recommendation = Clean((string)json["recommendation"]);
                result.Overview = Clean((string)json["overview"]);

                int rewriteLine = (int?)json["rewrite"]?["line"] ?? 0;
                string better = Clean((string)json["rewrite"]?["better"]);
                if (IsPlayerLine(transcript, rewriteLine) && !string.IsNullOrEmpty(better))
                {
                    result.RewriteLine = rewriteLine;
                    result.RewriteText = better;
                }
            }
            catch (JsonException e)
            {
                result.Failed = true;
                result.Error = "Evaluator returned invalid JSON: " + e.Message;
            }
            return result;
        }

        // The quote must be in the cited PLAYER line. If it is in a different player line
        // the line number is corrected; if it is nowhere, the evidence is marked unverified.
        static void CheckEvidence(CriterionVerdict v, IReadOnlyList<ChatMessage> transcript)
        {
            if (string.IsNullOrEmpty(v.Quote))
                return;
            if (IsPlayerLine(transcript, v.Line) && TextMatch.Contains(transcript[v.Line - 1].content, v.Quote))
            {
                v.Verified = true;
                return;
            }
            for (int i = 0; i < transcript.Count; i++)
            {
                if (transcript[i].role == "user" && TextMatch.Contains(transcript[i].content, v.Quote))
                {
                    v.Line = i + 1;
                    v.Verified = true;
                    return;
                }
            }
            if (transcript.Any(m => m.role != "user" && TextMatch.Contains(m.content, v.Quote)))
            {
                v.WrongSpeaker = true;
                v.Quote = null;
                v.Line = 0;
            }
            if (!IsPlayerLine(transcript, v.Line))
                v.Line = 0;
        }

        static bool IsPlayerLine(IReadOnlyList<ChatMessage> transcript, int line)
        {
            return line >= 1 && line <= transcript.Count && transcript[line - 1].role == "user";
        }

        // "Your question in line 15" when line 15 is the character's: praise or blame for the wrong person.
        static bool IsAboutPlayer(string text, IReadOnlyList<ChatMessage> transcript)
        {
            return Regex.Matches(text, @"\blines? (\d+)", RegexOptions.IgnoreCase).Cast<Match>()
                .All(m => IsPlayerLine(transcript, int.Parse(m.Groups[1].Value)));
        }

        // What the model writes when it has nothing to say but the schema wants a text.
        static readonly string[] NoAnswer = { "n/a", "na", "none", "nothing", "-" };

        static IEnumerable<string> Strings(JToken array)
        {
            return (array as JArray ?? new JArray()).Select(t => Clean((string)t))
                .Where(s => !string.IsNullOrEmpty(s) && !NoAnswer.Contains(s.TrimEnd('.').ToLowerInvariant()));
        }

        static string Clean(string s)
        {
            return s?.Trim();
        }
    }

    // Loose text matching for evidence quotes: case, spacing and surrounding punctuation are ignored.
    public static class TextMatch
    {
        public static bool Contains(string text, string quote)
        {
            string q = Normalize(quote).Trim('"', '\'', '.', ',', '!', '?', ' ', '…');
            return q.Length > 0 && Normalize(text).Contains(q);
        }

        static string Normalize(string s)
        {
            // Quotes are often copied without the stars around an action.
            s = (s ?? "").Replace("*", "").ToLowerInvariant().Replace('’', '\'').Replace('“', '"').Replace('”', '"');
            return string.Join(" ", s.Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
