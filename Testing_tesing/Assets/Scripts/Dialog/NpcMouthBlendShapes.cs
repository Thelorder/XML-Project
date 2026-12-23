using System;
using System.Collections.Generic;
using UnityEngine;

namespace Dialog
{
    // Synthesizes 4 GPU mouth blendshapes (Open, Wide, Round, Closed) at runtime for
    // MakeHuman/MPFB2 character meshes that ship without facial rigs or viseme shape keys.
    // Uses teeth bounds + geodesic 2-source partitioning across the mouth slit so the
    // lower lip and jaw rotate cleanly around an anatomical jaw hinge without dragging
    // the upper lip or nose, while lower teeth and tongue follow the jaw opening.
    public sealed class NpcMouthBlendShapes : IDisposable
    {
        public const string ShapeOpen = "LipSync_Open";
        public const string ShapeWide = "LipSync_Wide";
        public const string ShapeRound = "LipSync_Round";
        public const string ShapeClosed = "LipSync_Closed";

        SkinnedMeshRenderer bodyRenderer;
        SkinnedMeshRenderer teethRenderer;
        SkinnedMeshRenderer tongueRenderer;

        int bodyOpenIdx = -1;
        int bodyWideIdx = -1;
        int bodyRoundIdx = -1;
        int bodyClosedIdx = -1;
        int teethOpenIdx = -1;
        int tongueOpenIdx = -1;

        readonly List<Mesh> ownedMeshes = new List<Mesh>();

        public bool IsReady => bodyRenderer != null && bodyOpenIdx >= 0;

        public static NpcMouthBlendShapes Build(Transform npcRoot, Transform headBone)
        {
            var rig = new NpcMouthBlendShapes();
            rig.Initialize(npcRoot, headBone);
            return rig;
        }

        public void Apply(VisemePose pose)
        {
            if (!IsReady)
                return;

            float openW = Mathf.Clamp01(pose.Open) * 100f;
            float wideW = Mathf.Clamp01(pose.Wide) * 100f;
            float roundW = Mathf.Clamp01(pose.Round) * 100f;
            float closedW = Mathf.Clamp01(pose.Closed) * 100f;

            bodyRenderer.SetBlendShapeWeight(bodyOpenIdx, openW);
            if (bodyWideIdx >= 0) bodyRenderer.SetBlendShapeWeight(bodyWideIdx, wideW);
            if (bodyRoundIdx >= 0) bodyRenderer.SetBlendShapeWeight(bodyRoundIdx, roundW);
            if (bodyClosedIdx >= 0) bodyRenderer.SetBlendShapeWeight(bodyClosedIdx, closedW);

            if (teethRenderer != null && teethOpenIdx >= 0)
                teethRenderer.SetBlendShapeWeight(teethOpenIdx, openW);
            if (tongueRenderer != null && tongueOpenIdx >= 0)
                tongueRenderer.SetBlendShapeWeight(tongueOpenIdx, openW);
        }

        public void ResetToRest()
        {
            Apply(VisemePose.Rest);
        }

        public void Dispose()
        {
            for (int i = 0; i < ownedMeshes.Count; i++)
            {
                if (ownedMeshes[i] != null)
                    UnityEngine.Object.Destroy(ownedMeshes[i]);
            }
            ownedMeshes.Clear();
        }

        void Initialize(Transform npcRoot, Transform headBone)
        {
            if (npcRoot == null || headBone == null)
                return;

            SkinnedMeshRenderer[] renderers = npcRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (SkinnedMeshRenderer smr in renderers)
            {
                if (smr == null || smr.sharedMesh == null)
                    continue;
                string matName = smr.sharedMaterial != null ? smr.sharedMaterial.name.ToLowerInvariant() : "";
                string goName = smr.name.ToLowerInvariant();
                if (bodyRenderer == null && (matName.Contains("body") || goName.Contains("body")))
                    bodyRenderer = smr;
                else if (teethRenderer == null && (matName.Contains("teeth") || goName.Contains("teeth")))
                    teethRenderer = smr;
                else if (tongueRenderer == null && (matName.Contains("tongue") || goName.Contains("tongue")))
                    tongueRenderer = smr;
            }

            if (bodyRenderer == null)
                return;

            // If the character already ships with our blendshapes or standard facial shape keys, reuse them.
            if (TryBindExistingShapes(bodyRenderer.sharedMesh))
                return;

            if (!bodyRenderer.sharedMesh.isReadable)
            {
                Debug.LogWarning($"[Dialog] {npcRoot.name}: '{bodyRenderer.sharedMesh.name}' is not readable; enable Read/Write in the model importer for mouth animation.");
                return;
            }

            if (!TryGetHeadMatrix(bodyRenderer, headBone, out Matrix4x4 bodyToWorld))
                return;
            Matrix4x4 worldToBody = bodyToWorld.inverse;

            // Evaluate body vertices in world space including any existing MakeHuman macrodetail blendshapes.
            Mesh bodySrc = bodyRenderer.sharedMesh;
            Vector3[] bodyMorphedLocal = EvaluateMorphedLocalVertices(bodyRenderer);
            Vector3[] bodyWorld = new Vector3[bodyMorphedLocal.Length];
            for (int i = 0; i < bodyMorphedLocal.Length; i++)
                bodyWorld[i] = bodyToWorld.MultiplyPoint3x4(bodyMorphedLocal[i]);

            Vector3 right = npcRoot.right.normalized;
            Vector3 forward = npcRoot.forward.normalized;
            Vector3 up = npcRoot.up.normalized;

            // Locate the mouth precisely from teeth bounds (or fallback to head bone proportions).
            if (!TryMeasureMouth(bodyWorld, headBone, right, forward, up, out MouthMetrics metrics))
                return;

            BuildBodyBlendShapes(bodyRenderer, bodySrc, bodyWorld, worldToBody, right, forward, up, metrics);

            if (teethRenderer != null && teethRenderer.sharedMesh != null && teethRenderer.sharedMesh.isReadable &&
                TryGetHeadMatrix(teethRenderer, headBone, out Matrix4x4 teethToWorld))
            {
                BuildTeethBlendShape(teethRenderer, teethToWorld, right, up, metrics);
            }

            if (tongueRenderer != null && tongueRenderer.sharedMesh != null && tongueRenderer.sharedMesh.isReadable &&
                TryGetHeadMatrix(tongueRenderer, headBone, out Matrix4x4 tongueToWorld))
            {
                BuildTongueBlendShape(tongueRenderer, tongueToWorld, right, metrics);
            }
        }

        bool TryBindExistingShapes(Mesh mesh)
        {
            int open = FindBlendShape(mesh, ShapeOpen, "jawopen", "mouthopen", "viseme_aa");
            if (open < 0)
                return false;
            bodyOpenIdx = open;
            bodyWideIdx = FindBlendShape(mesh, ShapeWide, "mouthstretch", "viseme_ee", "viseme_ih");
            bodyRoundIdx = FindBlendShape(mesh, ShapeRound, "mouthfunnel", "mouthpucker", "viseme_ou", "viseme_oh");
            bodyClosedIdx = FindBlendShape(mesh, ShapeClosed, "mouthclose", "mouthpress", "viseme_pp");
            return true;
        }

        static int FindBlendShape(Mesh mesh, params string[] names)
        {
            int count = mesh.blendShapeCount;
            for (int n = 0; n < names.Length; n++)
            {
                string target = names[n];
                for (int i = 0; i < count; i++)
                {
                    if (mesh.GetBlendShapeName(i).IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
                }
            }
            return -1;
        }

        struct MouthMetrics
        {
            public Vector3 Origin;        // world reference point at teeth center
            public float HalfWidth;       // ~0.030m
            public float Scale;           // HalfWidth / 0.030m
            public float TeethFrontF;     // forward coord of front-most teeth relative to Origin
            public float TeethMidU;       // up coord of teeth midpoint relative to Origin (0)
            public float SlitU;           // up coord of mouth slit relative to Origin
            public float LowerPeakU;      // up coord of lower lip front crest
            public float UpperPeakU;      // up coord of upper lip front crest
            public Vector3 JawPivotWorld; // anatomical TMJ hinge in world space
        }

        bool TryMeasureMouth(Vector3[] bodyWorld, Transform headBone, Vector3 right, Vector3 forward, Vector3 up, out MouthMetrics m)
        {
            m = default;
            if (teethRenderer != null && teethRenderer.sharedMesh != null && teethRenderer.sharedMesh.isReadable &&
                TryGetHeadMatrix(teethRenderer, headBone, out Matrix4x4 teethToWorld))
            {
                Vector3[] tLocal = teethRenderer.sharedMesh.vertices;
                float minR = float.MaxValue, maxR = float.MinValue;
                float minF = float.MaxValue, maxF = float.MinValue;
                float minU = float.MaxValue, maxU = float.MinValue;
                for (int i = 0; i < tLocal.Length; i++)
                {
                    Vector3 w = teethToWorld.MultiplyPoint3x4(tLocal[i]);
                    float r = Vector3.Dot(w, right);
                    float f = Vector3.Dot(w, forward);
                    float u = Vector3.Dot(w, up);
                    if (r < minR) minR = r; if (r > maxR) maxR = r;
                    if (f < minF) minF = f; if (f > maxF) maxF = f;
                    if (u < minU) minU = u; if (u > maxU) maxU = u;
                }
                float midR = 0.5f * (minR + maxR);
                float midF = 0.5f * (minF + maxF);
                float midU = 0.5f * (minU + maxU);
                m.Origin = right * midR + forward * midF + up * midU;
                m.HalfWidth = Mathf.Max(0.015f, 0.5f * (maxR - minR));
                m.Scale = m.HalfWidth / 0.030f;
                m.TeethFrontF = maxF - midF;
                m.TeethMidU = 0f;
            }
            else
            {
                // Fallback if a character lacks a separate teeth mesh.
                m.Origin = headBone.position + forward * 0.085f + up * 0.020f;
                m.HalfWidth = 0.030f;
                m.Scale = 1f;
                m.TeethFrontF = 0.032f;
                m.TeethMidU = 0f;
            }

            // Find upper lip crest, lower lip crest, and mouth slit crease along the centerline.
            float s = m.Scale;
            float bestUpperF = float.MinValue, upperPeakU = 0.012f * s, upperPeakR = 0f;
            float bestLowerF = float.MinValue, lowerPeakU = -0.001f * s, lowerPeakR = 0f;
            bool foundUpper = false, foundLower = false;

            for (int i = 0; i < bodyWorld.Length; i++)
            {
                Vector3 d = bodyWorld[i] - m.Origin;
                float r = Vector3.Dot(d, right);
                if (Mathf.Abs(r) > 0.0055f * s) continue;
                float f = Vector3.Dot(d, forward);
                if (f < m.TeethFrontF + 0.003f * s) continue;
                float u = Vector3.Dot(d, up);
                if (u > 0.006f * s && u < 0.022f * s && f > bestUpperF)
                {
                    bestUpperF = f;
                    upperPeakU = u;
                    upperPeakR = r;
                    foundUpper = true;
                }
                else if (u > -0.014f * s && u < 0.005f * s && f > bestLowerF)
                {
                    bestLowerF = f;
                    lowerPeakU = u;
                    lowerPeakR = r;
                    foundLower = true;
                }
            }

            if (foundUpper && foundLower)
            {
                // Recenter Origin laterally on the actual lip centerline (handles slight idle head yaw).
                m.Origin += right * (0.5f * (upperPeakR + lowerPeakR));
            }
            else
            {
                upperPeakU = 0.012f * s;
                lowerPeakU = -0.001f * s;
            }

            float slitU = 0.5f * (lowerPeakU + upperPeakU);
            float minSlitF = float.MaxValue;
            for (int i = 0; i < bodyWorld.Length; i++)
            {
                Vector3 d = bodyWorld[i] - m.Origin;
                float r = Vector3.Dot(d, right);
                if (Mathf.Abs(r) > 0.0055f * s) continue;
                float f = Vector3.Dot(d, forward);
                if (f < m.TeethFrontF + 0.002f * s) continue;
                float u = Vector3.Dot(d, up);
                if (u > lowerPeakU + 0.0005f * s && u < upperPeakU - 0.0005f * s && f < minSlitF)
                {
                    minSlitF = f;
                    slitU = u;
                }
            }

            m.LowerPeakU = lowerPeakU;
            m.UpperPeakU = upperPeakU;
            m.SlitU = slitU;
            // Anatomical jaw joint sits ~7.5 cm behind the front lips and ~3.5 cm above the mouth slit.
            m.JawPivotWorld = m.Origin
                + forward * (m.TeethFrontF - 0.075f * s)
                + up * (m.SlitU + 0.035f * s);
            return true;
        }

        void BuildBodyBlendShapes(
            SkinnedMeshRenderer smr,
            Mesh sourceMesh,
            Vector3[] bodyWorld,
            Matrix4x4 worldToBody,
            Vector3 right,
            Vector3 forward,
            Vector3 up,
            MouthMetrics m)
        {
            int vCount = bodyWorld.Length;
            float s = m.Scale;

            // 1. Identify vertices in the mouth & lower-jaw ROI and weld UV-seam duplicates.
            int[] vertToNode = new int[vCount];
            var nodePos = new List<Vector3>(1500);
            var posKeyToNode = new Dictionary<long, int>(1500);
            var roiRFU = new Vector3[vCount];

            for (int i = 0; i < vCount; i++)
            {
                vertToNode[i] = -1;
                Vector3 d = bodyWorld[i] - m.Origin;
                float r = Vector3.Dot(d, right);
                float f = Vector3.Dot(d, forward);
                float u = Vector3.Dot(d, up);
                roiRFU[i] = new Vector3(r, f, u);

                if (Mathf.Abs(r) > m.HalfWidth * 3.4f) continue;
                if (f < m.TeethFrontF - 0.095f * s) continue;
                if (u < m.SlitU - 0.095f * s || u > m.SlitU + 0.055f * s) continue;

                long key = QuantizeKey(bodyWorld[i]);
                if (!posKeyToNode.TryGetValue(key, out int node))
                {
                    node = nodePos.Count;
                    posKeyToNode[key] = node;
                    nodePos.Add(bodyWorld[i]);
                }
                vertToNode[i] = node;
            }

            int nodeCount = nodePos.Count;
            if (nodeCount < 20)
                return;

            // 2. Build geodesic edge graph on ROI nodes.
            var adj = new List<(int to, float cost)>[nodeCount];
            for (int i = 0; i < nodeCount; i++)
                adj[i] = new List<(int, float)>(6);

            int[] tris = sourceMesh.triangles;
            for (int t = 0; t < tris.Length; t += 3)
            {
                int na = vertToNode[tris[t]];
                int nb = vertToNode[tris[t + 1]];
                int nc = vertToNode[tris[t + 2]];
                if (na < 0 || nb < 0 || nc < 0) continue;
                AddEdge(adj, nodePos, na, nb);
                AddEdge(adj, nodePos, nb, nc);
                AddEdge(adj, nodePos, nc, na);
            }

            // 3. Pick centerline lower-lip and upper-lip seeds and run 2-source Dijkstra.
            var lowerSeeds = new List<int>();
            var upperSeeds = new List<int>();
            for (int i = 0; i < vCount; i++)
            {
                int node = vertToNode[i];
                if (node < 0) continue;
                Vector3 rfu = roiRFU[i];
                if (Mathf.Abs(rfu.x) > 0.0055f * s || rfu.y < m.TeethFrontF + 0.003f * s)
                    continue;
                if (rfu.z >= m.LowerPeakU - 0.010f * s && rfu.z <= m.LowerPeakU + 0.0012f * s)
                    lowerSeeds.Add(node);
                else if (rfu.z >= m.UpperPeakU - 0.0012f * s && rfu.z <= m.UpperPeakU + 0.010f * s)
                    upperSeeds.Add(node);
            }

            if (lowerSeeds.Count == 0 || upperSeeds.Count == 0)
                return;

            float[] dLow = Dijkstra(nodeCount, adj, lowerSeeds);
            float[] dUp = Dijkstra(nodeCount, adj, upperSeeds);

            // 4. Compute the 4 orthogonal viseme blendshape deltas in mesh-local space.
            var deltaOpen = new Vector3[vCount];
            var deltaWide = new Vector3[vCount];
            var deltaRound = new Vector3[vCount];
            var deltaClosed = new Vector3[vCount];

            Quaternion jawOpenRot = Quaternion.AngleAxis(15.5f, right);

            for (int i = 0; i < vCount; i++)
            {
                int node = vertToNode[i];
                if (node < 0) continue;

                Vector3 rfu = roiRFU[i];
                float r = rfu.x;
                float f = rfu.y;
                float u = rfu.z;
                float absR = Mathf.Abs(r);
                float du = u - m.SlitU;

                // Hard upper-face guard: never deform nose, nostrils, cheeks above lip, or eyes.
                if (du > 0.021f * s)
                    continue;

                float dl = dLow[node];
                float dp = dUp[node];
                if (dl > 10f && dp > 10f) continue;

                float lowerFrac = dp / (dl + dp + 1e-6f);
                float lowerMask = SmoothStep(0.32f, 0.68f, lowerFrac);
                float upperMask = 1f - lowerMask;

                // Spatial envelopes:
                // - jawEnv: lower lip, chin, inner lower mouth, softening smoothly into lower cheeks & under-chin.
                float jawR = 1f - SmoothStep(0.026f * s, 0.064f * s, absR);
                float jawDown = 1f - SmoothStep(0.036f * s, 0.066f * s, -du);
                float jawUp = 1f - SmoothStep(0.003f * s, 0.014f * s, du);
                float jawFront = SmoothStep(m.TeethFrontF - 0.060f * s, m.TeethFrontF - 0.018f * s, f);
                float jawEnv = jawR * jawDown * jawUp * jawFront;

                // - lipEnv: concentrated around the lips & mouth corners for wide/round/closed articulation.
                float lipR = 1f - SmoothStep(0.020f * s, 0.044f * s, absR);
                float lipU = 1f - SmoothStep(0.008f * s, 0.020f * s, Mathf.Abs(du));
                float lipFront = SmoothStep(m.TeethFrontF - 0.028f * s, m.TeethFrontF - 0.004f * s, f);
                float lipEnv = lipR * lipU * lipFront;

                // Center-peaked bell along lip width (1 at center, 0 past corners).
                float centerBell = 1f - SmoothStep(0.005f * s, 0.032f * s, absR);
                // Corner-peaked ring (0 at center, peaks near mouth corners ~0.024m, fades into cheeks).
                float cornerRing = SmoothStep(0.004f * s, 0.022f * s, absR) * (1f - SmoothStep(0.026f * s, 0.045f * s, absR)) * lipU * lipFront;
                float signR = r >= 0f ? 1f : -1f;

                // --- Shape 0: LipSync_Open (Jaw Open / AA) ---
                Vector3 wOpen = Vector3.zero;
                float wJaw = lowerMask * jawEnv;
                if (wJaw > 0.0001f)
                {
                    Vector3 rel = bodyWorld[i] - m.JawPivotWorld;
                    Vector3 rotated = jawOpenRot * rel;
                    wOpen += (rotated - rel) * wJaw;
                }
                // Subtle upper-lip lift on wide open vowels so upper front teeth show naturally.
                float wUpperLift = upperMask * lipEnv * centerBell;
                if (wUpperLift > 0.0001f)
                    wOpen += up * (0.0022f * s * wUpperLift) + forward * (0.0010f * s * wUpperLift);
                // Very slight corner pull-in so wide open mouth stays a natural oval.
                if (cornerRing > 0.0001f)
                    wOpen += right * (-signR * 0.0018f * s * cornerRing);

                // --- Shape 1: LipSync_Wide (EE / IH / S) ---
                Vector3 wWide = Vector3.zero;
                if (cornerRing > 0.0001f)
                {
                    wWide += right * (signR * 0.0058f * s * cornerRing)
                           + forward * (-0.0020f * s * cornerRing)
                           + up * (0.0012f * s * cornerRing);
                }
                // Narrow crisp vertical parting between lips.
                float wWidePart = lipEnv * centerBell;
                if (wWidePart > 0.0001f)
                {
                    wWide += up * (-0.0042f * s * lowerMask * wWidePart + 0.0018f * s * upperMask * wWidePart);
                }

                // --- Shape 2: LipSync_Round (OO / OH / W / SH) ---
                Vector3 wRound = Vector3.zero;
                if (cornerRing > 0.0001f)
                {
                    wRound += right * (-signR * 0.0068f * s * cornerRing)
                            + forward * (0.0022f * s * cornerRing);
                }
                float wPurse = lipEnv * centerBell;
                if (wPurse > 0.0001f)
                {
                    wRound += forward * (0.0058f * s * wPurse)
                            + up * (-0.0052f * s * lowerMask * wPurse + 0.0020f * s * upperMask * wPurse);
                }

                // --- Shape 3: LipSync_Closed (M / B / P / F / V) ---
                Vector3 wClosed = Vector3.zero;
                float wPress = lipEnv * centerBell;
                if (wPress > 0.0001f)
                {
                    wClosed += up * (0.0024f * s * lowerMask * wPress - 0.0020f * s * upperMask * wPress)
                             + forward * (-0.0026f * s * wPress);
                }

                deltaOpen[i] = worldToBody.MultiplyVector(wOpen);
                deltaWide[i] = worldToBody.MultiplyVector(wWide);
                deltaRound[i] = worldToBody.MultiplyVector(wRound);
                deltaClosed[i] = worldToBody.MultiplyVector(wClosed);
            }

            // 5. Clone the mesh, preserve existing MakeHuman macrodetail weights, and attach the 4 shapes.
            Mesh clone = CloneAndPreserveWeights(smr, out float[] existingWeights);
            bodyOpenIdx = clone.blendShapeCount;
            clone.AddBlendShapeFrame(ShapeOpen, 100f, deltaOpen, null, null);
            bodyWideIdx = clone.blendShapeCount;
            clone.AddBlendShapeFrame(ShapeWide, 100f, deltaWide, null, null);
            bodyRoundIdx = clone.blendShapeCount;
            clone.AddBlendShapeFrame(ShapeRound, 100f, deltaRound, null, null);
            bodyClosedIdx = clone.blendShapeCount;
            clone.AddBlendShapeFrame(ShapeClosed, 100f, deltaClosed, null, null);

            AssignClonedMesh(smr, clone, existingWeights);
        }

        void BuildTeethBlendShape(SkinnedMeshRenderer smr, Matrix4x4 teethToWorld, Vector3 right, Vector3 up, MouthMetrics m)
        {
            Mesh src = smr.sharedMesh;
            Vector3[] verts = src.vertices;
            Matrix4x4 worldToTeeth = teethToWorld.inverse;
            var deltaOpen = new Vector3[verts.Length];
            Quaternion jawRot = Quaternion.AngleAxis(14.0f, right);
            float band = 0.003f * m.Scale;

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 w = teethToWorld.MultiplyPoint3x4(verts[i]);
                float u = Vector3.Dot(w - m.Origin, up);
                // Lower teeth & lower gums sit below teethMidU (u < 0); upper teeth stay fixed.
                float lowerWeight = 1f - SmoothStep(-band, band, u);
                if (lowerWeight <= 0.0001f)
                    continue;
                Vector3 rel = w - m.JawPivotWorld;
                Vector3 wDelta = (jawRot * rel - rel) * lowerWeight;
                deltaOpen[i] = worldToTeeth.MultiplyVector(wDelta);
            }

            Mesh clone = CloneAndPreserveWeights(smr, out float[] existingWeights);
            teethOpenIdx = clone.blendShapeCount;
            clone.AddBlendShapeFrame(ShapeOpen, 100f, deltaOpen, null, null);
            AssignClonedMesh(smr, clone, existingWeights);
        }

        void BuildTongueBlendShape(SkinnedMeshRenderer smr, Matrix4x4 tongueToWorld, Vector3 right, MouthMetrics m)
        {
            Mesh src = smr.sharedMesh;
            Vector3[] verts = src.vertices;
            Matrix4x4 worldToTongue = tongueToWorld.inverse;
            var deltaOpen = new Vector3[verts.Length];
            Quaternion jawRot = Quaternion.AngleAxis(10.5f, right);

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 w = tongueToWorld.MultiplyPoint3x4(verts[i]);
                Vector3 rel = w - m.JawPivotWorld;
                deltaOpen[i] = worldToTongue.MultiplyVector(jawRot * rel - rel);
            }

            Mesh clone = CloneAndPreserveWeights(smr, out float[] existingWeights);
            tongueOpenIdx = clone.blendShapeCount;
            clone.AddBlendShapeFrame(ShapeOpen, 100f, deltaOpen, null, null);
            AssignClonedMesh(smr, clone, existingWeights);
        }

        Mesh CloneAndPreserveWeights(SkinnedMeshRenderer smr, out float[] existingWeights)
        {
            Mesh src = smr.sharedMesh;
            existingWeights = new float[src.blendShapeCount];
            for (int i = 0; i < existingWeights.Length; i++)
                existingWeights[i] = smr.GetBlendShapeWeight(i);
            Mesh clone = UnityEngine.Object.Instantiate(src);
            clone.name = src.name + " (LipSync)";
            ownedMeshes.Add(clone);
            return clone;
        }

        static void AssignClonedMesh(SkinnedMeshRenderer smr, Mesh clone, float[] existingWeights)
        {
            smr.sharedMesh = clone;
            for (int i = 0; i < existingWeights.Length; i++)
                smr.SetBlendShapeWeight(i, existingWeights[i]);
        }

        static Vector3[] EvaluateMorphedLocalVertices(SkinnedMeshRenderer smr)
        {
            Mesh mesh = smr.sharedMesh;
            Vector3[] verts = mesh.vertices;
            int bsCount = mesh.blendShapeCount;
            if (bsCount == 0)
                return verts;

            var deltaV = new Vector3[verts.Length];
            for (int b = 0; b < bsCount; b++)
            {
                float weight = smr.GetBlendShapeWeight(b);
                if (Mathf.Abs(weight) < 0.001f)
                    continue;
                int frameCount = mesh.GetBlendShapeFrameCount(b);
                if (frameCount <= 0)
                    continue;
                float frameWeight = mesh.GetBlendShapeFrameWeight(b, frameCount - 1);
                if (Mathf.Abs(frameWeight) < 0.0001f)
                    continue;
                float scale = weight / frameWeight;
                mesh.GetBlendShapeFrameVertices(b, frameCount - 1, deltaV, null, null);
                for (int i = 0; i < verts.Length; i++)
                    verts[i] += deltaV[i] * scale;
            }
            return verts;
        }

        static bool TryGetHeadMatrix(SkinnedMeshRenderer smr, Transform headBone, out Matrix4x4 meshToWorld)
        {
            meshToWorld = Matrix4x4.identity;
            Transform[] bones = smr.bones;
            Matrix4x4[] bindposes = smr.sharedMesh.bindposes;
            if (bones == null || bindposes == null)
                return false;
            int len = Mathf.Min(bones.Length, bindposes.Length);
            for (int i = 0; i < len; i++)
            {
                if (bones[i] == headBone)
                {
                    meshToWorld = headBone.localToWorldMatrix * bindposes[i];
                    return true;
                }
            }
            return false;
        }

        static long QuantizeKey(Vector3 p)
        {
            long x = (long)Mathf.RoundToInt(p.x * 10000f) + 1000000L;
            long y = (long)Mathf.RoundToInt(p.y * 10000f) + 1000000L;
            long z = (long)Mathf.RoundToInt(p.z * 10000f) + 1000000L;
            return (x << 42) ^ (y << 21) ^ z;
        }

        static void AddEdge(List<(int to, float cost)>[] adj, List<Vector3> pos, int a, int b)
        {
            if (a == b) return;
            float d = Vector3.Distance(pos[a], pos[b]);
            adj[a].Add((b, d));
            adj[b].Add((a, d));
        }

        static float[] Dijkstra(int count, List<(int to, float cost)>[] adj, List<int> seeds)
        {
            var dist = new float[count];
            for (int i = 0; i < count; i++) dist[i] = 1e9f;

            // Simple binary min-heap (C# 9 compatible, zero allocations beyond arrays).
            var heapNode = new int[count * 4 + 16];
            var heapDist = new float[count * 4 + 16];
            int heapSize = 0;

            void Push(int node, float d)
            {
                if (heapSize >= heapNode.Length)
                {
                    Array.Resize(ref heapNode, heapNode.Length * 2);
                    Array.Resize(ref heapDist, heapDist.Length * 2);
                }
                int idx = heapSize++;
                heapNode[idx] = node;
                heapDist[idx] = d;
                while (idx > 0)
                {
                    int parent = (idx - 1) >> 1;
                    if (heapDist[parent] <= heapDist[idx]) break;
                    (heapNode[parent], heapNode[idx]) = (heapNode[idx], heapNode[parent]);
                    (heapDist[parent], heapDist[idx]) = (heapDist[idx], heapDist[parent]);
                    idx = parent;
                }
            }

            void Pop(out int node, out float d)
            {
                node = heapNode[0];
                d = heapDist[0];
                heapSize--;
                if (heapSize == 0) return;
                heapNode[0] = heapNode[heapSize];
                heapDist[0] = heapDist[heapSize];
                int idx = 0;
                while (true)
                {
                    int l = idx * 2 + 1;
                    int r = l + 1;
                    int smallest = idx;
                    if (l < heapSize && heapDist[l] < heapDist[smallest]) smallest = l;
                    if (r < heapSize && heapDist[r] < heapDist[smallest]) smallest = r;
                    if (smallest == idx) break;
                    (heapNode[idx], heapNode[smallest]) = (heapNode[smallest], heapNode[idx]);
                    (heapDist[idx], heapDist[smallest]) = (heapDist[smallest], heapDist[idx]);
                    idx = smallest;
                }
            }

            for (int i = 0; i < seeds.Count; i++)
            {
                int s = seeds[i];
                if (dist[s] > 0f)
                {
                    dist[s] = 0f;
                    Push(s, 0f);
                }
            }

            while (heapSize > 0)
            {
                Pop(out int u, out float d);
                if (d > dist[u]) continue;
                List<(int to, float cost)> neighbors = adj[u];
                for (int i = 0; i < neighbors.Count; i++)
                {
                    int nb = neighbors[i].to;
                    float nd = d + neighbors[i].cost;
                    if (nd < dist[nb])
                    {
                        dist[nb] = nd;
                        Push(nb, nd);
                    }
                }
            }
            return dist;
        }

        static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
