using System.Collections.Generic;
using System.Linq;

namespace Dialog
{
    // In-memory form of <Voice> in analysis.xml: which tones of voice exist, and what has to be
    // measured before the game goes by one.
    public class VoiceRules
    {
        // Shorter recordings are only written down.
        public float MinSeconds = 0.6f;
        // Read aloud once by every player, in their normal voice.
        public string CheckText;
        // Added to the hint the first time the character hears a tone with Leads.
        public string FirstTime;
        // true = a tone counts only if the model that listens names it too. gemma4:e4b hears the words
        // but not the voice (it calls fast and slow recordings the same), so there it is false.
        public bool ModelMustAgree;
        public List<VoiceTone> Tones = new List<VoiceTone>();

        public VoiceTone Find(string id) => Tones.FirstOrDefault(t => t.Id == id);

        // Picks the tone with the most signs. Better to miss a real feeling than to accuse somebody of one.
        public void Judge(VoiceReading reading)
        {
            reading.Tone = null;
            if (reading.Change == null)
            {
                reading.Why = "no voice check yet";
                return;
            }
            if (reading.Measure.Seconds < MinSeconds)
            {
                reading.Why = "too short to judge";
                return;
            }

            VoiceTone best = null;
            List<VoiceSign> found = null;
            foreach (VoiceTone tone in Tones)
            {
                List<VoiceSign> fits = tone.Signs.Where(s => s.Matches(reading.Change)).ToList();
                if (fits.Count == 0 || fits.Count < tone.Needs || tone.Signs.Any(s => s.Required && !fits.Contains(s)))
                    continue;
                if (best != null && fits.Count <= found.Count)
                    continue;
                best = tone;
                found = fits;
            }

            if (best == null)
                reading.Why = "close to your normal voice";
            else if (ModelMustAgree && reading.Heard != best.Id)
                reading.Why = $"measured {best.Id}, but the model heard {reading.Heard}";
            else
            {
                reading.Tone = best.Id;
                reading.Why = string.Join(", ", found.Select(s => s.Measure));
            }
        }
    }

    public class VoiceTone
    {
        public string Id;
        // How many signs must be measured. No signs at all = never used ("calm").
        public int Needs = 1;
        // The first time in a conversation, the reply is about this and not about the next topic in the queue.
        public bool Leads;
        public List<VoiceSign> Signs = new List<VoiceSign>();
        // For the model that listens...
        public string Description;
        // ...and for the character who hears it.
        public string Hint;
    }

    public class VoiceSign
    {
        public string Measure; // pitch | volume | speed | pauses | melody
        public float? Above;
        public float? Below;
        // Without this one the others do not count.
        public bool Required;

        public bool Matches(VoiceChange change)
        {
            float value = change.Get(Measure);
            return (Above == null || value >= Above) && (Below == null || value <= Below);
        }
    }

    // One recording: the words, and how they were said.
    public class VoiceReading
    {
        public string Text;
        // The model's impression; only decides something with ModelMustAgree.
        public string Heard;
        public VoiceMeasure Measure;
        // Compared with the player's normal voice; null without a voice check.
        public VoiceChange Change;
        // The tone the game goes by, or null: then the line is treated as if it was typed.
        public string Tone;
        public string Why;

        // The player may correct the text before sending it, but a new sentence was not said in this voice.
        public bool StillFits(string text)
        {
            var sent = new HashSet<string>(VoiceMeter.Words(text));
            string[] said = VoiceMeter.Words(Text);
            return said.Length > 0 && said.Count(sent.Contains) * 2 >= said.Length;
        }
    }
}
