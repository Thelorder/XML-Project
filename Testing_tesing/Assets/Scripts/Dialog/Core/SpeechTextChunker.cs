using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Collects streamed LLM tokens as they appear in the chat window and yields complete
    // spoken sentences (with *actions* stripped via ActionText.Spoken) as soon as each
    // sentence finishes, so TTS begins speaking before the full reply completes.
    public class SpeechTextChunker
    {
        static readonly Regex OpenActionStar = new Regex(
            @"(?<![\p{L}\p{N}*])\*(?=[^\s*])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        static readonly string[] Abbreviations =
        {
            "mr.", "mrs.", "ms.", "dr.", "prof.", "sr.", "jr.", "st.", "e.g.", "i.e.", "vs.", "etc."
        };

        readonly string namePrefix;
        readonly bool keepActions;
        readonly StringBuilder raw = new StringBuilder();
        int committedIndex;
        bool prefixResolved;
        bool strippedLeadingQuote;

        // keepActions: leave the *actions* in, for text that is shown instead of spoken.
        public SpeechTextChunker(string characterName, bool keepActions = false)
        {
            this.keepActions = keepActions;
            namePrefix = string.IsNullOrEmpty(characterName) ? "" : characterName + ":";
        }

        public void Reset()
        {
            raw.Clear();
            committedIndex = 0;
            prefixResolved = false;
            strippedLeadingQuote = false;
        }

        // Appends a streamed token and returns any newly completed spoken sentences.
        public List<string> Append(string token)
        {
            var chunks = new List<string>();
            if (string.IsNullOrEmpty(token))
                return chunks;

            raw.Append(token);
            string text = raw.ToString();

            if (!ResolveLeadingPrefix(text))
                return chunks;

            while (TryFindNextBoundary(text, committedIndex, out int endExclusive))
            {
                string slice = text.Substring(committedIndex, endExclusive - committedIndex);
                committedIndex = endExclusive;
                string spoken = Take(slice);
                if (!string.IsNullOrWhiteSpace(spoken))
                    chunks.Add(spoken);
            }
            return chunks;
        }

        // Flushes any remaining unspoken text when the reply finishes.
        public string Finish(string cleanReply)
        {
            string text = raw.ToString();
            if (text.Length == 0 && !string.IsNullOrEmpty(cleanReply))
                return Take(cleanReply);

            if (!prefixResolved)
                ForceResolveLeadingPrefix(text);

            if (committedIndex >= text.Length)
                return "";

            string remaining = text.Substring(committedIndex);
            if (strippedLeadingQuote && remaining.EndsWith("\""))
                remaining = remaining.Substring(0, remaining.Length - 1);

            committedIndex = text.Length;
            return Take(remaining);
        }

        string Take(string text) => keepActions ? text.Trim() : ActionText.Spoken(text);

        bool ResolveLeadingPrefix(string text)
        {
            if (prefixResolved)
                return true;

            int i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
            if (i >= text.Length)
                return false;

            if (namePrefix.Length > 0)
            {
                string tail = text.Substring(i);
                if (tail.Length < namePrefix.Length)
                {
                    if (namePrefix.StartsWith(tail, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                else if (tail.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    i += namePrefix.Length;
                    while (i < text.Length && char.IsWhiteSpace(text[i]))
                        i++;
                }
            }

            if (i < text.Length && text[i] == '"')
            {
                strippedLeadingQuote = true;
                i++;
            }

            committedIndex = i;
            prefixResolved = true;
            return true;
        }

        void ForceResolveLeadingPrefix(string text)
        {
            int i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
            if (namePrefix.Length > 0 && i + namePrefix.Length <= text.Length &&
                text.Substring(i, namePrefix.Length).Equals(namePrefix, StringComparison.OrdinalIgnoreCase))
            {
                i += namePrefix.Length;
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                    i++;
            }
            if (i < text.Length && text[i] == '"')
            {
                strippedLeadingQuote = true;
                i++;
            }
            committedIndex = i;
            prefixResolved = true;
        }

        static bool TryFindNextBoundary(string text, int startIndex, out int endExclusive)
        {
            endExclusive = -1;
            for (int i = startIndex; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '\n')
                {
                    if (IsSafeSplit(text, startIndex, i + 1))
                    {
                        endExclusive = i + 1;
                        return true;
                    }
                    continue;
                }

                if (ch != '.' && ch != '!' && ch != '?')
                    continue;

                // Wait for the end of "..." or "?!", plus trailing whitespace so we know the sentence ended.
                int next = i + 1;
                if (next < text.Length && (text[next] == '.' || text[next] == '!' || text[next] == '?'))
                    continue;

                // Closing quote or paren immediately after punctuation ("Wait." -> split after quote + space).
                int afterPunct = next;
                if (afterPunct < text.Length && (text[afterPunct] == '"' || text[afterPunct] == '\'' || text[afterPunct] == ')'))
                    afterPunct++;

                if (afterPunct >= text.Length || !char.IsWhiteSpace(text[afterPunct]))
                    continue;

                if (ch == '.' && IsAbbreviationOrNumber(text, i))
                    continue;

                if (IsSafeSplit(text, startIndex, afterPunct))
                {
                    endExclusive = afterPunct;
                    return true;
                }
            }
            return false;
        }

        static bool IsAbbreviationOrNumber(string text, int dotIndex)
        {
            if (dotIndex > 0 && dotIndex + 1 < text.Length && char.IsDigit(text[dotIndex - 1]) && char.IsDigit(text[dotIndex + 1]))
                return true;

            int start = Math.Max(0, dotIndex - 6);
            string tail = text.Substring(start, dotIndex - start + 1).ToLowerInvariant();
            foreach (string abbr in Abbreviations)
            {
                if (tail.EndsWith(abbr, StringComparison.Ordinal) &&
                    (tail.Length == abbr.Length || !char.IsLetter(tail[tail.Length - abbr.Length - 1])))
                    return true;
            }
            return false;
        }

        // Do not split inside an unclosed *action* (e.g. "*laughs softly. Looks up.*").
        static bool IsSafeSplit(string text, int startIndex, int endExclusive)
        {
            string slice = text.Substring(startIndex, endExclusive - startIndex);
            foreach (ActionText.Segment segment in ActionText.Split(slice))
            {
                if (!segment.IsAction && OpenActionStar.IsMatch(segment.Text))
                    return false;
            }
            return true;
        }
    }
}
