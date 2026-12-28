using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Dialog
{
    // English or Bulgarian, chosen on the login screen and remembered for the next time.
    public static class LanguageChoice
    {
        const string Preference = "Dialog.Language";
        const string Bulgarian = "bg";

        // null = the game is in English.
        public static ITranslator Translator { get; private set; }
        // Without <Translator> in settings.xml or a valid bulgarian.xml there is no choice.
        public static bool HasBulgarian => settings != null && texts != null;
        public static readonly List<string> Errors = new List<string>();

        static TranslatorSettings settings;
        static Dictionary<string, string> texts;

        // Before any Awake, because the login screen is already in the chosen language.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            string dataRoot = Path.Combine(Application.streamingAssetsPath, "Dialog");
            Errors.Clear();
            // DialogManager loads the settings again and reports what is wrong with them.
            settings = XmlDataLoader.LoadSettings(dataRoot, new List<string>())?.Translator;
            texts = settings == null ? null : XmlDataLoader.LoadTexts(dataRoot, "bulgarian.xml", Errors);
            Translator = null;
            Lang.UseEnglish();
            if (HasBulgarian && PlayerPrefs.GetString(Preference) == Bulgarian)
                UseBulgarian();
        }

        // false = there is no key; the game stays as it is.
        public static bool UseBulgarian()
        {
            string key = GoogleTranslator.ReadKey(GoogleTranslator.KeyPath);
            if (key == null)
                return false;
            Translator = new GoogleTranslator(settings, key);
            Lang.UseBulgarian(texts);
            PlayerPrefs.SetString(Preference, Bulgarian);
            return true;
        }

        public static void UseEnglish()
        {
            Translator = null;
            Lang.UseEnglish();
            PlayerPrefs.DeleteKey(Preference);
        }

        // For the setup panel (F1).
        public static string Describe()
        {
            return !HasBulgarian ? "Bulgarian is not available: Languages/bulgarian.xml did not load."
                : GoogleTranslator.ReadKey(GoogleTranslator.KeyPath) != null ? "Bulgarian is available; the Google Translate key was found."
                : $"Bulgarian needs a Google Translate key in {GoogleTranslator.KeyPath}";
        }
    }
}
