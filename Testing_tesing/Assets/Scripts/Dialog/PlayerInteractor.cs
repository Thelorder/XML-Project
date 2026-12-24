using UnityEngine;
using UnityEngine.InputSystem;

namespace Dialog
{
    // Sits on the player camera: looks for an NPC in front of the player and starts
    // a conversation when E is pressed.
    public class PlayerInteractor : MonoBehaviour
    {
        [SerializeField] private float range = 3f;

        void Update()
        {
            DialogManager manager = DialogManager.Instance;
            if (manager == null || manager.IsInConversation || manager.IsExitPromptOpen)
                return;

            if (Keyboard.current != null && Keyboard.current.pKey.wasPressedThisFrame && manager.ShowProgress())
                return;
            if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame && manager.OpenReport())
                return;

            NpcInteractable target = null;
            if (Physics.Raycast(transform.position, transform.forward, out RaycastHit hit, range))
                target = hit.collider.GetComponentInParent<NpcInteractable>();

            if (target == null)
            {
                DoorExit door = DoorExit.FindInRange(transform.position, transform.forward);
                if (door != null)
                {
                    manager.UI.SetInteractPrompt(Lang.T(door.PromptText));
                    if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
                        manager.OpenExitConfirm();
                    return;
                }

                manager.UI.SetInteractPrompt(null);
                return;
            }

            CharacterDefinition character = manager.FindCharacter(target.characterId);
            string name = character != null ? character.Name : target.characterId;
            string problem = manager.UnavailableReason(target.characterId);
            manager.UI.SetInteractPrompt(problem == null ? Lang.F($"[E]  Talk to {name}") : $"{Lang.T(name)}: {Lang.T(problem)}");

            if (Keyboard.current != null && Keyboard.current.eKey.wasPressedThisFrame)
                manager.StartConversation(target);
        }

        void OnDisable()
        {
            if (DialogManager.Instance != null)
                DialogManager.Instance.UI.SetInteractPrompt(null);
        }
    }
}
