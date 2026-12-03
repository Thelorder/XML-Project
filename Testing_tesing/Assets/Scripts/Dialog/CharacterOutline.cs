using System.Collections.Generic;
using UnityEngine;

namespace Dialog
{
    // Draws a colored outline around an NPC so it can be found in the dark bar.
    // Adds an outline material (one instance per renderer) to every mesh of the character
    // at runtime; the shared material assets are left untouched.
    public class CharacterOutline : MonoBehaviour
    {
        [Tooltip("Material using the Dialog/CharacterOutline shader.")]
        [SerializeField] private Material outlineMaterial;

        [ColorUsage(true, true)]
        [SerializeField] private Color color = new Color(1f, 0.8f, 0.2f);

        [SerializeField, Range(0.5f, 10f)] private float widthInPixels = 3f;

        // Small parts inside or on the face would get ugly outlines of their own.
        static readonly string[] SkipMaterials = { "eye", "brow", "lash", "teeth", "tongue", "high-poly", "low-poly" };
        static readonly string[] CutoutMaterials = { "hair", "ponytail", "braid", "short0", "long0", "bob0", "afro" };

        readonly List<Material> instances = new List<Material>();

        public Color Color
        {
            get => color;
            set { color = value; foreach (Material m in instances) m.SetColor("_OutlineColor", value); }
        }

        void Start()
        {
            if (outlineMaterial == null)
            {
                Debug.LogWarning($"[Dialog] {name}: CharacterOutline has no outline material.");
                return;
            }

            foreach (Renderer r in GetComponentsInChildren<Renderer>())
            {
                if (!(r is SkinnedMeshRenderer) && !(r is MeshRenderer))
                    continue;
                Material source = r.sharedMaterial;
                string materialName = source != null ? source.name.ToLowerInvariant() : "";
                if (System.Array.Exists(SkipMaterials, s => materialName.Contains(s)))
                    continue;

                var outline = new Material(outlineMaterial) { name = "Outline (" + materialName + ")" };
                outline.SetColor("_OutlineColor", color);
                outline.SetFloat("_OutlineWidth", widthInPixels);
                if (System.Array.Exists(CutoutMaterials, s => materialName.Contains(s)) && source.HasProperty("_BaseMap"))
                {
                    outline.SetTexture("_BaseMap", source.GetTexture("_BaseMap"));
                    outline.SetFloat("_Cutoff", source.HasProperty("_Cutoff") ? source.GetFloat("_Cutoff") : 0.4f);
                    outline.EnableKeyword("_ALPHATEST_ON");
                }
                instances.Add(outline);

                // An extra material past the last submesh draws that submesh again; the character meshes have one each.
                var materials = new List<Material>(r.sharedMaterials) { outline };
                r.sharedMaterials = materials.ToArray();
            }
        }

        void OnDestroy()
        {
            foreach (Material m in instances)
                Destroy(m);
        }
    }
}
