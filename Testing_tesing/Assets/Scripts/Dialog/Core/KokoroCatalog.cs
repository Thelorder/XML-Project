using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Dialog
{
    public sealed class KokoroVoiceSpec
    {
        public int SpeakerId { get; }
        public string Id { get; }
        public string Gender { get; } // "female" | "male"
        public string Accent { get; } // "en-US" | "en-GB"

        public KokoroVoiceSpec(int speakerId, string id, string gender, string accent)
        {
            SpeakerId = speakerId;
            Id = id;
            Gender = gender;
            Accent = accent;
        }
    }

    // Complete English voice catalog for Kokoro-82M v1.0 (kokoro-multi-lang-v1_0 / kokoro-int8-multi-lang-v1_0).
    // Speaker IDs 0..27 match voices.bin in k2-fsa/sherpa-onnx releases.
    public static class KokoroCatalog
    {
        public static readonly IReadOnlyList<KokoroVoiceSpec> EnglishVoices = new[]
        {
            // American Female (0..10)
            new KokoroVoiceSpec(0,  "af_alloy",   "female", "en-US"),
            new KokoroVoiceSpec(1,  "af_aoede",   "female", "en-US"),
            new KokoroVoiceSpec(2,  "af_bella",   "female", "en-US"),
            new KokoroVoiceSpec(3,  "af_heart",   "female", "en-US"),
            new KokoroVoiceSpec(4,  "af_jessica", "female", "en-US"),
            new KokoroVoiceSpec(5,  "af_kore",    "female", "en-US"),
            new KokoroVoiceSpec(6,  "af_nicole",  "female", "en-US"),
            new KokoroVoiceSpec(7,  "af_nova",    "female", "en-US"),
            new KokoroVoiceSpec(8,  "af_river",   "female", "en-US"),
            new KokoroVoiceSpec(9,  "af_sarah",   "female", "en-US"),
            new KokoroVoiceSpec(10, "af_sky",     "female", "en-US"),

            // American Male (11..19)
            new KokoroVoiceSpec(11, "am_adam",    "male",   "en-US"),
            new KokoroVoiceSpec(12, "am_echo",    "male",   "en-US"),
            new KokoroVoiceSpec(13, "am_eric",    "male",   "en-US"),
            new KokoroVoiceSpec(14, "am_fenrir",  "male",   "en-US"),
            new KokoroVoiceSpec(15, "am_liam",    "male",   "en-US"),
            new KokoroVoiceSpec(16, "am_michael", "male",   "en-US"),
            new KokoroVoiceSpec(17, "am_onyx",    "male",   "en-US"),
            new KokoroVoiceSpec(18, "am_puck",    "male",   "en-US"),
            new KokoroVoiceSpec(19, "am_santa",   "male",   "en-US"),

            // British Female (20..23)
            new KokoroVoiceSpec(20, "bf_alice",    "female", "en-GB"),
            new KokoroVoiceSpec(21, "bf_emma",     "female", "en-GB"),
            new KokoroVoiceSpec(22, "bf_isabella", "female", "en-GB"),
            new KokoroVoiceSpec(23, "bf_lily",     "female", "en-GB"),

            // British Male (24..27)
            new KokoroVoiceSpec(24, "bm_daniel",  "male",   "en-GB"),
            new KokoroVoiceSpec(25, "bm_fable",   "male",   "en-GB"),
            new KokoroVoiceSpec(26, "bm_george",  "male",   "en-GB"),
            new KokoroVoiceSpec(27, "bm_lewis",   "male",   "en-GB"),
        };

        // Default fallback priority when a character XML does not specify kokoro="...".
        static readonly string[] DefaultFemaleOrder = { "af_heart", "bf_emma", "af_bella", "af_sky", "bf_lily", "af_sarah" };
        static readonly string[] DefaultMaleOrder = { "am_michael", "am_adam", "bm_george", "am_liam", "am_eric", "bm_daniel" };

        public static KokoroVoiceSpec Find(string voiceId)
        {
            if (string.IsNullOrWhiteSpace(voiceId))
                return null;
            string trimmed = voiceId.Trim();
            return EnglishVoices.FirstOrDefault(v => v.Id.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        public static KokoroVoiceSpec Resolve(CharacterDefinition character, ISet<string> usedVoiceIds)
        {
            VoiceProfile profile = character?.Voice ?? new VoiceProfile();

            // 1. Explicit kokoro="..." attribute from character XML.
            KokoroVoiceSpec explicitSpec = Find(profile.KokoroVoice);
            if (explicitSpec != null)
            {
                usedVoiceIds?.Add(explicitSpec.Id);
                return explicitSpec;
            }

            // 2. Match gender with curated natural defaults, preferring an unassigned voice.
            bool wantMale = string.Equals(profile.Gender, "male", StringComparison.OrdinalIgnoreCase);
            bool wantFemale = string.Equals(profile.Gender, "female", StringComparison.OrdinalIgnoreCase);
            string[] preferredOrder = wantMale ? DefaultMaleOrder : DefaultFemaleOrder;

            foreach (string id in preferredOrder)
            {
                if (usedVoiceIds == null || !usedVoiceIds.Contains(id))
                {
                    KokoroVoiceSpec pick = Find(id);
                    if (pick != null)
                    {
                        usedVoiceIds?.Add(pick.Id);
                        return pick;
                    }
                }
            }

            // 3. Any unused voice of the requested gender, then any English voice.
            IEnumerable<KokoroVoiceSpec> pool = wantMale
                ? EnglishVoices.Where(v => v.Gender == "male")
                : wantFemale
                    ? EnglishVoices.Where(v => v.Gender == "female")
                    : EnglishVoices;

            KokoroVoiceSpec chosen = pool.FirstOrDefault(v => usedVoiceIds == null || !usedVoiceIds.Contains(v.Id))
                ?? pool.FirstOrDefault()
                ?? EnglishVoices[3];
            usedVoiceIds?.Add(chosen.Id);
            return chosen;
        }

        // Returns the path to model.onnx (or model.int8.onnx) if the directory contains a complete Kokoro bundle.
        public static string FindModelOnnx(string modelDir)
        {
            if (string.IsNullOrEmpty(modelDir) || !Directory.Exists(modelDir))
                return null;

            string onnx = Path.Combine(modelDir, "model.onnx");
            if (!File.Exists(onnx))
            {
                onnx = Path.Combine(modelDir, "model.int8.onnx");
                if (!File.Exists(onnx))
                    return null;
            }

            if (!File.Exists(Path.Combine(modelDir, "voices.bin")))
                return null;
            if (!File.Exists(Path.Combine(modelDir, "tokens.txt")))
                return null;
            if (!Directory.Exists(Path.Combine(modelDir, "espeak-ng-data")))
                return null;

            return onnx;
        }

        public static bool IsModelInstalled(string modelDir)
        {
            return FindModelOnnx(modelDir) != null;
        }

        // Picks a single English lexicon file (passing both us and gb causes thousands of duplicate-word warnings).
        public static string BuildLexiconList(string modelDir, bool preferBritish = false)
        {
            string first = Path.Combine(modelDir, preferBritish ? "lexicon-gb-en.txt" : "lexicon-us-en.txt");
            if (File.Exists(first))
                return first;
            string second = Path.Combine(modelDir, preferBritish ? "lexicon-us-en.txt" : "lexicon-gb-en.txt");
            return File.Exists(second) ? second : "";
        }
    }
}
