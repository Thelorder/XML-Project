using UnityEditor;
using UnityEngine;

namespace Dialog.EditorTools
{
    public static class DialogDebugMenu
    {
        // Play mode only: shows the newest saved session's report without playing a conversation.
        [MenuItem("Dialog/Debug/Show Last Report")]
        static void ShowLastReport()
        {
            if (DialogManager.Instance == null || !DialogManager.Instance.ShowLastReport())
                Debug.LogWarning("[Dialog] No report to show: enter Play mode, log in, and have at least one saved session (and no conversation open).");
        }

        [MenuItem("Dialog/Debug/Show Last Report", true)]
        static bool CanShowLastReport()
        {
            return Application.isPlaying;
        }
    }
}
