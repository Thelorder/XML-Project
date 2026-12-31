using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Collects streamed LLM tokens as they appear in the chat window and yields completed
    // chunks as sentences finish, so TTS (or translation) begins before the full reply completes.
    // When minWords > 0, very short sentences ("Oh.", "Spoons.", "All of it?") are held and
    // merged with the next sentence so neural TTS shapes natural prosody across the whole phrase,
    // while still breaking cleanly at *stage actions*, newlines, or maxChars.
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
        readonly int minWords;
        readonly int maxChars;
        readonly StringBuilder raw = new StringBuilder();
        readonly StringBuilder pending = new StringBuilder();
        int committedIndex;
        bool prefixResolved;
        bool strippedLeadingQuote;

        // keepActions: leave *actions* in the emitted chunk (used by TranslatedChat and action-aware TTS).
        // minWords: 0 = emit every sentence immediately (legacy/translation behavior);
        //           > 0 = merge short spoken fragments with the following sentence until at least minWords words.
        public SpeechTextChunker(string characterName, bool keepActions = false, int minWords = 0, int maxChars = 240)
        {
            this.keepActions = keepActions;
            this.minWords = Math.Max(0, minWords);
            this.maxChars = Math.Max(40, maxChars);
            namePrefix = string.IsNullOrEmpty(characterName) ? "" : characterName + ":";
        }

        public void Reset()
        {
            raw.Clear();
            pending.Clear();
            committedIndex = 0;
            prefixResolved = false;
            strippedLeadingQuote = false;
        }

        // Appends a streamed token and returns any newly ready chunks.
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
                bool newlineBreak = slice.IndexOf('\n') >= 0;
                PushSlice(slice, newlineBreak, chunks);
            }
            return chunks;
        }

        // Flushes any remaining unspoken text (including held short sentences) when the reply finishes.
        public string Finish(string cleanReply)
        {
            List<string> chunks = FinishChunks(cleanReply);
            return chunks.Count == 0 ? "" : string.Join(" ", chunks);
        }

        // Flushes any remaining chunks in order, keeping action-separated pieces distinct for TTS.
        public List<string> FinishChunks(string cleanReply)
        {
            var chunks = new List<string>();
            string text = raw.ToString();
            if (text.Length == 0 && !string.IsNullOrEmpty(cleanReply))
            {
                string fallback = Take(cleanReply);
                if (!string.IsNullOrWhiteSpace(fallback))
                    chunks.Add(fallback);
                return chunks;
            }

            if (!prefixResolved)
                ForceResolveLeadingPrefix(text);

            if (committedIndex < text.Length)
            {
                string remaining = text.Substring(committedIndex);
                if (strippedLeadingQuote && remaining.EndsWith("\""))
                    remaining = remaining.Substring(0, remaining.Length - 1);
                committedIndex = text.Length;
                PushSlice(remaining, newlineBreak: false, chunks);
            }

            FlushPending(chunks);
            return chunks;
        }

        void PushSlice(string slice, bool newlineBreak, List<string> output)
        {
            string chunk = Take(slice);
            if (string.IsNullOrWhiteSpace(chunk))
                return;

            if (minWords <= 0)
            {
                output.Add(chunk);
                return;
            }

            SpeechUtterance incoming = ActionText.ExtractSpeech(chunk);
            bool incomingHasLeadingAction = incoming.LeadingActions.Count > 0;
            bool incomingHasTrailingAction = incoming.TrailingActions.Count > 0;

            if (pending.Length > 0)
            {
                SpeechUtterance held = ActionText.ExtractSpeech(pending.ToString());
                bool heldHasSpoken = !string.IsNullOrWhiteSpace(held.SpokenText);
                bool heldHasTrailingAction = held.TrailingActions.Count > 0;

                // Keep a natural beat break whenever a *stage action* sits between two spoken pieces,
                // or when combining would exceed maxChars.
                if (heldHasSpoken && (incomingHasLeadingAction || heldHasTrailingAction || pending.Length + 1 + chunk.Length > maxChars))
                    FlushPending(output);
            }

            if (pending.Length > 0)
                pending.Append(' ');
            pending.Append(chunk);

            SpeechUtterance combined = ActionText.ExtractSpeech(pending.ToString());
            int words = CountWords(combined.SpokenText);
            bool hasSpoken = words > 0;

            // Emit once we have enough words for smooth prosody, or on an explicit newline/trailing action
            // (as long as we actually have spoken words; standalone leading *actions* stay attached to
            // the spoken sentence that follows).
            if (hasSpoken && (words >= minWords || pending.Length >= maxChars || newlineBreak || incomingHasTrailingAction))
                FlushPending(output);
        }

        void FlushPending(List<string> output)
        {
            if (pending.Length == 0)
                return;
            string ready = pending.ToString().Trim();
            pending.Clear();
            if (ready.Length > 0)
                output.Add(ready);
        }

        static int CountWords(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return 0;
            int count = 0;
            bool inWord = false;
            for (int i = 0; i < text.Length; i++)
            {
                bool isWordChar = char.IsLetterOrDigit(text[i]) || text[i] == '\'';
                if (isWordChar && !inWord)
                {
                    count++;
                    inWord = true;
                }
                else if (!isWordChar)
                {
                    inWord = false;
                }
            }
            return count;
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
