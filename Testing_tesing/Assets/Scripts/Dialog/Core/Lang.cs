using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dialog
{
    // The language of everything the player reads. The game is written in English and the characters
    // only know English. In Bulgarian, fixed texts come from Languages/bulgarian.xml, where the English
    // text is the key, and what is said in a conversation goes through an ITranslator.
    public static class Lang
    {
        public static bool IsBulgarian { get; private set; }

        static Dictionary<string, string> texts = new Dictionary<string, string>();
        static readonly HashSet<string> reported = new HashSet<string>();

        public static void UseEnglish()
        {
            IsBulgarian = false;
            texts = new Dictionary<string, string>();
        }

        // english -> bulgarian, see XmlDataLoader.LoadTexts.
        public static void UseBulgarian(Dictionary<string, string> bulgarian)
        {
            IsBulgarian = true;
            texts = bulgarian ?? new Dictionary<string, string>();
        }

        // A fixed text: T("Send"). Without a translation it stays English.
        public static string T(string english)
        {
            if (!IsBulgarian || string.IsNullOrEmpty(english))
                return english;
            if (texts.TryGetValue(english, out string bulgarian))
                return bulgarian;
            // What is Bulgarian already, or only numbers and signs, needs no translation.
            if (Regex.IsMatch(english, "[A-Za-z]") && !Regex.IsMatch(english, @"\p{IsCyrillic}") && reported.Add(english))
                DialogLog.Warning("Not in bulgarian.xml: " + english);
            return english;
        }

        // A text with values in it: F($"Turn {turn} of {max}") is "Turn {0} of {1}" in the file.
        // Values that are texts themselves, such as a character's name, are translated too.
        public static string F(FormattableString english)
        {
            object[] values = english.GetArguments();
            if (IsBulgarian)
                values = values.Select(v => v is string s && texts.TryGetValue(s, out string t) ? t : v).ToArray();
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, T(english.Format), values);
        }

        // "{0} of {1}" -> 0, 1. A translation with other values than the original would crash or lose one.
        public static bool SameValues(string english, string bulgarian)
        {
            string Values(string s) => string.Join(",", Regex.Matches(s, @"\{(\d+[^}]*)\}").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().OrderBy(v => v));
            return Values(english) == Values(bulgarian);
        }
    }
}
