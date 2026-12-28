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
    public enum ColliderShape { Box = 0, Sphere = 1, Capsule = 2 }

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
        }

        public const int MaxBoxes = 8;
        public const int MaxCapsules = 16;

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
        internal static int CapCount;

        private static int _builtFrame = -1;

        public static Entry Find(OCIItem oci)
        {
            for (int i = 0; i < Entries.Count; i++)
                if (Entries[i].Oci == oci) return Entries[i];
            return null;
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

        /// <summary>Fit an axis-aligned box (in the item's root space) around all of its meshes.</summary>
        public static void Fit(Entry e)
        {
            GameObject go = e.Oci == null ? null : e.Oci.objectItem;
            if (go == null) return;
            Transform root = go.transform;
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;

            foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>(true))
                if (mf.sharedMesh != null) Encapsulate(root, mf.transform, mf.sharedMesh.bounds, ref min, ref max, ref any);
            foreach (SkinnedMeshRenderer sk in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (sk.sharedMesh != null) Encapsulate(root, sk.transform, sk.sharedMesh.bounds, ref min, ref max, ref any);

            if (!any)
            {
                min = new Vector3(-0.05f, -0.05f, -0.05f);
                max = -min;
            }
            e.LocalCenter = (min + max) * 0.5f;
            e.LocalExtents = (max - min) * 0.5f;
        }

        private static void Encapsulate(Transform root, Transform t, Bounds b, ref Vector3 min, ref Vector3 max, ref bool any)
        {
            Vector3 c = b.center, x = b.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3(c.x + ((i & 1) == 0 ? -x.x : x.x), c.y + ((i & 2) == 0 ? -x.y : x.y), c.z + ((i & 4) == 0 ? -x.z : x.z));
                Vector3 p = root.InverseTransformPoint(t.TransformPoint(corner));
                if (!any) { min = p; max = p; any = true; continue; }
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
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
                else
                {
                    if (CapCount >= MaxCapsules) continue;
                    if (e.Shape == ColliderShape.Sphere)
                    {
                        CapA[CapCount] = center;
                        CapB[CapCount] = center;
                        CapR[CapCount] = (half.x + half.y + half.z) / 3f;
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
                  .Append(e.Size.ToString("R", CultureInfo.InvariantCulture)).Append(';');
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
                Entry e = Add(item, (ColliderShape)Mathf.Clamp(shape, 0, 2));
                e.Size = Mathf.Clamp(size, 0.5f, 1.5f);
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
                StudioColliders.Add(a.Key, a.Value.Shape).Size = a.Value.Size;
        }

        protected override void OnObjectDeleted(ObjectCtrlInfo objectCtrlInfo)
        {
            var item = objectCtrlInfo as OCIItem;
            if (item != null) StudioColliders.Remove(item);
        }
    }
}
