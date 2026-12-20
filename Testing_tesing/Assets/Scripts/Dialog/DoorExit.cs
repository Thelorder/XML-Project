using System.Collections.Generic;
using UnityEngine;

namespace Dialog
{
    // Marks the bar's exit door (with a trigger BoxCollider). When the player camera is
    // within promptRange meters and facing the door, PlayerInteractor shows the leave prompt.
    [RequireComponent(typeof(BoxCollider))]
    public class DoorExit : MonoBehaviour
    {
        static readonly List<DoorExit> ActiveDoors = new List<DoorExit>();

        [Tooltip("Maximum distance in meters from the door surface to show the leave prompt.")]
        [SerializeField] private float promptRange = 1.4f;

        [Tooltip("Minimum dot product between camera forward and direction to the door.")]
        [SerializeField, Range(-1f, 1f)] private float facingDotThreshold = 0.4f;

        [SerializeField] private string promptText = "[Esc]  Leave game";

        public float PromptRange => promptRange;
        public string PromptText => promptText;

        BoxCollider doorCollider;

        void Awake()
        {
            doorCollider = GetComponent<BoxCollider>();
            if (doorCollider != null)
                doorCollider.isTrigger = true;
        }

        void OnEnable()
        {
            if (!ActiveDoors.Contains(this))
                ActiveDoors.Add(this);
        }

        void OnDisable()
        {
            ActiveDoors.Remove(this);
        }

        public static DoorExit FindInRange(Vector3 cameraPosition, Vector3 cameraForward)
        {
            DoorExit best = null;
            float bestDistance = float.MaxValue;

            for (int i = 0; i < ActiveDoors.Count; i++)
            {
                DoorExit door = ActiveDoors[i];
                if (door == null)
                    continue;
                if (door.TryGetDistance(cameraPosition, cameraForward, out float distance) && distance < bestDistance)
                {
                    best = door;
                    bestDistance = distance;
                }
            }

            return best;
        }

        bool TryGetDistance(Vector3 cameraPosition, Vector3 cameraForward, out float distance)
        {
            Vector3 targetPoint = doorCollider != null && doorCollider.enabled
                ? doorCollider.ClosestPoint(cameraPosition)
                : transform.position;

            Vector3 toDoor = targetPoint - cameraPosition;
            distance = toDoor.magnitude;
            if (distance > promptRange)
                return false;

            if (distance < 0.001f)
                return true;

            float dot = Vector3.Dot(cameraForward.normalized, toDoor / distance);
            return dot >= facingDotThreshold;
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.96f, 0.65f, 0.26f, 0.45f);
            BoxCollider box = GetComponent<BoxCollider>();
            if (box != null)
            {
                Matrix4x4 old = Gizmos.matrix;
                Gizmos.matrix = transform.localToWorldMatrix;
                Gizmos.DrawWireCube(box.center, box.size);
                Gizmos.matrix = old;
            }
            Gizmos.DrawWireSphere(transform.position, promptRange);
        }
    }
}
