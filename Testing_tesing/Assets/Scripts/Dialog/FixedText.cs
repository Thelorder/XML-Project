using UnityEngine;
using UnityEngine.UI;

namespace Dialog
{
    // A label that is made once, when the game starts, while the language can change later on the login
    // screen: it looks up its text every time it appears.
    public class FixedText : MonoBehaviour
    {
        string english;

        public static void Set(Text label, string english)
        {
            FixedText text = label.GetComponent<FixedText>();
            if (text == null)
                text = label.gameObject.AddComponent<FixedText>();
            text.english = english;
            text.OnEnable();
        }

        void OnEnable()
        {
            if (english != null)
                GetComponent<Text>().text = Lang.T(english);
        }
    }
}
