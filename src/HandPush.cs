using System.Collections.Generic;
using UnityEngine;

namespace SoftSway
{
    /// <summary>
    /// "Hands push breasts & butt": a small DynamicBoneCollider sphere on every finger joint, fingertip and
    /// palm of every character, added to the breast and butt jiggle bones (DynamicBone_Ver02) of each character
    /// that has the option on. A hand pressing the breast then shoves the whole breast aside and it springs
    /// back, the way a collider item constrained to a hand does in Studio, but automatic.
    /// Only our own colliders are ever added to or removed from the game's lists, so turning it off leaves
    /// each list exactly as the game made it.
    /// </summary>
    internal sealed class HandPush
    {
        private static readonly string[] Fingers = { "thumb", "index", "middle", "ring", "little" };
        // world radius at a default-size character (torso 0.298); scaled by body size and Push strength
        private const float RefTorso = 0.298f, JointR = 0.011f, TipR = 0.010f, PalmR = 0.032f;
        private const string ObjName = "SoftSway_HandPush";

        private readonly ChaControl _cha;
        private DynamicBoneCollider[] _cols;
        private float[] _baseR;
        private Transform _bodyRoot;

        /// <summary>Instance ids of every collider Soft Sway made (they stay valid after the object is destroyed).</summary>
        private static readonly HashSet<int> Ours = new HashSet<int>();
        private static int _syncedFrame = -1;
        private static readonly ChaInfo.DynamicBoneKind[] Chains =
        {
            ChaInfo.DynamicBoneKind.BreastL, ChaInfo.DynamicBoneKind.BreastR,
            ChaInfo.DynamicBoneKind.HipL, ChaInfo.DynamicBoneKind.HipR,
        };

        public HandPush(ChaControl cha) { _cha = cha; }

        private bool Built
        {
            get
            {
                if (_cols == null || _cha == null || _cha.objBodyBone == null || _bodyRoot != _cha.objBodyBone.transform) return false;
                for (int i = 0; i < _cols.Length; i++) if (_cols[i] == null) return false; // bones rebuilt (card reload)
                return true;
            }
        }

        private void Build()
        {
            Dispose();
            if (_cha == null || _cha.objBodyBone == null) return;
            _bodyRoot = _cha.objBodyBone.transform;
            var cols = new List<DynamicBoneCollider>();
            var radii = new List<float>();
            foreach (string side in new[] { "_L", "_R" })
            {
                foreach (string f in Fingers)
                {
                    Transform j2 = SoftFleshDeformer.FindDeep(_bodyRoot, "cf_j_" + f + "02" + side);
                    Transform j3 = SoftFleshDeformer.FindDeep(_bodyRoot, "cf_j_" + f + "03" + side);
                    if (j2 != null) Add(cols, radii, j2, Vector3.zero, JointR);
                    if (j3 != null) Add(cols, radii, j3, Vector3.zero, JointR);
                    if (j2 != null && j3 != null) // the fingertip, past the last joint
                        Add(cols, radii, j3, j3.InverseTransformPoint(j3.position + (j3.position - j2.position) * 0.7f), TipR);
                }
                Transform hand = SoftFleshDeformer.FindDeep(_bodyRoot, "cf_j_hand" + side);
                Transform knuckle = SoftFleshDeformer.FindDeep(_bodyRoot, "cf_j_middle01" + side);
                if (hand != null && knuckle != null)
                    Add(cols, radii, hand, hand.InverseTransformPoint(Vector3.Lerp(hand.position, knuckle.position, 0.6f)), PalmR);
            }
            _cols = cols.ToArray();
            _baseR = radii.ToArray();
        }

        private static void Add(List<DynamicBoneCollider> cols, List<float> radii, Transform parent, Vector3 local, float r)
        {
            var go = new GameObject(ObjName);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
            go.transform.localRotation = Quaternion.identity;
            DynamicBoneCollider c = go.AddComponent<DynamicBoneCollider>();
            c.m_Center = Vector3.zero;
            c.m_Height = 0f;
            c.m_Bound = DynamicBoneCollider.Bound.Outside;
            c.m_Radius = 0f;
            Ours.Add(c.GetInstanceID());
            cols.Add(c);
            radii.Add(r);
        }

        /// <summary>Size the spheres for this body and Push strength (cheap, no allocation).</summary>
        private void Resize(float torso, float strength)
        {
            float k = torso / RefTorso * strength;
            for (int i = 0; i < _cols.Length; i++)
            {
                Transform t = _cols[i].transform;
                float s = Mathf.Abs(t.lossyScale.x);
                _cols[i].m_Radius = s > 1e-5f ? _baseR[i] * k / s : 0f;
            }
        }

        public void Dispose()
        {
            if (_cols != null)
                for (int i = 0; i < _cols.Length; i++)
                    if (_cols[i] != null) Object.Destroy(_cols[i].gameObject);
            _cols = null;
            _baseR = null;
        }

        private static bool Wants(SoftSwayController c)
        {
            return c != null && c.ChaControl != null && c.Settings != null && c.Settings.Enabled && !KKAPI.Maker.MakerAPI.InsideMaker &&
                   SoftSwayPlugin.MasterSwitch.Value && c.Settings.Flesh.PushEnabled;
        }

        /// <summary>
        /// Once per frame: every visible character's hands get colliders while anyone wants them, and they are
        /// put into (or taken out of) the jiggle bones of the characters that have the option on.
        /// </summary>
        public static void SyncFrame()
        {
            int frame = Time.frameCount;
            if (_syncedFrame == frame) return;
            _syncedFrame = frame;
            List<SoftSwayController> all = SoftSwayController.All;

            bool any = false;
            float strength = 0f;
            for (int i = 0; i < all.Count; i++)
                if (Wants(all[i])) { any = true; if (all[i].Settings.Flesh.PushStrength > strength) strength = all[i].Settings.Flesh.PushStrength; }

            // sources: hands of every visible character
            for (int i = 0; i < all.Count; i++)
            {
                SoftSwayController c = all[i];
                if (c == null || c.Push == null) continue;
                bool source = any && c.ChaControl != null && c.ChaControl.loadEnd && c.ChaControl.visibleAll;
                if (!source) { if (c.Push._cols != null) c.Push.Dispose(); continue; }
                if (!c.Push.Built) c.Push.Build();
                if (c.Push._cols != null)
                {
                    float own = Wants(c) ? c.Settings.Flesh.PushStrength : strength;
                    c.Push.Resize(c.Flesh != null ? c.Flesh.BodyScale : RefTorso, own);
                }
            }

            // targets: this character's breast and butt jiggle bones
            for (int i = 0; i < all.Count; i++)
            {
                SoftSwayController t = all[i];
                if (t == null || t.ChaControl == null) continue;
                bool wants = Wants(t);
                for (int ch = 0; ch < Chains.Length; ch++)
                {
                    DynamicBone_Ver02 bone = NativeChainApplier.GetBone(t.ChaControl, Chains[ch]);
                    if (bone == null) continue;
                    List<DynamicBoneCollider> list = bone.Colliders;
                    if (list == null)
                    {
                        if (!wants) continue;
                        list = bone.Colliders = new List<DynamicBoneCollider>();
                    }
                    // take out ours that are no longer wanted (or were destroyed)
                    for (int k = list.Count - 1; k >= 0; k--)
                    {
                        DynamicBoneCollider col = list[k];
                        if ((object)col == null || !Ours.Contains(col.GetInstanceID())) continue;
                        if (!wants || col == null) list.RemoveAt(k);
                    }
                    if (!wants) continue;
                    for (int s = 0; s < all.Count; s++)
                    {
                        SoftSwayController src = all[s];
                        if (src == null || src.Push == null || src.Push._cols == null) continue;
                        DynamicBoneCollider[] cols = src.Push._cols;
                        for (int k = 0; k < cols.Length; k++)
                            if (cols[k] != null && !list.Contains(cols[k])) list.Add(cols[k]);
                    }
                }
            }
        }

        /// <summary>This character is going away: take its colliders out of everyone's lists and destroy them.</summary>
        public void Remove()
        {
            if (_cols != null)
            {
                List<SoftSwayController> all = SoftSwayController.All;
                for (int i = 0; i < all.Count; i++)
                {
                    SoftSwayController t = all[i];
                    if (t == null || t.ChaControl == null) continue;
                    for (int ch = 0; ch < Chains.Length; ch++)
                    {
                        DynamicBone_Ver02 bone = NativeChainApplier.GetBone(t.ChaControl, Chains[ch]);
                        List<DynamicBoneCollider> list = bone == null ? null : bone.Colliders;
                        if (list == null) continue;
                        for (int k = list.Count - 1; k >= 0; k--)
                            if (System.Array.IndexOf(_cols, list[k]) >= 0) list.RemoveAt(k);
                    }
                }
            }
            Dispose();
            _syncedFrame = -1;
        }
    }
}
