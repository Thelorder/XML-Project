using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Dialog
{
    // Many people type Bulgarian with Latin letters: "strahotno, a ti kak si? 4e az sum umoren".
    // Translators read it far better after it is turned back into Cyrillic.
    public static class LatinBulgarian
    {
        static readonly Regex Cyrillic = new Regex(@"\p{IsCyrillic}");
        static readonly Regex Word = new Regex(@"[\p{L}\p{N}']+");

        // Words that are common in one of the languages and mean nothing in the other.
        static readonly HashSet<string> English = new HashSet<string>(
            ("the you your is was were what how why who this that it's its i'm im don't dont can't cant not and or but have has had did " +
             "my with for of in on at about really just like know think feel sorry hello hey hi yes thanks thank please would could").Split(' '));
        static readonly HashSet<string> Bulgarian = new HashSet<string>(
            ("az ti toi tq nie vie da ne se si na za ot li mi e i v s kak kakvo kvo zashto koi koga kude kade tova tazi tozi mnogo malko dobre " +
             "sum sym ima nqma niama iskam moje mersi zdravei zdrasti izvinqvai suzhalqvam ama ili shte 6te 4e che be pak oshte veche").Split(' '));

        // Letters alone cannot tell "sum" from "sam"; these are the ones people really use.
        static readonly Dictionary<string, string> Words = new Dictionary<string, string>
        {
            ["sum"] = "съм", ["sym"] = "съм", ["sam"] = "съм", ["she"] = "ще", ["vuv"] = "във", ["sus"] = "със",
            ["kakuv"] = "какъв", ["purvi"] = "първи", ["purvo"] = "първо", ["purviq"] = "първия", ["sushto"] = "също", ["6te"] = "ще",
            ["vurvi"] = "върви", ["dulgo"] = "дълго", ["zdravei"] = "здравей", ["kude"] = "къде", ["suvsem"] = "съвсем", ["tvoi"] = "твой",
        };

        // Longest first.
        static readonly string[,] Letters =
        {
            { "sht", "щ" }, { "6t", "щ" }, { "zh", "ж" }, { "ch", "ч" }, { "sh", "ш" }, { "ts", "ц" }, { "yu", "ю" }, { "iu", "ю" }, { "ya", "я" }, { "ia", "ия" },
            { "ai", "ай" }, { "ei", "ей" }, { "oi", "ой" }, { "ui", "уй" },
            { "a", "а" }, { "b", "б" }, { "c", "ц" }, { "d", "д" }, { "e", "е" }, { "f", "ф" }, { "g", "г" }, { "h", "х" }, { "i", "и" },
            { "j", "ж" }, { "k", "к" }, { "l", "л" }, { "m", "м" }, { "n", "н" }, { "o", "о" }, { "p", "п" }, { "q", "я" }, { "r", "р" },
            { "s", "с" }, { "t", "т" }, { "u", "у" }, { "v", "в" }, { "w", "в" }, { "x", "х" }, { "y", "й" }, { "z", "з" }, { "4", "ч" }, { "6", "ш" },
        };

        // The player chose Bulgarian, so a line is only English when it clearly is.
        public static bool IsEnglish(string text)
        {
            if (Cyrillic.IsMatch(text))
                return false;
            string[] words = Word.Matches(text.ToLowerInvariant()).Cast<Match>().Select(m => m.Value).ToArray();
            return words.Count(English.Contains) > words.Count(Bulgarian.Contains);
        }

        public static string ToCyrillic(string text)
        {
            // Somebody who writes Cyrillic means a Latin word as it is: "гледах Netflix".
            return Cyrillic.IsMatch(text) ? text : Word.Replace(text, m => Convert(m.Value));
        }

        static bool IsVowel(char c) => "aeiouyq".IndexOf(c) >= 0;

        static string Convert(string word)
        {
            if (word.All(char.IsDigit))
                return word;
            string lower = word.ToLowerInvariant();
            if (!Words.TryGetValue(lower, out string result))
            {
                var sb = new StringBuilder();
                for (int at = 0; at < lower.Length;)
                {
                    // Between consonants y is the vowel: "sym", "kyde".
                    if (lower[at] == 'y' && at > 0 && at + 1 < lower.Length && !IsVowel(lower[at - 1]) && !IsVowel(lower[at + 1]))
                    {
                        sb.Append('ъ');
                        at++;
                        continue;
                    }
                    int found = Enumerable.Range(0, Letters.GetLength(0)).Where(i => string.CompareOrdinal(lower, at, Letters[i, 0], 0, Letters[i, 0].Length) == 0).DefaultIfEmpty(-1).First();
                    sb.Append(found < 0 ? lower[at].ToString() : Letters[found, 1]);
                    at += found < 0 ? 1 : Letters[found, 0].Length;
                }
                result = sb.ToString();
            }
            return char.IsUpper(word[0]) ? char.ToUpperInvariant(result[0]) + result.Substring(1) : result;
        }
    }
}
