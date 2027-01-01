using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Dialog
{
    // Builds a runtime 54-slot copy of Kokoro-82M's voices.bin with blended speaker style vectors
    // placed into unused non-English slots (28..53).
    //
    // sherpa-onnx validates that kokoro-multi-lang-v1_0's voices.bin has EXACTLY 54 speakers
    // (54 * 510 * 256 * 4 = 28,200,960 bytes). Overwriting unused slots in a temporary cache copy
    // lets characters shift vocal timbre smoothly per <Tone> without modifying the original download.
    public sealed class KokoroVoiceBlender
    {
        const int TotalSlots = 54;
        const int FloatsPerSlot = 510 * 256;
        const int BytesPerSlot = FloatsPerSlot * 4;
        const long ExpectedBytes = (long)TotalSlots * BytesPerSlot;
        const int FirstBlendSlot = 28; // Slots 0..27 are English voices; 28..53 are unused non-English voices.

        public string VoicesBinPath { get; }
        public int BlendCount => slotMap.Count;

        readonly Dictionary<string, int> slotMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        KokoroVoiceBlender(string voicesPath)
        {
            VoicesBinPath = voicesPath;
        }

        // Returns a blender pointing at the generated cache copy, or at the original voices.bin if no blends exist or blending fails.
        public static KokoroVoiceBlender Build(string originalVoicesPath, string outputVoicesPath, IEnumerable<CharacterDefinition> characters)
        {
            var blender = new KokoroVoiceBlender(originalVoicesPath);
            if (string.IsNullOrEmpty(originalVoicesPath) || !File.Exists(originalVoicesPath) || string.IsNullOrEmpty(outputVoicesPath) || characters == null)
                return blender;

            try
            {
                var info = new FileInfo(originalVoicesPath);
                if (info.Length != ExpectedBytes)
                {
                    Debug.Log($"[Dialog] Kokoro voices.bin has unexpected size ({info.Length} bytes); skipping tone blending.");
                    return blender;
                }

                // Collect unique (primary, secondary, weight) triples declared across character <Tone> elements.
                var requested = new List<(string Key, int PrimarySid, int BlendSid, float Weight)>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (CharacterDefinition ch in characters)
                {
                    if (ch?.Voice?.Tones == null || ch.Voice.Tones.Count == 0)
                        continue;

                    KokoroVoiceSpec primarySpec = KokoroCatalog.Resolve(ch, null);
                    if (primarySpec == null)
                        continue;

                    foreach (SpeechTone tone in ch.Voice.Tones)
                    {
                        if (string.IsNullOrEmpty(tone.BlendVoice) || tone.BlendWeight <= 0.001f)
                            continue;
                        if (string.Equals(tone.BlendVoice, primarySpec.Id, StringComparison.OrdinalIgnoreCase))
                            continue;

                        KokoroVoiceSpec secondarySpec = KokoroCatalog.Find(tone.BlendVoice);
                        if (secondarySpec == null || primarySpec.SpeakerId >= FirstBlendSlot || secondarySpec.SpeakerId >= FirstBlendSlot)
                            continue;

                        string key = MakeKey(primarySpec.Id, secondarySpec.Id, tone.BlendWeight);
                        if (!seen.Add(key))
                            continue;

                        if (FirstBlendSlot + requested.Count >= TotalSlots)
                        {
                            Debug.LogWarning($"[Dialog] Kokoro blend pool full ({TotalSlots - FirstBlendSlot} slots); skipping {key}.");
                            continue;
                        }

                        requested.Add((key, primarySpec.SpeakerId, secondarySpec.SpeakerId, Mathf.Clamp(tone.BlendWeight, 0f, 0.55f)));
                    }
                }

                if (requested.Count == 0)
                    return blender;

                byte[] data = File.ReadAllBytes(originalVoicesPath);
                float[] vPrimary = new float[FloatsPerSlot];
                float[] vSecondary = new float[FloatsPerSlot];
                float[] vBlended = new float[FloatsPerSlot];

                for (int i = 0; i < requested.Count; i++)
                {
                    var item = requested[i];
                    int targetSlot = FirstBlendSlot + i;

                    Buffer.BlockCopy(data, item.PrimarySid * BytesPerSlot, vPrimary, 0, BytesPerSlot);
                    Buffer.BlockCopy(data, item.BlendSid * BytesPerSlot, vSecondary, 0, BytesPerSlot);

                    float w = item.Weight;
                    float inv = 1f - w;
                    for (int f = 0; f < FloatsPerSlot; f++)
                        vBlended[f] = inv * vPrimary[f] + w * vSecondary[f];

                    Buffer.BlockCopy(vBlended, 0, data, targetSlot * BytesPerSlot, BytesPerSlot);
                    blender.slotMap[item.Key] = targetSlot;
                }

                string outDir = Path.GetDirectoryName(outputVoicesPath);
                if (!string.IsNullOrEmpty(outDir))
                    Directory.CreateDirectory(outDir);
                File.WriteAllBytes(outputVoicesPath, data);

                Debug.Log($"[Dialog] Built {requested.Count} blended Kokoro voice profile(s) in {Path.GetFileName(outputVoicesPath)}.");
                return new KokoroVoiceBlender(outputVoicesPath, blender.slotMap);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[Dialog] Failed to build blended Kokoro voices.bin; using base voices: " + ex.Message);
                return new KokoroVoiceBlender(originalVoicesPath);
            }
        }

        KokoroVoiceBlender(string voicesPath, Dictionary<string, int> map)
        {
            VoicesBinPath = voicesPath;
            slotMap = map;
        }

        public bool TryResolveSpeakerId(string primaryVoice, string blendVoice, float blendWeight, out int speakerId)
        {
            speakerId = -1;
            if (string.IsNullOrEmpty(primaryVoice) || string.IsNullOrEmpty(blendVoice) || blendWeight <= 0.001f)
                return false;
            return slotMap.TryGetValue(MakeKey(primaryVoice, blendVoice, blendWeight), out speakerId);
        }

        static string MakeKey(string primaryVoice, string blendVoice, float weight)
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}+{1}:{2:0.00}",
                primaryVoice.Trim().ToLowerInvariant(),
                blendVoice.Trim().ToLowerInvariant(),
                Mathf.Clamp(weight, 0f, 0.55f));
        }
    }
}
