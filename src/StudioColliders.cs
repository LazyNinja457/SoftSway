using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ExtensibleSaveFormat;
using KKAPI.Studio.SaveLoad;
using KKAPI.Utilities;
using Studio;
using UnityEngine;

namespace SoftSway
{
    public enum ColliderShape { Box = 0, Sphere = 1, Capsule = 2, Fitted = 3 }

    /// <summary>
    /// Studio items the user marked as Soft Sway colliders. The shape is fitted once to the item's
    /// meshes (in the item's own space), then follows the item every frame, so moved, rotated,
    /// scaled and animated items keep working. Saved in the scene.
    /// </summary>
    internal static class StudioColliders
    {
        internal sealed class Entry
        {
            public OCIItem Oci;
            public ColliderShape Shape;
            public float Size = 1f;        // 0.5 .. 1.5
            public Vector3 LocalCenter;
            public Vector3 LocalExtents;   // half size in the item's root space
            // Fitted to the actual vertices (root space): capsule along the longest axis, and a sphere.
            public Vector3 LocalCapA, LocalCapB;
            public float LocalCapR, LocalSphereR;
            // Fitted: a chain of capsules along the item, each as thick as the item really is there.
            public Vector3[] SegA = new Vector3[0], SegB = new Vector3[0];
            public float[] SegR = new float[0];
            // Press (default): dents straight in like a hand. Insert: the skin opens around it (mouth).
            public bool Insert;
        }

        public const int MaxBoxes = 8;
        public const int MaxCapsules = 64;

        internal static readonly List<Entry> Entries = new List<Entry>();

        // World-space shapes, rebuilt at most once per frame and shared by every character.
        internal static readonly Matrix4x4[] BoxWorldToLocal = new Matrix4x4[MaxBoxes];
        internal static readonly Vector3[] BoxHalf = new Vector3[MaxBoxes];
        internal static readonly Vector3[] BoxCenter = new Vector3[MaxBoxes];
        internal static readonly float[] BoxRadius = new float[MaxBoxes]; // bounding sphere
        internal static int BoxCount;

        internal static readonly Vector3[] CapA = new Vector3[MaxCapsules];
        internal static readonly Vector3[] CapB = new Vector3[MaxCapsules];
        internal static readonly float[] CapR = new float[MaxCapsules];
        internal static readonly bool[] CapInsert = new bool[MaxCapsules];
        internal static int CapCount;

        private static int _builtFrame = -1;

        public static Entry Find(OCIItem oci)
        {
            for (int i = 0; i < Entries.Count; i++)
                if (Entries[i].Oci == oci) return Entries[i];
            return null;
        }

        /// <summary>Pick the shape that suits the item: long -> Capsule, roundish -> Sphere, else Box.</summary>
        public static ColliderShape AutoShape(Entry e)
        {
            Vector3 x = e.LocalExtents;
            float a = Mathf.Max(x.x, Mathf.Max(x.y, x.z)), c = Mathf.Min(x.x, Mathf.Min(x.y, x.z));
            float b = x.x + x.y + x.z - a - c;
            if (c < b * 0.25f && a > c * 4f) return ColliderShape.Box; // flat: beds, floors, tables
            if (a < c * 1.35f) return ColliderShape.Sphere;
            return ColliderShape.Fitted;
        }

        /// <summary>Mark an item as a collider with an automatically chosen shape.</summary>
        public static Entry AddAuto(OCIItem oci)
        {
            Entry e = Add(oci, ColliderShape.Box);
            e.Shape = AutoShape(e);
            return e;
        }

        public static Entry Add(OCIItem oci, ColliderShape shape)
        {
            Entry e = Find(oci);
            if (e == null)
            {
                e = new Entry { Oci = oci };
                Entries.Add(e);
            }
            e.Shape = shape;
            Fit(e);
            return e;
        }

        public static void Remove(OCIItem oci)
        {
            for (int i = Entries.Count - 1; i >= 0; i--)
                if (Entries[i].Oci == oci) Entries.RemoveAt(i);
        }

        /// <summary>
        /// Fit the shapes to the item's real vertices (in the item's root space): a box around them,
        /// a capsule along the longest axis whose radius covers most of the surface, and a sphere.
        /// </summary>
        public static void Fit(Entry e)
        {
            GameObject go = e.Oci == null ? null : e.Oci.objectItem;
            if (go == null) return;
            Transform root = go.transform;
            var pts = new List<Vector3>();
            var tmp = new List<Vector3>();

            foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>(true))
                AddVertices(root, mf.transform, mf.sharedMesh, pts, tmp);
            foreach (SkinnedMeshRenderer sk in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                AddVertices(root, sk.transform, sk.sharedMesh, pts, tmp);

            if (pts.Count == 0)
            {
                e.LocalCenter = Vector3.zero;
                e.LocalExtents = new Vector3(0.05f, 0.05f, 0.05f);
                e.LocalCapA = e.LocalCapB = Vector3.zero;
                e.LocalCapR = e.LocalSphereR = 0.05f;
                return;
            }

            Vector3 min = pts[0], max = pts[0];
            for (int i = 1; i < pts.Count; i++) { min = Vector3.Min(min, pts[i]); max = Vector3.Max(max, pts[i]); }
            Vector3 center = (min + max) * 0.5f, ext = (max - min) * 0.5f;
            e.LocalCenter = center;
            e.LocalExtents = ext;

            // capsule: radius = 85th percentile distance from the long axis, ends from the vertex spread
            int axis = ext.x >= ext.y && ext.x >= ext.z ? 0 : ext.y >= ext.z ? 1 : 2;
            Vector3 dir = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
            var radial = new float[pts.Count];
            var round = new float[pts.Count];
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 d = pts[i] - center;
                float along = Vector3.Dot(d, dir);
                if (along < lo) lo = along;
                if (along > hi) hi = along;
                radial[i] = (d - dir * along).magnitude;
                round[i] = d.magnitude;
            }
            System.Array.Sort(radial);
            System.Array.Sort(round);
            float r = Mathf.Max(radial[(int)(radial.Length * 0.85f)], 0.005f);
            float a = lo + r, b = hi - r;
            if (a > b) a = b = (lo + hi) * 0.5f;
            e.LocalCapA = center + dir * a;
            e.LocalCapB = center + dir * b;
            e.LocalCapR = r;
            e.LocalSphereR = Mathf.Max(round[(int)(round.Length * 0.8f)], 0.005f);
            FitProfile(e, pts, center, dir, lo, hi, r);
        }

        /// <summary>Slice the item along its long axis; one capsule per slice, centred on that slice's
        /// vertices, as thick as the item is there (85th percentile), so a shaft is thin and its base round.</summary>
        private static void FitProfile(Entry e, List<Vector3> pts, Vector3 center, Vector3 dir, float lo, float hi, float avgR)
        {
            float len = hi - lo;
            int n = Mathf.Clamp(Mathf.RoundToInt(len / Mathf.Max(avgR * 1.2f, 1e-4f)), 1, 8);
            float step = len / n;
            var sa = new List<Vector3>(); var sb = new List<Vector3>(); var sr = new List<float>();
            var radial = new List<float>();
            for (int s = 0; s < n; s++)
            {
                float a0 = lo + step * s, a1 = a0 + step;
                Vector3 sum = Vector3.zero; int cnt = 0;
                for (int i = 0; i < pts.Count; i++)
                {
                    float al = Vector3.Dot(pts[i] - center, dir);
                    if (al < a0 || al > a1) continue;
                    sum += pts[i] - dir * al; cnt++;
                }
                if (cnt < 3) continue;
                Vector3 axisPt = sum / cnt;   // the item's centre line in this slice (follows bends)
                radial.Clear();
                for (int i = 0; i < pts.Count; i++)
                {
                    float al = Vector3.Dot(pts[i] - center, dir);
                    if (al < a0 || al > a1) continue;
                    Vector3 d = pts[i] - dir * al - axisPt;
                    radial.Add(d.magnitude);
                }
                radial.Sort();
                float r = Mathf.Max(radial[(int)(radial.Count * 0.85f)], 0.003f);
                float mid = (a0 + a1) * 0.5f;
                float ea = s == 0 ? Mathf.Min(mid, a0 + r) : a0, eb = s == n - 1 ? Mathf.Max(mid, a1 - r) : a1;
                sa.Add(axisPt + dir * ea); sb.Add(axisPt + dir * eb); sr.Add(r);
            }
            e.SegA = sa.ToArray(); e.SegB = sb.ToArray(); e.SegR = sr.ToArray();
        }

        private static void AddVertices(Transform root, Transform t, Mesh mesh, List<Vector3> pts, List<Vector3> tmp)
        {
            if (mesh == null || !mesh.isReadable) return;
            tmp.Clear();
            mesh.GetVertices(tmp);
            for (int i = 0; i < tmp.Count; i++) pts.Add(root.InverseTransformPoint(t.TransformPoint(tmp[i])));
        }

        /// <summary>World shapes for this frame. Allocation-free; cheap to call from every character.</summary>
        public static void BuildFrame()
        {
            if (_builtFrame == Time.frameCount) return;
            _builtFrame = Time.frameCount;
            BoxCount = 0;
            CapCount = 0;

            for (int i = 0; i < Entries.Count; i++)
            {
                Entry e = Entries[i];
                if (e.Oci == null || e.Oci.objectItem == null || !e.Oci.visible || !e.Oci.objectItem.activeInHierarchy) continue;
                Transform root = e.Oci.objectItem.transform;
                Vector3 s = root.lossyScale;
                var half = new Vector3(Mathf.Abs(e.LocalExtents.x * s.x), Mathf.Abs(e.LocalExtents.y * s.y), Mathf.Abs(e.LocalExtents.z * s.z)) * e.Size;
                Vector3 center = root.TransformPoint(e.LocalCenter);
                Quaternion rot = root.rotation;

                if (e.Shape == ColliderShape.Box)
                {
                    if (BoxCount >= MaxBoxes) continue;
                    BoxWorldToLocal[BoxCount] = Matrix4x4.TRS(center, rot, Vector3.one).inverse;
                    BoxHalf[BoxCount] = half;
                    BoxCenter[BoxCount] = center;
                    BoxRadius[BoxCount] = half.magnitude;
                    BoxCount++;
                }
                else if (e.Shape == ColliderShape.Fitted && e.SegR.Length > 0)
                {
                    float avgScale = (Mathf.Abs(s.x) + Mathf.Abs(s.y) + Mathf.Abs(s.z)) / 3f * e.Size;
                    for (int j = 0; j < e.SegR.Length && CapCount < MaxCapsules; j++)
                    {
                        CapA[CapCount] = root.TransformPoint(e.SegA[j]);
                        CapB[CapCount] = root.TransformPoint(e.SegB[j]);
                        CapR[CapCount] = e.SegR[j] * avgScale;
                        CapInsert[CapCount] = e.Insert;
                        CapCount++;
                    }
                }
                else
                {
                    if (CapCount >= MaxCapsules) continue;
                    CapInsert[CapCount] = e.Insert;
                    float avgScale = (Mathf.Abs(s.x) + Mathf.Abs(s.y) + Mathf.Abs(s.z)) / 3f * e.Size;
                    if (e.Shape == ColliderShape.Sphere && e.LocalSphereR > 0f)
                    {
                        CapA[CapCount] = center;
                        CapB[CapCount] = center;
                        CapR[CapCount] = e.LocalSphereR * avgScale;
                    }
                    else if (e.Shape == ColliderShape.Capsule && e.LocalCapR > 0f)
                    {
                        // Size scales the thickness; the ends stay on the item.
                        CapA[CapCount] = root.TransformPoint(e.LocalCapA);
                        CapB[CapCount] = root.TransformPoint(e.LocalCapB);
                        CapR[CapCount] = e.LocalCapR * avgScale;
                    }
                    else
                    {
                        // Capsule along the longest axis, radius from the other two.
                        int axis = half.x >= half.y && half.x >= half.z ? 0 : half.y >= half.z ? 1 : 2;
                        float len = axis == 0 ? half.x : axis == 1 ? half.y : half.z;
                        float r = axis == 0 ? (half.y + half.z) * 0.5f : axis == 1 ? (half.x + half.z) * 0.5f : (half.x + half.y) * 0.5f;
                        Vector3 dir = rot * (axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward);
                        float l = Mathf.Max(0f, len - r);
                        CapA[CapCount] = center - dir * l;
                        CapB[CapCount] = center + dir * l;
                        CapR[CapCount] = r;
                    }
                    CapCount++;
                }
            }
        }

        // ------------------------------------------------------------------ scene save / load

        internal static string Serialize()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < Entries.Count; i++)
            {
                Entry e = Entries[i];
                if (e.Oci == null || e.Oci.objectInfo == null) continue;
                sb.Append(e.Oci.objectInfo.dicKey).Append(',').Append((int)e.Shape).Append(',')
                  .Append(e.Size.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(e.Insert ? 1 : 0).Append(';');
            }
            return sb.ToString();
        }

        internal static void Deserialize(string text, ReadOnlyDictionary<int, ObjectCtrlInfo> items)
        {
            if (string.IsNullOrEmpty(text) || items == null) return;
            foreach (string part in text.Split(';'))
            {
                string[] f = part.Split(',');
                int key, shape;
                float size;
                if (f.Length < 3 || !int.TryParse(f[0], out key) || !int.TryParse(f[1], out shape) ||
                    !float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out size)) continue;
                ObjectCtrlInfo oci;
                if (!items.TryGetValue(key, out oci)) continue;
                var item = oci as OCIItem;
                if (item == null) continue;
                Entry e = Add(item, (ColliderShape)Mathf.Clamp(shape, 0, 3));
                e.Size = Mathf.Clamp(size, 0.5f, 1.5f);
                e.Insert = f.Length > 3 && f[3] == "1";
            }
        }
    }

    /// <summary>Stores the collider list inside Studio scenes.</summary>
    internal sealed class StudioCollidersSceneController : SceneCustomFunctionController
    {
        private const string Key = "colliders";

        protected override void OnSceneSave()
        {
            string text = StudioColliders.Serialize();
            if (text.Length == 0)
            {
                SetExtendedData(null);
                return;
            }
            var data = new PluginData { version = 1 };
            data.data[Key] = text;
            SetExtendedData(data);
        }

        protected override void OnSceneLoad(SceneOperationKind operation, ReadOnlyDictionary<int, ObjectCtrlInfo> loadedItems)
        {
            if (operation != SceneOperationKind.Import) StudioColliders.Entries.Clear();
            if (operation == SceneOperationKind.Clear) return;
            PluginData data = GetExtendedData();
            object text;
            if (data == null || data.data == null || !data.data.TryGetValue(Key, out text)) return;
            try { StudioColliders.Deserialize(text as string, loadedItems); }
            catch (Exception e) { SoftSwayPlugin.Log.LogWarning("Could not read Soft Sway colliders: " + e.Message); }
        }

        protected override void OnObjectsCopied(ReadOnlyDictionary<int, ObjectCtrlInfo> copiedItems)
        {
            // copiedItems: original object's key -> the new copy.
            var add = new List<KeyValuePair<OCIItem, StudioColliders.Entry>>();
            foreach (KeyValuePair<int, ObjectCtrlInfo> kv in copiedItems)
            {
                var copy = kv.Value as OCIItem;
                if (copy == null) continue;
                for (int i = 0; i < StudioColliders.Entries.Count; i++)
                {
                    StudioColliders.Entry e = StudioColliders.Entries[i];
                    if (e.Oci != null && e.Oci.objectInfo != null && e.Oci.objectInfo.dicKey == kv.Key)
                        add.Add(new KeyValuePair<OCIItem, StudioColliders.Entry>(copy, e));
                }
            }
            foreach (KeyValuePair<OCIItem, StudioColliders.Entry> a in add)
            {
                StudioColliders.Entry made = StudioColliders.Add(a.Key, a.Value.Shape);
                made.Size = a.Value.Size;
                made.Insert = a.Value.Insert;
            }
        }

        protected override void OnObjectDeleted(ObjectCtrlInfo objectCtrlInfo)
        {
            var item = objectCtrlInfo as OCIItem;
            if (item != null) StudioColliders.Remove(item);
        }
    }
}
