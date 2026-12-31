using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Chat convention: text between *stars* is something a person does or shows, everything
    // else is spoken. "*looks down* I'm fine." = one action, one spoken part.
    //
    // Text-to-speech should read Spoken(text) only.
    public static class ActionText
    {
        public struct Segment
        {
            public bool IsAction;
            public string Text; // without the stars

            public Segment(bool isAction, string text)
            {
                IsAction = isAction;
                Text = text;
            }
        }

        // A star opens an action only at the start of a word and closes it only at the end of
        // one, so "F*ck", "2 * 3" and a forgotten closing star stay ordinary text.
        static readonly Regex Action = new Regex(
            @"(?<![\p{L}\p{N}*])(\*{1,3})(?=[^\s*])((?:(?!\s\*)[^\n])+?)(?<=[^\s*])\1(?![\p{L}\p{N}*])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static List<Segment> Split(string text)
        {
            var segments = new List<Segment>();
            text = text ?? "";
            int from = 0;
            foreach (Match m in Action.Matches(text))
            {
                string inner = m.Groups[2].Value.Trim('[', ']', ' ');
                if (!inner.Any(char.IsLetter))
                    continue;
                if (IsEmphasis(text, m, inner))
                {
                    // "I *really* like it": spoken, only without the stars.
                    AddSpoken(segments, text.Substring(from, m.Index - from) + inner);
                }
                else
                {
                    AddSpoken(segments, text.Substring(from, m.Index - from));
                    segments.Add(new Segment(true, inner));
                }
                from = m.Index + m.Length;
            }
            AddSpoken(segments, text.Substring(from));
            return segments;
        }

        public static bool HasAction(string text)
        {
            return Split(text).Any(s => s.IsAction);
        }

        public static List<string> Actions(string text)
        {
            return Split(text).Where(s => s.IsAction).Select(s => s.Text).ToList();
        }

        // Only what is said out loud; empty when the whole message is an action.
        public static string Spoken(string text)
        {
            IEnumerable<string> parts = Split(text).Where(s => !s.IsAction).Select(s => s.Text.Trim());
            return string.Join(" ", parts.Where(p => p.Length > 0));
        }

        // True when text contains inline single-word stress like "I *really* mean it".
        public static bool HasInlineEmphasis(string text)
        {
            text = text ?? "";
            foreach (Match m in Action.Matches(text))
            {
                string inner = m.Groups[2].Value.Trim('[', ']', ' ');
                if (inner.Any(char.IsLetter) && IsEmphasis(text, m, inner))
                    return true;
            }
            return false;
        }

        // Splits a reply chunk into spoken text plus leading/trailing *stage actions* so TTS can
        // turn gestures like "*sighs*" or "*looks away*" into natural pauses and vocal dynamics
        // instead of discarding them.
        public static SpeechUtterance ExtractSpeech(string text)
        {
            var utterance = new SpeechUtterance
            {
                HasEmphasis = HasInlineEmphasis(text)
            };
            var spokenParts = new List<string>();
            bool seenSpoken = false;

            foreach (Segment seg in Split(text))
            {
                string trimmed = seg.Text.Trim();
                if (trimmed.Length == 0)
                    continue;

                if (seg.IsAction)
                {
                    if (!seenSpoken)
                        utterance.LeadingActions.Add(trimmed);
                    else
                        utterance.TrailingActions.Add(trimmed);
                }
                else
                {
                    seenSpoken = true;
                    spokenParts.Add(trimmed);
                }
            }

            utterance.SpokenText = string.Join(" ", spokenParts);
            return utterance;
        }

        // Characters may gesture once per reply; the model often adds more, so the rest is cut.
        public static string KeepFirstAction(string text)
        {
            List<Segment> segments = Split(text);
            if (segments.Count(s => s.IsAction) < 2)
                return text;

            bool kept = false;
            var parts = new List<string>();
            foreach (Segment s in segments)
            {
                if (!s.IsAction)
                    parts.Add(s.Text.Trim());
                else if (!kept)
                {
                    kept = true;
                    parts.Add("*" + s.Text + "*");
                }
            }
            return string.Join(" ", parts.Where(p => p.Length > 0));
        }

        // "*Maya smiles*", "*you trust me now*": describes the other person instead of the writer.
        public static bool IsAbout(string action, string otherName)
        {
            return new[] { otherName, "you", "your" }.Any(subject =>
                action.StartsWith(subject, StringComparison.OrdinalIgnoreCase)
                && (action.Length == subject.Length || !char.IsLetter(action[subject.Length])));
        }

        // "F*ck", "sh**": a swear word with stars in it.
        public static bool HasCensoredWord(string text)
        {
            return Regex.IsMatch(text ?? "", @"\p{L}\*+\p{L}|\p{L}\*{2,}");
        }

        // Groups the same gesture written slightly differently: "*smiles*", "*warmly smiles at you*".
        public static string Gesture(string action)
        {
            string[] words = Regex.Split(action.ToLowerInvariant(), @"[^\p{L}']+").Where(w => w.Length > 0).ToArray();
            return words.FirstOrDefault(w => !w.EndsWith("ly")) ?? words.FirstOrDefault() ?? "";
        }

        // One starred word in the middle of a sentence is stress, not a gesture - unless it looks
        // like a verb ("nice *smiles* thanks", "добре *кимва* благодаря").
        static bool IsEmphasis(string text, Match m, string inner)
        {
            if (inner.Any(char.IsWhiteSpace) || inner.EndsWith("s") || inner.EndsWith("ing") || Regex.IsMatch(inner, "(м|ва|ша)$"))
                return false;
            string before = text.Substring(0, m.Index).TrimEnd();
            string after = text.Substring(m.Index + m.Length);
            bool midSentence = before.Length > 0 && (char.IsLetterOrDigit(before[before.Length - 1]) || before.EndsWith(","));
            string next = after.TrimStart();
            bool goesOn = next.Length == 0 || char.IsLower(next[0]) || char.IsPunctuation(next[0]);
            return midSentence && goesOn;
        }

        static void AddSpoken(List<Segment> segments, string text)
        {
            if (text.Length == 0)
                return;
            int last = segments.Count - 1;
            // "*nods*. Sure" - the full stop belonged to the action, nobody says it.
            if (last >= 0 && segments[last].IsAction)
                text = Regex.Replace(text, @"^[.,](?=\s|$)", "");
            if (last >= 0 && !segments[last].IsAction)
                segments[last] = new Segment(false, segments[last].Text + text);
            else if (text.Trim().Length > 0)
                segments.Add(new Segment(false, text));
        }
    }
}
