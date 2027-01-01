using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Dialog
{
    // Spoken text extracted from a raw dialogue chunk, keeping leading/trailing *stage actions*
    // and inline emphasis flags so VoiceProsody can shape pauses, speed, pitch, EQ, and volume.
    public sealed class SpeechUtterance
    {
        public string SpokenText = "";
        public List<string> LeadingActions = new List<string>();
        public List<string> TrailingActions = new List<string>();
        public bool HasEmphasis;
    }

    // Live emotional/personality snapshot passed to VoiceProsody for each spoken chunk.
    public struct VoiceContext
    {
        public CharacterDefinition Character;
        public string ActiveToneId; // Hidden [tone_id] picked by the Actor LLM (from <Voice><Tone>)
        public Ocean Ocean;
        public CommunicationStyle Style;
        public string RapportBand;  // "cold" | "neutral" | "warm"
        public float RapportValue;  // 0..100
        public bool Hurt;
        public bool Touched;
        public int Strikes;
        public string Recognised;   // e.g. "hurts", "apology", "comfort", "praise"

        public static VoiceContext FromSession(ConversationSession session)
        {
            if (session == null)
                return new VoiceContext { RapportBand = RapportModel.Neutral, RapportValue = 50f };

            return new VoiceContext
            {
                Character = session.Character,
                ActiveToneId = session.ActiveTone,
                Ocean = session.Character != null ? session.Character.Ocean : default(Ocean),
                Style = session.Character?.Style,
                RapportBand = session.Rapport?.Band ?? RapportModel.Neutral,
                RapportValue = session.Rapport?.Value ?? 50f,
                Hurt = session.Rapport?.Hurt ?? false,
                Touched = session.Rapport?.Touched ?? false,
                Strikes = session.Rapport?.Strikes ?? 0,
                Recognised = session.Recognised
            };
        }
    }

    // Final per-utterance delivery parameters for Kokoro-82M (or SAPI fallback).
    public struct SpeechDelivery
    {
        public string SpokenText;
        public string ToneId;
        public float Speed;
        public float PitchSemitones;
        public float WarmthDb;
        public float PresenceDb;
        public float VolumeScale;
        public float PauseBeforeSeconds;
        public float PauseAfterSeconds;
        public string BlendVoice;
        public float BlendWeight;
        public string Posture;
        public string Summary;
    }

    // Derives expressive vocal delivery (speed, pitch, warmth/presence EQ, neural voice blend,
    // volume, silence beats, and 3D posture) from:
    //   1. Character-specific <Tone> chosen by the Actor LLM (with automatic mood/action fallback)
    //   2. Character XML personality (<OCEAN> + <CommunicationStyle>)
    //   3. Live conversation state (session.Rapport band/hurt/touched/strikes + immediate recognition)
    //   4. *stage actions* ("*sighs*", "*looks away*", "*chuckles*", "*scoffs*", "*softly*")
    //   5. Punctuation and inline *emphasis*
    //
    // Engine-free pure C# so it compiles identically in Unity and Tools/DialogHarness.
    public static class VoiceProsody
    {
        static readonly string[] QuietCues =
        {
            "whisper", "softly", "quietly", "mutter", "under her breath", "under his breath",
            "lowers voice", "barely audible", "hushed", "murmur"
        };

        static readonly string[] SighHeavyCues =
        {
            "sigh", "exhale", "rubs eyes", "rubs his eyes", "rubs her eyes", "slump",
            "tired", "weary", "shakes head", "shakes her head", "shakes his head", "closes eyes", "heavy"
        };

        static readonly string[] HesitationCues =
        {
            "pause", "hesitat", "looks down", "looks away", "glances away", "glances down",
            "stares", "fidget", "bites", "thinks", "silent", "quiet for a moment", "beat",
            "trails off", "sets down", "taps"
        };

        static readonly string[] WarmAmusedCues =
        {
            "laugh", "chuckl", "smil", "grin", "smirk", "snort", "giggl", "amused",
            "lights up", "leans in", "brightens", "warmly", "playful"
        };

        static readonly string[] SharpGuardedCues =
        {
            "scoff", "tense", "stiffen", "frown", "rolls eyes", "rolls her eyes", "rolls his eyes",
            "crosses arms", "snaps", "glare", "steps back", "pulls back", "coldly", "curtly", "sharply", "flatly"
        };

        public static SpeechDelivery Shape(string rawChunk, VoiceProfile profile, VoiceContext ctx)
        {
            SpeechUtterance utterance = ActionText.ExtractSpeech(rawChunk);
            string spoken = (utterance.SpokenText ?? "").Trim();
            float baseSpeed = profile != null ? Clamp(profile.Speed, 0.5f, 2f) : 1f;

            if (spoken.Length == 0)
            {
                return new SpeechDelivery
                {
                    SpokenText = "",
                    Speed = baseSpeed,
                    VolumeScale = 1f,
                    Posture = "composed",
                    Summary = "empty"
                };
            }

            VoiceProfile effectiveProfile = profile ?? ctx.Character?.Voice;
            SpeechTone tone = ResolveTone(effectiveProfile, ctx, utterance, out bool toneWasExplicit);
            bool hasTone = tone != null;

            Ocean o = ctx.Ocean;
            if (o.Openness == 0f && o.Conscientiousness == 0f && o.Extraversion == 0f && o.Agreeableness == 0f && o.Neuroticism == 0f && ctx.Character != null)
                o = ctx.Character.Ocean;

            float e = Clamp(o.Extraversion, 0f, 1f);
            float a = Clamp(o.Agreeableness, 0f, 1f);
            float n = Clamp(o.Neuroticism, 0f, 1f);
            if (o.Openness == 0f && o.Conscientiousness == 0f && e == 0f && a == 0f && n == 0f)
                e = a = n = 0.5f;

            // When a specific <Tone> is already shaping the voice, scale generic OCEAN/rapport offsets
            // down to subtle micro-modulation so we don't double-stack extreme speed/pause deltas.
            float mod = hasTone ? 0.45f : 1f;

            float toneSpeed = hasTone ? tone.Speed : 1f;
            float speedOffset = 0f;
            float pitch = hasTone ? tone.PitchSemitones : 0f;
            float warmth = hasTone ? tone.WarmthDb : 0f;
            float presence = hasTone ? tone.PresenceDb : 0f;
            float volScale = hasTone ? tone.VolumePercent / 100f : 1f;
            float pauseBefore = hasTone ? tone.PauseSeconds : 0f;
            float pauseAfter = 0f;
            var notes = new List<string>();
            if (hasTone)
                notes.Add(toneWasExplicit ? tone.Id : tone.Id + "(auto)");

            // 1. Character XML personality baseline (<OCEAN> + <CommunicationStyle>)
            speedOffset += ((e - 0.5f) * 0.06f) * mod;
            CommunicationStyle style = ctx.Style ?? ctx.Character?.Style;
            string directness = (style?.Directness ?? "").Trim().ToLowerInvariant();
            if (directness == "low")
                speedOffset -= 0.02f * mod;
            else if (directness == "high")
                speedOffset += 0.02f * mod;

            // 2. Live Rapport band ("cold" / "neutral" / "warm") ALWAYS layers clear acoustic contrast
            // onto pitch, warmth, presence, speed, and volume even when an explicit <Tone> is active.
            string band = string.IsNullOrEmpty(ctx.RapportBand) ? RapportModel.Neutral : ctx.RapportBand;
            if (band == RapportModel.Cold)
            {
                speedOffset += ((0.75f - a) * 0.14f) * mod;
                pitch += (0.6f - a) * 0.6f;
                warmth -= 2.2f;
                presence += 2.2f;
                volScale -= 0.05f + ((1f - e) * 0.06f) * mod;
                if (e < 0.45f)
                    pauseBefore += 0.12f * mod;
                notes.Add("cold");
            }
            else if (band == RapportModel.Warm)
            {
                speedOffset -= 0.04f;
                pitch -= 0.35f;
                warmth += 2.0f;
                presence -= 1.0f;
                volScale += 0.04f + ((1f - e) * 0.04f) * mod;
                notes.Add("warm");
            }

            // 3. Single-turn emotional spikes (Hurt / immediate insult / boundary strike / Touched)
            bool hurtNow = ctx.Hurt || string.Equals(ctx.Recognised, "hurts", StringComparison.OrdinalIgnoreCase);
            if (hurtNow)
            {
                if (n > 0.55f)
                    speedOffset += ((n - 0.5f) * 0.14f) * mod;
                else
                    speedOffset -= 0.04f * mod;
                pitch += n > 0.55f ? 0.65f : -0.65f;
                warmth -= 2.4f;
                presence += 2.4f;
                volScale -= 0.05f * mod;
                pauseBefore += 0.22f;
                notes.Add("hurt");
            }
            else if (ctx.Strikes > 0)
            {
                speedOffset += ((n - 0.5f) * 0.06f) * mod;
                warmth -= 0.8f;
                presence += 0.8f;
                volScale -= 0.04f * mod;
                pauseBefore += 0.12f * mod;
                notes.Add("wary");
            }
            else if (ctx.Touched)
            {
                speedOffset -= 0.05f;
                pitch -= 0.60f;
                warmth += 2.4f;
                presence -= 2.0f;
                volScale -= 0.08f;
                pauseBefore += 0.22f;
                notes.Add("touched");
            }

            // 4. Leading *stage actions* (always add natural physical beats and subtle DSP nudge)
            foreach (string action in utterance.LeadingActions)
            {
                ApplyLeadingAction(action, ref speedOffset, ref pitch, ref warmth, ref presence, ref volScale, ref pauseBefore, notes);
            }

            // Trailing *stage actions* (e.g. "Sure. *looks away*") add a natural beat after speaking.
            if (utterance.TrailingActions.Count > 0)
            {
                bool heavyTrail = utterance.TrailingActions.Any(act => MatchesAny(act, SighHeavyCues) || MatchesAny(act, HesitationCues));
                pauseAfter += heavyTrail ? 0.32f : 0.18f;
                notes.Add("trail-action");
            }

            // 5. Punctuation & inline *emphasis* cues
            if (spoken.StartsWith("...", StringComparison.Ordinal) || spoken.StartsWith("\u2026", StringComparison.Ordinal))
            {
                pauseBefore += 0.22f;
                speedOffset -= 0.03f;
                notes.Add("hesitant-lead");
            }
            if (spoken.EndsWith("...", StringComparison.Ordinal) || spoken.EndsWith("\u2026", StringComparison.Ordinal))
            {
                pauseAfter += 0.20f;
            }
            if (utterance.HasEmphasis)
            {
                speedOffset -= 0.02f;
                volScale += 0.04f;
                presence += 0.6f;
                notes.Add("emphasis");
            }
            if (!hurtNow && band != RapportModel.Cold && spoken.EndsWith("!", StringComparison.Ordinal) && spoken.Length <= 80)
            {
                speedOffset += 0.02f;
                volScale += 0.03f;
                pitch += 0.2f;
            }

            // Clamp final delivery values so voices stay clear and expressive without distorting.
            float clampedSpeed = Clamp(baseSpeed * toneSpeed * Clamp(1f + speedOffset, 0.85f, 1.15f), 0.72f, 1.38f);
            float clampedPitch = Clamp(pitch, -3.0f, 3.0f);
            float clampedWarmth = Clamp(warmth, -7.0f, 7.0f);
            float clampedPresence = Clamp(presence, -7.0f, 7.0f);
            float clampedVol = Clamp(volScale, 0.64f, 1.15f);
            float clampedBefore = Clamp(pauseBefore, 0f, 0.90f);
            float clampedAfter = Clamp(pauseAfter, 0f, 0.50f);

            string blendVoice = hasTone ? tone.BlendVoice : null;
            float blendWeight = hasTone && !string.IsNullOrEmpty(blendVoice) ? Clamp(tone.BlendWeight, 0f, 0.55f) : 0f;
            string posture = hasTone && !string.IsNullOrEmpty(tone.Posture) ? tone.Posture : "composed";
            string toneId = hasTone ? tone.Id : "default";

            string blendLabel = !string.IsNullOrEmpty(blendVoice) && blendWeight > 0f
                ? string.Format(CultureInfo.InvariantCulture, " blend={0}:{1:0%}", blendVoice, blendWeight)
                : "";
            string tag = notes.Count > 0 ? string.Join("+", notes.Distinct()) : "neutral";
            string summary = string.Format(CultureInfo.InvariantCulture,
                "{0} -> {1:0.00}x, pitch {2:+0.0;-0.0;0.0}st, warm {3:+0.0;-0.0;0.0}dB, pres {4:+0.0;-0.0;0.0}dB, vol {5:0}%, pause {6:0.00}s/{7:0.00}s{8}",
                tag, clampedSpeed, clampedPitch, clampedWarmth, clampedPresence, clampedVol * 100f, clampedBefore, clampedAfter, blendLabel);

            return new SpeechDelivery
            {
                SpokenText = spoken,
                ToneId = toneId,
                Speed = clampedSpeed,
                PitchSemitones = clampedPitch,
                WarmthDb = clampedWarmth,
                PresenceDb = clampedPresence,
                VolumeScale = clampedVol,
                PauseBeforeSeconds = clampedBefore,
                PauseAfterSeconds = clampedAfter,
                BlendVoice = blendVoice,
                BlendWeight = blendWeight,
                Posture = posture,
                Summary = summary
            };
        }

        // Picks the best <Tone> from the character's XML palette:
        //   1. Explicit tone chosen by the Actor LLM ([tone_id])
        //   2. Fallback inferred from live rapport/hurt/touched/*actions* matching tone posture
        //   3. Character's default tone
        public static SpeechTone ResolveTone(VoiceProfile profile, VoiceContext ctx, SpeechUtterance utterance, out bool wasExplicit)
        {
            wasExplicit = false;
            if (profile?.Tones == null || profile.Tones.Count == 0)
                return null;

            if (!string.IsNullOrEmpty(ctx.ActiveToneId))
            {
                SpeechTone explicitTone = profile.FindTone(ctx.ActiveToneId);
                if (explicitTone != null)
                {
                    wasExplicit = true;
                    return explicitTone;
                }
            }

            // Fallback inference (greetings or when the model omitted the [tone] tag).
            bool hurtNow = ctx.Hurt || string.Equals(ctx.Recognised, "hurts", StringComparison.OrdinalIgnoreCase);
            if (hurtNow || ctx.RapportBand == RapportModel.Cold)
            {
                SpeechTone guarded = FindByPosture(profile, "guarded");
                if (guarded != null) return guarded;
            }
            if (ctx.Touched)
            {
                SpeechTone vulnerable = FindByPosture(profile, "vulnerable") ?? FindByPosture(profile, "warm");
                if (vulnerable != null) return vulnerable;
            }

            if (utterance?.LeadingActions != null)
            {
                foreach (string action in utterance.LeadingActions)
                {
                    if (MatchesAny(action, SighHeavyCues))
                    {
                        SpeechTone weary = FindByPosture(profile, "weary") ?? FindByPosture(profile, "vulnerable");
                        if (weary != null) return weary;
                    }
                    if (MatchesAny(action, SharpGuardedCues))
                    {
                        SpeechTone guarded = FindByPosture(profile, "guarded");
                        if (guarded != null) return guarded;
                    }
                    if (MatchesAny(action, QuietCues))
                    {
                        SpeechTone quiet = FindByPosture(profile, "vulnerable") ?? FindByPosture(profile, "weary");
                        if (quiet != null) return quiet;
                    }
                    if (MatchesAny(action, WarmAmusedCues))
                    {
                        SpeechTone warm = FindByPosture(profile, "engaged") ?? FindByPosture(profile, "warm");
                        if (warm != null) return warm;
                    }
                }
            }

            if (ctx.RapportBand == RapportModel.Warm)
            {
                SpeechTone warm = FindByPosture(profile, "warm") ?? FindByPosture(profile, "engaged");
                if (warm != null) return warm;
            }

            return profile.DefaultTone();
        }

        static SpeechTone FindByPosture(VoiceProfile profile, string posture)
        {
            return profile?.Tones?.FirstOrDefault(t => string.Equals(t.Posture, posture, StringComparison.OrdinalIgnoreCase));
        }

        static void ApplyLeadingAction(string action, ref float speedOffset, ref float pitch, ref float warmth, ref float presence,
            ref float volScale, ref float pauseBefore, List<string> notes)
        {
            if (MatchesAny(action, QuietCues))
            {
                speedOffset -= 0.05f;
                pitch -= 0.35f;
                warmth += 1.0f;
                presence -= 1.0f;
                volScale -= 0.14f;
                pauseBefore += 0.22f;
                notes.Add("quiet");
                return;
            }
            if (MatchesAny(action, SighHeavyCues))
            {
                speedOffset -= 0.05f;
                pitch -= 0.30f;
                warmth += 0.8f;
                presence -= 0.6f;
                volScale -= 0.08f;
                pauseBefore += 0.42f;
                notes.Add("sigh");
                return;
            }
            if (MatchesAny(action, HesitationCues))
            {
                speedOffset -= 0.04f;
                volScale -= 0.05f;
                pauseBefore += 0.38f;
                notes.Add("pause");
                return;
            }
            if (MatchesAny(action, SharpGuardedCues))
            {
                speedOffset += 0.04f;
                pitch += 0.25f;
                presence += 0.9f;
                volScale += 0.02f;
                pauseBefore += 0.22f;
                notes.Add("sharp");
                return;
            }
            if (MatchesAny(action, WarmAmusedCues))
            {
                speedOffset += 0.03f;
                pitch += 0.25f;
                warmth += 0.5f;
                volScale += 0.04f;
                pauseBefore += 0.18f;
                notes.Add("warm-action");
                return;
            }
            // Any other physical gesture ("*wipes a glass*", "*adjusts her glasses*") still gets a subtle natural beat.
            pauseBefore += 0.20f;
            notes.Add("gesture");
        }

        static bool MatchesAny(string action, string[] keywords)
        {
            if (string.IsNullOrEmpty(action))
                return false;
            string lower = action.ToLowerInvariant();
            for (int i = 0; i < keywords.Length; i++)
            {
                if (lower.IndexOf(keywords[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
