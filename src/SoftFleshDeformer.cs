using System.Collections.Generic;
using UnityEngine;

namespace SoftSway
{
    /// <summary>
    /// Mesh-level soft flesh for one character: Touch / Dent (hands, other bodies, Studio items),
    /// squish and bulge, Face Wobble, Limb Jelly and Impact Ripple.
    ///
    /// Safety rules (see CLAUDE.md):
    ///  - The body / face sharedMesh is cloned per character (MarkDynamic) and the original is put back
    ///    on disable, so characters sharing the base mesh are never affected.
    ///  - Vertices are welded by position, so UV-seam duplicates always move together; open boundary
    ///    edges (the neck seam) are locked to zero with a two-ring soft falloff.
    ///  - Only the skin meshes o_body_a and cf_O_face are touched; eyes, lashes, teeth etc. never are.
    ///  - Face blendshape weights are polled and the rest pose is rebuilt whenever they change.
    ///  - When nothing touches the skin and every spring and dent has settled, it sleeps: no vertex
    ///    loops, no normal work, no mesh upload.
    ///  - Everything is pre-allocated when a mesh is cloned; per-frame code allocates nothing.
    /// </summary>
    internal sealed class SoftFleshDeformer
    {
        internal const int MaxColliders = 192; // capsules in the whole scene considered per frame
        internal const int MaxActive = 64;     // capsules inside one mesh's bounds
        internal const int MaxBoxes = StudioColliders.MaxBoxes;

        // ---- spring groups (weights come from the game's own skin weights for these bones)
        internal const int SpringThighL = 0, SpringThighR = 1, SpringCalfL = 2, SpringCalfR = 3,
                           SpringArmL = 4, SpringArmR = 5, SpringCheekL = 6, SpringCheekR = 7,
                           SpringBelly = 8, SpringButtL = 9, SpringButtR = 10, SpringCount = 11;

        private static readonly string[][] SpringBones =
        {
            new[] { "cf_s_thigh02_L", "cf_s_thigh01_L", "cf_s_thigh03_L" },
            new[] { "cf_s_thigh02_R", "cf_s_thigh01_R", "cf_s_thigh03_R" },
            new[] { "cf_s_leg02_L", "cf_s_leg01_L" },
            new[] { "cf_s_leg02_R", "cf_s_leg01_R" },
            new[] { "cf_s_arm02_L", "cf_s_arm01_L", "cf_s_arm03_L" },
            new[] { "cf_s_arm02_R", "cf_s_arm01_R", "cf_s_arm03_R" },
            new[] { "cf_J_CheekLow_s_L", "cf_J_CheekUp_s_L", "cf_J_CheekUp2_L" },
            new[] { "cf_J_CheekLow_s_R", "cf_J_CheekUp_s_R", "cf_J_CheekUp2_R" },
            new[] { "cf_s_spine01" },
            new[] { "cf_s_siri_L" },
            new[] { "cf_s_siri_R" },
        };

        //                                   thigh        calf         arm          cheek        belly  butt
        private static readonly float[] Freq = { 3.2f, 3.2f, 4.2f, 4.2f, 3.6f, 3.6f, 5.5f, 5.5f, 3.0f, 3.4f, 3.4f };
        private static readonly float[] Ratio = { 0.22f, 0.22f, 0.25f, 0.25f, 0.24f, 0.24f, 0.30f, 0.30f, 0.20f, 0.20f, 0.20f };
        private static readonly float[] MaxLen = // x torso length; about 35% more than 1.1.0 ("a bit stronger")
            { 0.030f, 0.030f, 0.019f, 0.019f, 0.022f, 0.022f, 0.0095f, 0.0095f, 0.026f, 0.024f, 0.024f };

        internal const string BodyMeshName = "o_body_a";
        internal const string FaceMeshName = "cf_O_face";
        private static readonly string[] NeverDeform = { "cf_O_eyeball", "cf_O_eyelash", "cf_O_tooth" };

        // ---- colliders on every character: (bone A, bone B or null, lerp t for hands, radius x torso)
        // Hands: a capsule along every finger segment plus the fingertip and palm, so a grabbing hand
        // presses in along its whole length and the skin bulges up between the fingers.
        private static readonly string[] Fingers = { "thumb", "index", "middle", "ring", "little" };
        private static readonly string[] HandA, HandB;
        private static readonly float[] HandT, HandR;
        private const float FingerR = 0.026f, TipR = 0.028f, PalmR = 0.05f; // x torso length

        static SoftFleshDeformer()
        {
            var a = new List<string>(); var b = new List<string>(); var t = new List<float>(); var r = new List<float>();
            foreach (string side in new[] { "_L", "_R" })
            {
                foreach (string f in Fingers)
                {
                    a.Add("cf_j_" + f + "01" + side); b.Add("cf_j_" + f + "02" + side); t.Add(1f); r.Add(FingerR);
                    a.Add("cf_j_" + f + "02" + side); b.Add("cf_j_" + f + "03" + side); t.Add(1f); r.Add(FingerR);
                    a.Add("cf_j_" + f + "03" + side); b.Add(null); t.Add(0f); r.Add(TipR);
                }
                a.Add("cf_j_hand" + side); b.Add("cf_j_middle01" + side); t.Add(1f); r.Add(PalmR);      // palm, wrist to knuckles
                a.Add("cf_j_index01" + side); b.Add("cf_j_little01" + side); t.Add(1f); r.Add(PalmR * 0.8f); // across the knuckles
            }
            HandA = a.ToArray(); HandB = b.ToArray(); HandT = t.ToArray(); HandR = r.ToArray();
        }

        private static readonly string[] BodyA = { "cf_j_thigh00_L", "cf_j_thigh00_R", "cf_j_leg01_L", "cf_j_leg01_R",
            "cf_d_siri01_L", "cf_d_siri01_R", "cf_j_waist01", "cf_j_spine01", "cf_j_spine02", "cf_j_bust02_L", "cf_j_bust02_R",
            "cf_j_arm00_L", "cf_j_arm00_R", "cf_j_forearm01_L", "cf_j_forearm01_R", "cm_J_dan101_00" };
        private static readonly string[] BodyB = { "cf_j_leg01_L", "cf_j_leg01_R", "cf_j_leg03_L", "cf_j_leg03_R",
            "cf_s_siri_L", "cf_s_siri_R", "cf_j_waist02", "cf_j_spine02", "cf_j_spine03", "cf_j_bust03_L", "cf_j_bust03_R",
            "cf_j_forearm01_L", "cf_j_forearm01_R", "cf_j_hand_L", "cf_j_hand_R", "cm_J_dan109_00" };
        private static readonly float[] BodyR = { 0.14f, 0.14f, 0.085f, 0.085f, 0.12f, 0.12f, 0.19f, 0.17f, 0.16f, 0.075f, 0.075f,
            0.06f, 0.06f, 0.048f, 0.048f, 0.05f };
        private const int DanCollider = 15;
        internal const int KeyStride = 128, BodyKeyOffset = 64;
        internal static int PalmIndexL { get { return 15; } }                 // hand collider index of each palm
        internal static int PalmIndexR { get { return 15 + 17; } }
        internal const int PressKeyBase = 100000, InsertKeyBase = 200000; // Studio item capsules
        internal const float CreaseDepthTorso = 0.012f; // Butt crease 1.0 = fold pulled in by 1.2% of torso (~5 mm) // collider key = owner * stride + index

        // Skin bones whose vertices each body collider is fitted to (so the capsule matches this body).
        private static readonly string[][] BodySkin =
        {
            new[] { "cf_s_thigh01_L", "cf_s_thigh02_L", "cf_s_thigh03_L" }, new[] { "cf_s_thigh01_R", "cf_s_thigh02_R", "cf_s_thigh03_R" },
            new[] { "cf_s_leg01_L", "cf_s_leg02_L" }, new[] { "cf_s_leg01_R", "cf_s_leg02_R" },
            new[] { "cf_s_siri_L" }, new[] { "cf_s_siri_R" },
            new[] { "cf_s_waist01", "cf_s_waist02" }, new[] { "cf_s_spine01" }, new[] { "cf_s_spine02", "cf_s_spine03" },
            new[] { "cf_s_bust01_L", "cf_s_bust02_L", "cf_s_bust03_L" }, new[] { "cf_s_bust01_R", "cf_s_bust02_R", "cf_s_bust03_R" },
            new[] { "cf_s_arm01_L", "cf_s_arm02_L", "cf_s_arm03_L" }, new[] { "cf_s_arm01_R", "cf_s_arm02_R", "cf_s_arm03_R" },
            new[] { "cf_s_forearm01_L", "cf_s_forearm02_L" }, new[] { "cf_s_forearm01_R", "cf_s_forearm02_R" },
            new string[0],
        };
        // ---- self contact: which of her own skin regions each of her own body colliders may press.
        // A part never presses itself or the joint it hangs from (armpit, hip, knee), so it can't dent itself.
        internal const int RThighL = 0, RThighR = 1, RKneeL = 2, RKneeR = 3, RCalfL = 4, RCalfR = 5, RButtL = 6, RButtR = 7,
            RBelly = 8, RChest = 9, RBustL = 10, RBustR = 11, RArmL = 12, RArmR = 13, RForeL = 14, RForeR = 15;
        private static readonly string[][] RegionBones =
        {
            new[] { "cf_s_thigh01_L", "cf_s_thigh02_L" }, new[] { "cf_s_thigh01_R", "cf_s_thigh02_R" },
            new[] { "cf_s_thigh03_L", "cf_s_kneeB_L", "cf_s_leg01_L" }, new[] { "cf_s_thigh03_R", "cf_s_kneeB_R", "cf_s_leg01_R" },
            new[] { "cf_s_leg02_L", "cf_s_leg03_L", "cf_s_leg_L" }, new[] { "cf_s_leg02_R", "cf_s_leg03_R", "cf_s_leg_R" },
            new[] { "cf_s_siri_L" }, new[] { "cf_s_siri_R" },
            new[] { "cf_s_spine01", "cf_s_waist01", "cf_s_waist02" }, new[] { "cf_s_spine02", "cf_s_spine03" },
            new[] { "cf_s_bust00_L", "cf_s_bust01_L", "cf_s_bust02_L", "cf_s_bust03_L", "cf_s_bnip01_L", "cf_s_bnip015_L", "cf_s_bnip02_L", "cf_s_bnip025_L" },
            new[] { "cf_s_bust00_R", "cf_s_bust01_R", "cf_s_bust02_R", "cf_s_bust03_R", "cf_s_bnip01_R", "cf_s_bnip015_R", "cf_s_bnip02_R", "cf_s_bnip025_R" },
            new[] { "cf_s_arm02_L", "cf_s_arm03_L" }, new[] { "cf_s_arm02_R", "cf_s_arm03_R" },
            new[] { "cf_s_forearm01_L", "cf_s_forearm02_L", "cf_s_elbo_L", "cf_s_elboback_L" },
            new[] { "cf_s_forearm01_R", "cf_s_forearm02_R", "cf_s_elbo_R", "cf_s_elboback_R" },
        };
        private static int M(params int[] r) { int m = 0; for (int i = 0; i < r.Length; i++) m |= 1 << r[i]; return m; }
        // indexed like BodyA
        internal static readonly int[] SelfMask =
        {
            M(RThighR, RArmL, RArmR, RForeL, RForeR),                                    // thigh L (not the knees: thick thighs meet there)
            M(RThighL, RArmL, RArmR, RForeL, RForeR),                                    // thigh R
            M(RThighL, RThighR, RKneeR, RCalfR, RButtL, RButtR),                         // calf L (kneeling)
            M(RThighL, RThighR, RKneeL, RCalfL, RButtL, RButtR),                         // calf R
            M(RCalfL, RCalfR),                                                           // butt L (sitting on heels)
            M(RCalfL, RCalfR),                                                           // butt R
            M(RForeL, RForeR),                                                           // waist
            M(RArmL, RArmR, RForeL, RForeR),                                             // belly
            M(RArmL, RArmR, RForeL, RForeR),                                             // chest
            M(RBustR, RArmL, RArmR, RForeL, RForeR),                                     // breast L
            M(RBustL, RArmL, RArmR, RForeL, RForeR),                                     // breast R
            M(RBustL, RBustR, RThighL, RThighR),                                         // upper arm L squeezes the breasts
            M(RBustL, RBustR, RThighL, RThighR),                                         // upper arm R
            M(RBustL, RBustR, RBelly, RChest, RThighL, RThighR, RButtL, RButtR),         // forearm L
            M(RBustL, RBustR, RBelly, RChest, RThighL, RThighR, RButtL, RButtR),         // forearm R
            0,                                                                           // dan: never on its owner
        };

        internal static int RegionOfBone(string name)
        {
            for (int r = 0; r < RegionBones.Length; r++)
                for (int j = 0; j < RegionBones[r].Length; j++)
                    if (name == RegionBones[r][j]) return r;
            return -1;
        }

        private readonly float[] _bodyFit = (float[])BodyR.Clone(); // radius x torso, fitted to this body
        private int _fitAttempts;
        private int _nextFitFrame;

        private readonly ChaControl _cha;
        private readonly FleshSpring[] _springs = new FleshSpring[SpringCount];
        private readonly Transform[] _handA = new Transform[HandA.Length];
        private readonly Transform[] _handB = new Transform[HandA.Length];
        private readonly Transform[] _bodyA = new Transform[BodyA.Length];
        private readonly Transform[] _bodyB = new Transform[BodyA.Length];
        private Transform _hips, _neck, _bust, _butt;

        private FleshMesh _body, _face;
        private int _nextSearchFrame;
        private int _searchesLeft = SearchAttempts;
        private const int SearchAttempts = 4;
        private bool _wake;

        // ---- scene colliders gathered each frame (pre-allocated)
        private readonly Contacts _c = new Contacts();

        public SoftFleshDeformer(ChaControl cha)
        {
            _cha = cha;
            for (int i = 0; i < SpringCount; i++) _springs[i] = new FleshSpring();
            FindBones();
        }

        public bool Active { get { return (_body != null && _body.Deformed) || (_face != null && _face.Deformed); } }
        public int BodyVertexCount { get { return _body == null ? 0 : _body.N; } }
        public int FaceVertexCount { get { return _face == null ? 0 : _face.N; } }
        public bool HasClones { get { return _body != null || _face != null; } }

        // ---- diagnostics shown in the window (and logged by Test dent)
        public int LastColliders { get; private set; }
        public int LastBoxes { get; private set; }
        public FleshMesh Body { get { return _body; } }
        public FleshMesh Face { get { return _face; } }
        public bool Testing { get { return Time.time < _testUntil; } }
        private float _testUntil = -1f;
        private bool _testLogged = true;

        /// <summary>Press a test collider into the left breast for two seconds and log what happened.</summary>
        private bool _diagnose;
        public void Diagnose() { _diagnose = true; _wake = true; }

        public void TestDent()
        {
            _testUntil = Time.time + 2f;
            _testLogged = false;
            _wake = true;
        }

        public string Report()
        {
            return "colliders in scene " + LastColliders + " (+" + LastBoxes + " item boxes) | body: " +
                   (_body == null ? "no mesh" : _body.Report(BodyScale)) + " | face: " + (_face == null ? "no mesh" : _face.Report(BodyScale));
        }

        /// <summary>Torso length (hips to neck) in world units; everything scales with it.</summary>
        public float BodyScale
        {
            get
            {
                if (_hips == null || _neck == null) return 0.5f;
                float d = (_neck.position - _hips.position).magnitude;
                return d > 0.01f ? d : 0.5f;
            }
        }

        /// <summary>Force one full update even if asleep (Timeline scrubbing, slider changes).</summary>
        public void Wake() { _wake = true; }

        /// <summary>Velocity spike on both cheek springs (Timeline "Cheek Impulse").</summary>
        /// <summary>Poke butt / Butt Impulse: wobble the butt flesh too (needs Impact Ripple or Limb Jelly on).</summary>
        public void KickButt(float strength, Vector3 dir)
        {
            Vector3 v = dir * (BodyScale * 0.9f * strength);
            _springs[SpringButtL].Kick(v);
            _springs[SpringButtR].Kick(v * 0.9f);
            _wake = true;
        }

        public void KickCheeks(float strength)
        {
            Vector3 v = (_cha != null ? _cha.transform.up : Vector3.up) * (BodyScale * 1.1f * strength);
            _springs[SpringCheekL].Kick(v);
            _springs[SpringCheekR].Kick(v * 0.85f); // slightly asymmetric reads more natural
            _wake = true;
        }

        /// <summary>Adds this character's colliders (hands, and optionally the body) to a shared list.</summary>
        public void CollectColliders(Contacts c, int owner, bool hands, bool bodies, bool self, bool selfBody = false)
        {
            float scale = BodyScale;
            if (hands)
                for (int i = 0; i < _handA.Length; i++)
                {
                    Transform a = _handA[i];
                    if (a == null) continue;
                    Transform b = _handB[i];
                    Vector3 pa = a.position;
                    Vector3 pb = b == null ? pa : Vector3.LerpUnclamped(pa, b.position, HandT[i]);
                    c.Add(pa, pb, HandR[i] * scale, owner * KeyStride + i, self);
                }
            if (!bodies && !selfBody) return;
            if (_fitAttempts < 3 && Time.frameCount >= _nextFitFrame) FitBodyColliders();
            bool dan = false;
            try { dan = _cha.fileStatus.visibleSonAlways || (_cha.sex == 0 && _cha.fileStatus.visibleSon); }
            catch { }
            for (int i = 0; i < _bodyA.Length; i++)
            {
                Transform a = _bodyA[i];
                if (a == null || (i == DanCollider && !dan)) continue;
                Transform b = _bodyB[i];
                // Against her own skin a collider only reaches as far as her usual proportions, never the
                // fitted size of a very thick part (that would swallow the neighbouring limb).
                float r = selfBody ? Mathf.Min(_bodyFit[i], BodyR[i]) * 0.85f : _bodyFit[i];
                c.Add(a.position, b != null ? b.position : a.position, r * scale, owner * KeyStride + BodyKeyOffset + i, false,
                      selfBody ? i : -1);
            }
        }

        /// <summary>
        /// Size the body capsules from this character's own skin: the average distance of the vertices
        /// around each capsule from its centre line. Runs once per card load (it reads the mesh).
        /// </summary>
        private void FitBodyColliders()
        {
            _fitAttempts++;
            _nextFitFrame = Time.frameCount + 60;
            SkinnedMeshRenderer r = FindRenderer(_cha == null ? null : _cha.objBody, BodyMeshName);
            Mesh mesh = r == null ? null : r.sharedMesh;
            if (mesh == null || !mesh.isReadable) return;
            try
            {
                var verts = new List<Vector3>(mesh.vertexCount);
                mesh.GetVertices(verts);
                BoneWeight[] w = mesh.boneWeights;
                Matrix4x4[] bind = mesh.bindposes;
                Transform[] bones = r.bones;
                if (w == null || w.Length != verts.Count || bones == null) return;

                // which collider each skinning bone belongs to
                var owner = new int[bones.Length];
                var toWorld = new Matrix4x4[bones.Length];
                for (int b = 0; b < bones.Length; b++)
                {
                    owner[b] = -1;
                    if (bones[b] == null || b >= bind.Length) continue;
                    toWorld[b] = bones[b].localToWorldMatrix * bind[b];
                    for (int c = 0; c < BodySkin.Length && owner[b] < 0; c++)
                        for (int j = 0; j < BodySkin[c].Length; j++)
                            if (bones[b].name == BodySkin[c][j]) { owner[b] = c; break; }
                }

                var sum = new double[BodyA.Length];
                var count = new int[BodyA.Length];
                for (int i = 0; i < verts.Count; i++)
                {
                    int dom, second;
                    float share;
                    TopBone(w[i], out dom, out second, out share);
                    if (dom < 0 || dom >= bones.Length || share < 0.6f) continue; // skip joints
                    int c = owner[dom];
                    if (c < 0 || _bodyA[c] == null) continue;
                    Vector3 p = toWorld[dom].MultiplyPoint3x4(verts[i]);
                    Vector3 a = _bodyA[c].position, bb = _bodyB[c] != null ? _bodyB[c].position : a;
                    Vector3 ab = bb - a;
                    float l2 = ab.sqrMagnitude;
                    float t = l2 > 1e-10f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / l2) : 0f;
                    sum[c] += (p - (a + ab * t)).magnitude;
                    count[c]++;
                }

                float scale = BodyScale;
                for (int c = 0; c < BodyA.Length; c++)
                {
                    if (count[c] < 12) continue;
                    float fitted = (float)(sum[c] / count[c]) / scale;
                    _bodyFit[c] = Mathf.Clamp(fitted, BodyR[c] * 0.5f, BodyR[c] * 2.5f);
                }
                _fitAttempts = 3; // done
            }
            catch (System.Exception e)
            {
                SoftSwayPlugin.Log.LogWarning("Body collider fitting failed, using default sizes: " + e.Message);
            }
        }

        private static void TopBone(BoneWeight w, out int dom, out int second, out float share)
        {
            dom = w.boneIndex0; float m = w.weight0; second = -1;
            if (w.weight1 > m) { m = w.weight1; dom = w.boneIndex1; }
            if (w.weight2 > m) { m = w.weight2; dom = w.boneIndex2; }
            if (w.weight3 > m) { m = w.weight3; dom = w.boneIndex3; }
            float total = w.weight0 + w.weight1 + w.weight2 + w.weight3;
            share = total > 0f ? m / total : 0f;
        }

        /// <summary>Called every LateUpdate. Pass null settings when the plugin is off for this character.</summary>
        public void Tick(FleshSettings s, SoftSwayController self)
        {
            if (s == null || !s.AnyEnabled)
            {
                Restore();
                return;
            }

            EnsureMeshes();
            if (_body == null && _face == null) return;

            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            float scale = BodyScale;

            // Springs (cheap: a handful of points, no per-vertex work).
            bool limbs = s.LimbEnabled && s.LimbAmount > 0f;
            bool face = s.FaceEnabled && s.FaceAmount > 0f;
            bool ripple = s.RippleEnabled && s.RippleAmount > 0f;
            for (int i = 0; i < SpringCount; i++)
            {
                bool on = SpringOn(i, limbs, face, ripple);
                bool cheek = i >= SpringCheekL && i < SpringBelly;
                // Without Limb Jelly the body springs only react to hits (Ripple), not to ordinary motion.
                bool motion = cheek || limbs;
                float amount = cheek ? s.FaceAmount : limbs ? s.LimbAmount : s.RippleAmount;
                _springs[i].Step(on, motion, dt, Freq[i], Ratio[i], MaxLen[i] * scale * amount, amount, scale);
            }

            // Contacts: needed for dents, and for detecting hits when Ripple is on.
            _c.Begin();
            bool testing = Testing;
            bool touch = (s.TouchEnabled && s.TouchDepth > 0f) || testing;
            if (touch || ripple)
            {
                GatherColliders(self, s);
                if (testing) AddTestCollider(scale);
                _c.Finish(dt);
            }
            LastColliders = _c.Count;
            LastBoxes = _c.BoxCount;

            bool wake = _wake;
            _wake = false;
            float dentScale = touch ? Mathf.Max(s.TouchDepth, testing ? 1f : 0f) : 0f;
            if (_body != null) _body.Tick(_springs, _c, dentScale, s.TouchSquish, s.TouchRecovery, scale, dt, wake,
                                          s.CreaseAmount * scale * CreaseDepthTorso);
            if (_face != null) _face.Tick(_springs, _c, dentScale, s.TouchSquish, s.TouchRecovery, scale, dt, wake);

            if (ripple) Ripple(self, s, scale, limbs, face);
            _c.Commit();

            if (_diagnose)
            {
                _diagnose = false;
                try
                {
                    string head = "Diagnose (" + (_cha != null ? _cha.fileParam.fullname : "?") + "): touch " + s.TouchEnabled + ", own hands " + s.TouchSelf +
                                  ", items " + s.TouchItems + ", ripple " + s.RippleEnabled + " " + s.RippleAmount.ToString("0.00") +
                                  ", dent depth " + s.TouchDepth.ToString("0.00") + ", torso " + scale.ToString("0.###") + ", " + _c.Count + " colliders, " +
                                  _c.BoxCount + " item boxes\n";
                    string body = _body != null ? _body.Diagnose(_c, dentScale, s.TouchSquish, scale) : "no body mesh\n";
                    string faceR = _face != null ? _face.Diagnose(_c, dentScale, s.TouchSquish, scale) : "no face mesh\n";
                    SoftSwayPlugin.Log.LogInfo(head + body + faceR);
                }
                catch (System.Exception e) { SoftSwayPlugin.Log.LogWarning("Diagnose failed: " + e); }
            }

            if (testing && !_testLogged && Time.time > _testUntil - 1f)
            {
                _testLogged = true; // once, halfway through the test
                SoftSwayPlugin.Log.LogInfo("Test dent: " + Report());
            }
        }

        private void AddTestCollider(float scale)
        {
            Transform tip = FindTestBone();
            if (tip == null) return;
            Transform root = tip.parent;
            Vector3 dir = root != null ? (tip.position - root.position) : _cha.transform.forward;
            dir = dir.sqrMagnitude > 1e-8f ? dir.normalized : _cha.transform.forward;
            float r = 0.07f * scale;
            // Just outside the breast tip, moving in and out so the dent and its spring-back are both visible.
            float push = 0.5f + 0.5f * Mathf.Sin(Time.time * 6f);
            Vector3 p = tip.position + dir * (r * (1.2f - push * 0.9f));
            _c.Add(p, p, r, 99999, false);
        }

        private Transform _testBone;
        private Transform FindTestBone()
        {
            if (_testBone == null && _cha != null && _cha.objBodyBone != null)
                _testBone = FindDeep(_cha.objBodyBone.transform, "cf_j_bust03_L") ?? FindDeep(_cha.objBodyBone.transform, "cf_j_spine02");
            return _testBone;
        }

        private static bool SpringOn(int i, bool limbs, bool face, bool ripple)
        {
            if (i >= SpringBelly) return ripple;
            if (i >= SpringCheekL) return face;
            return limbs || ripple; // ripple also shakes limbs; their size still follows Limb Jelly when it is on
        }

        /// <summary>
        /// A collider that just hit the skin fast sends a wobble through the soft parts around the hit,
        /// and kicks the breast / butt jiggle bones, fading with distance.
        /// </summary>
        private void Ripple(SoftSwayController self, FleshSettings s, float scale, bool limbs, bool face)
        {
            float minSpeed = scale * 0.6f;   // torso lengths per second
            float minRate = scale * 0.25f;   // pushing deeper this fast also counts as a hit
            for (int i = 0; i < _c.Count; i++)
            {
                if (_c.Part[i] >= 0) continue; // own body pressing itself: no slaps from posing
                bool item = _c.Key[i] >= 100000;  // items are dragged with the mouse: slower than a slap
                float speed = _c.Impact(i, item ? minSpeed * 0.5f : minSpeed, item ? minRate * 0.5f : minRate);
                if (speed <= 0f) continue;
                _c.Fired(i);
                Hit(self, s, scale, limbs, face, _c.HitPoint[i], _c.Vel[i], speed);
            }
            for (int b = 0; b < _c.BoxCount; b++)
            {
                float speed = _c.BoxImpact(b, minSpeed * 0.5f, minRate * 0.5f);
                if (speed <= 0f) continue;
                _c.BoxFired(b);
                Hit(self, s, scale, limbs, face, _c.BoxHitPoint[b], _c.BoxVel[b], speed);
            }
        }

        private void Hit(SoftSwayController self, FleshSettings s, float scale, bool limbs, bool face,
                         Vector3 at, Vector3 vel, float speed)
        {
            speed = Mathf.Min(speed, scale * 8f); // clamp snapping animations / teleports
            // Push the flesh the way the collider moves; without a clear motion, push into the body.
            Vector3 dir = vel.sqrMagnitude > 1e-8f ? vel.normalized : (_hips != null ? (_hips.position - at).normalized : Vector3.down);
            Vector3 v = dir * speed;
            float reach = scale * 0.45f;
            float k = 0.30f * s.RippleAmount;
            for (int g = 0; g < SpringCount; g++)
            {
                if (!SpringOn(g, limbs, face, true) || _springs[g].Anchor == null) continue;
                float d = (_springs[g].Anchor.position - at).magnitude / reach;
                float gain = g == SpringButtL || g == SpringButtR ? 1.8f : 1f; // the butt is the softest part: make slaps show
                _springs[g].Kick(v * (k * gain * Mathf.Exp(-d * d)));
            }
            if (self != null)
            {
                float kb = 0.010f * s.RippleAmount;
                if (_bust != null)
                {
                    float d = (_bust.position - at).magnitude / reach;
                    self.KickChains(true, v * (kb * Mathf.Exp(-d * d)));
                }
                if (_butt != null)
                {
                    float d = (_butt.position - at).magnitude / reach;
                    self.KickChains(false, v * (kb * 2.5f * Mathf.Exp(-d * d)));
                }
            }
            _wake = true;
        }

        /// <summary>Puts the game's original meshes back and frees the clones.</summary>
        public void Restore()
        {
            if (_body != null) { _body.Dispose(); _body = null; }
            if (_face != null) { _face.Dispose(); _face = null; }
            for (int i = 0; i < SpringCount; i++) _springs[i].Reset();
            _searchesLeft = SearchAttempts;
        }

        private void GatherColliders(SoftSwayController self, FleshSettings s)
        {
            List<SoftSwayController> all = SoftSwayController.All;
            for (int i = 0; i < all.Count && i < 60; i++)
            {
                SoftSwayController c = all[i];
                if (c == null || c.Flesh == null || c.ChaControl == null || !c.ChaControl.visibleAll) continue;
                bool own = c == self;
                if (own && !s.TouchSelf && !s.TouchSelfBody) continue;
                // Our own body capsules sit inside our own skin: they only press the regions SelfMask allows.
                if (own) c.Flesh.CollectColliders(_c, i, s.TouchSelf, false, true, s.TouchSelfBody);
                else c.Flesh.CollectColliders(_c, i, true, s.TouchBodies, false);
            }

            if (s.TouchItems && KKAPI.Studio.StudioAPI.InsideStudio)
            {
                StudioColliders.BuildFrame();
                for (int i = 0; i < StudioColliders.CapCount; i++)
                    _c.Add(StudioColliders.CapA[i], StudioColliders.CapB[i], StudioColliders.CapR[i],
                           (StudioColliders.CapInsert[i] ? InsertKeyBase : PressKeyBase) + i, false);
                _c.BoxCount = StudioColliders.BoxCount;
            }
        }

        private void EnsureMeshes()
        {
            // Another plugin or the game swapped the mesh: drop our clone and clone the new one.
            if (_body != null && !_body.Valid) { _body.Dispose(); _body = null; _searchesLeft = SearchAttempts; }
            if (_face != null && !_face.Valid) { _face.Dispose(); _face = null; _searchesLeft = SearchAttempts; }
            if ((_body != null && _face != null) || _searchesLeft <= 0 || Time.frameCount < _nextSearchFrame) return;
            _searchesLeft--;
            _nextSearchFrame = Time.frameCount + 60; // a few tries about a second apart (meshes may still be loading)

            if (_hips == null || _neck == null) FindBones();
            if (_body == null) _body = FleshMesh.Create(FindRenderer(_cha.objBody, BodyMeshName), _springs);
            if (_face == null) _face = FleshMesh.Create(FindRenderer(_cha.objHead, FaceMeshName), _springs);
        }

        private void FindBones()
        {
            if (_cha == null || _cha.objBodyBone == null) return;
            Transform root = _cha.objBodyBone.transform;
            _hips = FindDeep(root, "cf_j_hips");
            _neck = FindDeep(root, "cf_j_neck");
            _bust = FindDeep(root, "cf_j_bust02_L");
            _butt = FindDeep(root, "cf_d_siri01_L");
            for (int i = 0; i < HandA.Length; i++)
            {
                _handA[i] = FindDeep(root, HandA[i]);
                _handB[i] = HandB[i] == null ? null : FindDeep(root, HandB[i]);
            }
            // The male genital bones live outside the body bone tree in some uncensors: search the whole character.
            Transform chaRoot = _cha.transform;
            for (int i = 0; i < BodyA.Length; i++)
            {
                _bodyA[i] = FindDeep(i == DanCollider ? chaRoot : root, BodyA[i]);
                _bodyB[i] = FindDeep(i == DanCollider ? chaRoot : root, BodyB[i]);
            }
        }

        private static SkinnedMeshRenderer FindRenderer(GameObject root, string name)
        {
            if (root == null) return null;
            // An uncensor can leave more than one renderer with this name: deform the one that is drawn.
            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            SkinnedMeshRenderer best = null;
            int bestScore = -1;
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer r = all[i];
                if (r == null || r.name != name || IsNeverDeform(r.name) || r.sharedMesh == null) continue;
                int score = (r.gameObject.activeInHierarchy ? 4 : 0) + (r.enabled ? 2 : 0) + (r.isVisible ? 1 : 0);
                if (score > bestScore) { best = r; bestScore = score; }
            }
            return best;
        }

        internal static bool IsNeverDeform(string name)
        {
            for (int i = 0; i < NeverDeform.Length; i++)
                if (name.StartsWith(NeverDeform[i], System.StringComparison.Ordinal)) return true;
            return false;
        }

        internal static int SpringOfBone(string boneName)
        {
            for (int g = 0; g < SpringBones.Length; g++)
                for (int j = 0; j < SpringBones[g].Length; j++)
                    if (string.Equals(SpringBones[g][j], boneName, System.StringComparison.Ordinal)) return g;
            return -1;
        }

        internal static string SpringAnchor(int group) { return SpringBones[group][0]; }

        internal static Transform FindDeep(Transform t, string name)
        {
            if (t == null) return null;
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                Transform r = FindDeep(t.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }
    }

    /// <summary>
    /// The capsules (and Studio boxes) one character tests against this frame, with their velocity
    /// and how deep each one pressed in last frame (used to size the bulge without a second pass).
    /// </summary>
    internal sealed class Contacts
    {
        private const int Max = SoftFleshDeformer.MaxColliders;

        public readonly Vector3[] A = new Vector3[Max], B = new Vector3[Max], Vel = new Vector3[Max];
        public readonly float[] R = new float[Max];
        public readonly float[] Pen = new float[Max];      // deepest penetration this frame (world units)
        public readonly float[] PrevPen = new float[Max];  // ... last frame (matched by key)
        public readonly int[] Key = new int[Max];
        public readonly bool[] Self = new bool[Max];  // this character's own hands
        public readonly int[] Part = new int[Max];     // >= 0: this character's own body collider (index into SelfMask)
        public int Count;

        public readonly Vector3[] HitPoint = new Vector3[Max];  // world point of the deepest contact

        public readonly float[] BoxPen = new float[StudioColliders.MaxBoxes];
        public readonly float[] BoxPrevPen = new float[StudioColliders.MaxBoxes];
        public readonly Vector3[] BoxVel = new Vector3[StudioColliders.MaxBoxes];
        public readonly Vector3[] BoxHitPoint = new Vector3[StudioColliders.MaxBoxes];
        public int BoxCount;
        private readonly Vector3[] _prevBoxCenter = new Vector3[StudioColliders.MaxBoxes];
        private readonly float[] _boxCool = new float[StudioColliders.MaxBoxes];
        private int _prevBoxCount;
        private float _dt;

        private readonly int[] _prevKey = new int[Max];
        private readonly Vector3[] _prevMid = new Vector3[Max];
        private readonly float[] _prevPen = new float[Max];
        private readonly float[] _prevCool = new float[Max];
        private readonly float[] _cool = new float[Max];
        private int _prevCount;

        public void Begin()
        {
            Count = 0;
            BoxCount = 0;
        }

        /// <summary>A hand or finger collider (of any character), or the Test dent ball.</summary>
        public bool IsHand(int k)
        {
            int key = Key[k];
            return key >= 0 && key < 100000 && key % SoftFleshDeformer.KeyStride < SoftFleshDeformer.BodyKeyOffset;
        }

        /// <summary>Presses straight in and holds the skin it caught: hands, and Studio items in Press mode.</summary>
        public bool IsPresser(int k)
        {
            int key = Key[k];
            return IsHand(k) || (key >= SoftFleshDeformer.PressKeyBase && key < SoftFleshDeformer.InsertKeyBase);
        }

        public void Add(Vector3 a, Vector3 b, float r, int key, bool self, int part = -1)
        {
            if (Count >= Max) return;
            Self[Count] = self;
            Part[Count] = part;
            A[Count] = a;
            B[Count] = b;
            R[Count] = r;
            Key[Count] = key;
            Count++;
        }

        /// <summary>Match against last frame by key: velocity, last penetration, ripple cooldown.</summary>
        public void Finish(float dt)
        {
            for (int i = 0; i < Count; i++)
            {
                int j = i < _prevCount && _prevKey[i] == Key[i] ? i : -1;
                for (int k = 0; j < 0 && k < _prevCount; k++)
                    if (_prevKey[k] == Key[i]) j = k;
                Vector3 mid = (A[i] + B[i]) * 0.5f;
                if (j >= 0)
                {
                    Vel[i] = dt > 0f ? (mid - _prevMid[j]) / dt : Vector3.zero;
                    PrevPen[i] = _prevPen[j];
                    _cool[i] = Mathf.Max(0f, _prevCool[j] - dt);
                }
                else
                {
                    Vel[i] = Vector3.zero;
                    PrevPen[i] = 0f;
                    _cool[i] = 0f;
                }
                Pen[i] = 0f;
            }
            for (int b = 0; b < BoxCount; b++)
            {
                BoxPen[b] = 0f;
                bool known = b < _prevBoxCount;
                BoxVel[b] = known && dt > 0f ? (StudioColliders.BoxCenter[b] - _prevBoxCenter[b]) / dt : Vector3.zero;
                if (!known) { BoxPrevPen[b] = 0f; _boxCool[b] = 0f; }
                else _boxCool[b] = Mathf.Max(0f, _boxCool[b] - dt);
            }
            _dt = dt;
        }

        /// <summary>
        /// A hit worth a ripple: a fresh, fast contact, or a contact that keeps pushing deeper quickly
        /// (dragging or thrusting into the body). Returns the impact speed, 0 for none.
        /// </summary>
        public float Impact(int i, float minSpeed, float minRate)
        {
            if (Pen[i] <= 0f || _cool[i] > 0f || _dt <= 0f) return 0f;
            float speed = Vel[i].magnitude;
            float rate = (Pen[i] - PrevPen[i]) / _dt;
            bool fresh = PrevPen[i] <= R[i] * 0.05f && speed >= minSpeed;
            bool pushing = rate >= minRate;
            return fresh || pushing ? Mathf.Max(speed, rate) : 0f;
        }

        public float BoxImpact(int b, float minSpeed, float minRate)
        {
            if (BoxPen[b] <= 0f || _boxCool[b] > 0f || _dt <= 0f) return 0f;
            float speed = BoxVel[b].magnitude;
            float rate = (BoxPen[b] - BoxPrevPen[b]) / _dt;
            bool fresh = BoxPrevPen[b] <= 0f && speed >= minSpeed;
            return fresh || rate >= minRate ? Mathf.Max(speed, rate) : 0f;
        }

        public void Fired(int i) { _cool[i] = 0.12f; }
        public void BoxFired(int b) { _boxCool[b] = 0.12f; }

        /// <summary>Remember this frame for the next one.</summary>
        public void Commit()
        {
            for (int i = 0; i < Count; i++)
            {
                _prevKey[i] = Key[i];
                _prevMid[i] = (A[i] + B[i]) * 0.5f;
                _prevPen[i] = Pen[i];
                _prevCool[i] = _cool[i];
            }
            _prevCount = Count;
            for (int b = 0; b < BoxCount; b++)
            {
                BoxPrevPen[b] = BoxPen[b];
                _prevBoxCenter[b] = StudioColliders.BoxCenter[b];
            }
            for (int b = BoxCount; b < BoxPrevPen.Length; b++) BoxPrevPen[b] = 0f;
            _prevBoxCount = BoxCount;
        }
    }

    /// <summary>
    /// A point mass that follows a bone with a damped spring; its lag is the flesh offset.
    /// Simulated in world space so it reacts to the character moving, turning and being animated.
    /// </summary>
    internal sealed class FleshSpring
    {
        public Transform Anchor;          // set by the mesh that owns this group
        public Vector3 OffsetWorld;       // current flesh displacement in world units
        private Vector3 _mass, _vel, _last;
        private bool _init;
        private Vector3 _pendingKick;

        public bool Moving { get; private set; }

        public void Reset()
        {
            _init = false;
            _vel = Vector3.zero;
            OffsetWorld = Vector3.zero;
            _pendingKick = Vector3.zero;
            Moving = false;
        }

        public void Kick(Vector3 velocity) { _pendingKick += velocity; }

        public void Step(bool on, bool motion, float dt, float freq, float ratio, float maxLen, float gain, float scale)
        {
            if (!on || Anchor == null)
            {
                if (_init) Reset();
                _pendingKick = Vector3.zero;
                return;
            }

            Vector3 p = Anchor.position;
            if (!_init || (p - _last).sqrMagnitude > scale * scale * 0.25f) // first frame or teleport
            {
                _mass = p;
                _vel = Vector3.zero;
                _init = true;
            }
            else if (!motion) _mass += p - _last; // carried along rigidly: only kicks make it lag
            _last = p;
            _vel += _pendingKick;
            _pendingKick = Vector3.zero;

            if (dt > 0f)
            {
                float w = 2f * Mathf.PI * freq;
                float k = w * w, c = 2f * ratio * w;
                int steps = Mathf.CeilToInt(dt * 120f);
                float h = dt / steps;
                for (int i = 0; i < steps; i++)
                {
                    _vel += (k * (p - _mass) - c * _vel) * h;
                    _mass += _vel * h;
                }
            }

            Vector3 off = _mass - p;
            float len = off.magnitude;
            if (len > maxLen && len > 0f)
            {
                off *= maxLen / len;
                _mass = p + off;
                _vel *= 0.5f;
            }
            OffsetWorld = off * Mathf.Min(gain, 1f);
            float eps = scale * 2e-4f; // below ~0.1 mm the deformer is allowed to sleep
            Moving = off.sqrMagnitude > eps * eps || _vel.sqrMagnitude > eps * eps * 400f;
        }
    }

    /// <summary>One cloned, deformable SkinnedMeshRenderer mesh.</summary>
    internal sealed class FleshMesh
    {
        private const float LockRing1 = 0.35f, LockRing2 = 0.7f;
        private const float DentCap = 0.75f;      // deepest dent as a fraction of the collider radius (x depth)
        private const float BulgeOuter = 1.6f;    // bulge ring reaches this many radii from a capsule
        private const float SoftEdge = 0.25f;     // rounds the rim of a dent (fraction of radius)
        // Koikatsu's body is low-poly (~2 cm between vertices on the breast) while a finger is ~1-2 cm wide,
        // so a contact presses a smooth patch of skin this many vertex spacings wider than the collider.
        // (No subdivision: the vertex count never changes, so other plugins keep working.)
        private const float FootprintSpacings = 1.8f;
        private const float ShadeBoost = 1.8f;
        private const float MaxDentTorso = 0.10f;  // hard limit on any dent (x torso), whatever the sliders say
        private const float SelfCapTorso = 0.03f;  // her own parts flatten each other at most this much    // exaggerates the dent's shading change so toon shading shows it
        private float _spacing;                   // average edge length, mesh units
        private const float BoxCapTorso = 0.12f;  // deepest dent into an item, x torso length (x depth)
        private const float BoxBandTorso = 0.06f; // width of the bulge spilling over an item's edge

        public int N;
        public bool Deformed;
        public int LastNear, LastNearBoxes, LastPressed;
        private float _lastMaxDent;  // mesh units
        private float _meshPerWorld = 1f;

        public string Report(float torso)
        {
            float pct = torso > 0f ? _lastMaxDent / MeshPerWorld() / torso * 100f : 0f;
            return N + " verts, " + LastNear + " colliders near" + (LastNearBoxes > 0 ? " +" + LastNearBoxes + " boxes" : "") +
                   ", " + LastPressed + " verts pressed, deepest " + pct.ToString("0.0") + "% of torso" + (Deformed ? "" : " (asleep)");
        }

        private SkinnedMeshRenderer _r;
        private Mesh _original, _clone;

        private Vector3[] _base, _baseN, _rest;
        private List<Vector3> _outV, _outN;
        private bool _hasNormals;

        private int[] _weld;        // vertex -> canonical vertex (same position)
        private int[] _canon;       // list of canonical vertices
        private int _canonCount;
        private Vector3[] _weldN;   // averaged rest normal per canonical vertex
        private float[] _lock;      // 0 on open edges, soft ramp inward
        private int[] _tris;

        private Transform[] _bones;
        private Matrix4x4[] _bind, _invBind;
        private int[] _dom;         // most-weighted bone per vertex
        private int[] _dom2;        // second bone (-1 none), blended so dents sit right at bent joints
        private float[] _domW;      // share of _dom between the two
        private int[] _boneSlot;    // bone index -> slot (-1 unused)
        private int[] _slotBone;
        private Vector3[] _slotCenter;  // mesh-space bounding sphere of the vertices each slot dominates
        private float[] _slotRadius;
        private int _slotCount;

        private int[] _region;      // self-contact region of each vertex (-1 = none)
        private bool[] _handSkin;   // hand / wrist / forearm skin: never dented by its own hand colliders
        private sbyte[] _group;     // spring group per vertex (-1 none)
        private float[] _groupW;
        private readonly int[] _groupBone = new int[SoftFleshDeformer.SpringCount];
        private readonly bool[] _groupHere = new bool[SoftFleshDeformer.SpringCount];
        private readonly Vector3[] _groupOff = new Vector3[SoftFleshDeformer.SpringCount];
        private readonly bool[] _groupLive = new bool[SoftFleshDeformer.SpringCount];

        private Vector3[] _dent, _dentVel;   // per-vertex dent displacement (mesh space) and its velocity
        // A finger that has caught this skin keeps holding it down however deep it sinks, until it slides off
        // sideways. Without this a posed grab (fingers buried in the breast) lets the skin pop back up.
        private bool[] _engaged;
        private bool _handHit;               // set by ContactTarget: a hand pressed this vertex
        private Vector3[] _disp;
        private int _liveDents;
        private bool _normalsDirty;

        private Vector3[] _accN, _restAccN;

        // per (slot, active collider) in mesh space
        private Vector3[] _capA, _capB;
        private float[] _capR, _toMesh;
        private int[] _slotCaps;     // culled list per slot
        private int[] _slotCapCount;
        private Matrix4x4[] _meshToWorld; // per slot
        private Matrix4x4[] _boxM;   // mesh (slot) space -> box space, world units
        private Matrix4x4[] _boxInv; // box space -> mesh (slot) space
        private int[] _slotBoxes;
        private int[] _slotBoxCount;
        private readonly int[] _active = new int[SoftFleshDeformer.MaxActive];
        private readonly int[] _activeBox = new int[SoftFleshDeformer.MaxBoxes];

        private float[] _blend;      // last seen blendshape weights
        private Vector3[] _dV, _dN, _dT;
        private bool _restDirty = true;

        public bool Valid { get { return _r != null && _clone != null && _r.sharedMesh == _clone && _r.gameObject.activeInHierarchy && _r.enabled; } }

        public static FleshMesh Create(SkinnedMeshRenderer r, FleshSpring[] springs)
        {
            if (r == null || SoftFleshDeformer.IsNeverDeform(r.name)) return null;
            Mesh src = r.sharedMesh;
            if (src == null || !src.isReadable || src.vertexCount < 3) return null;
            try
            {
                var m = new FleshMesh();
                m.Build(r, src, springs);
                return m;
            }
            catch (System.Exception e)
            {
                SoftSwayPlugin.Log.LogWarning("Soft flesh disabled for " + r.name + ": " + e.Message);
                return null;
            }
        }

        // ---- under-butt crease (gluteal fold), traced in Koikatsu body UV space (uncensors share the layout).
        // Above the line in UV is the butt cheek, below is the thigh.
        private static readonly Vector2[][] CreaseUV =
        {
            new[] { new Vector2(0.3210f, 0.5922f), new Vector2(0.3350f, 0.5893f), new Vector2(0.3490f, 0.5873f), new Vector2(0.3620f, 0.5860f),
                    new Vector2(0.3760f, 0.5855f), new Vector2(0.3900f, 0.5853f), new Vector2(0.4030f, 0.5860f), new Vector2(0.4170f, 0.5882f), new Vector2(0.4310f, 0.5902f) },
            new[] { new Vector2(0.4580f, 0.5900f), new Vector2(0.4720f, 0.5877f), new Vector2(0.4860f, 0.5862f), new Vector2(0.5010f, 0.5857f),
                    new Vector2(0.5150f, 0.5862f), new Vector2(0.5290f, 0.5877f), new Vector2(0.5440f, 0.5915f), new Vector2(0.5580f, 0.5975f), new Vector2(0.5720f, 0.6038f) },
        };
        private const float CreaseWidthUV = 0.006f, CreaseSideUV = 0.006f, CreaseWindowUV = 0.04f, CreaseEndUV = 0.006f;
        private float[] _creaseW;        // 0..1 on the fold line (per welded vertex)
        private Vector3[] _creaseOff;    // current fold offset, mesh units (per welded vertex)
        private bool _hasCrease;
        private float _creaseApplied;    // world units currently written

        /// <summary>Signed UV distance from the crease (+ = butt side), or false when u is outside both curves.</summary>
        private static bool CreaseDistance(Vector2 uv, out float dv, out float endFade)
        {
            dv = 0f; endFade = 0f;
            float u = uv.x - Mathf.Floor(uv.x), v = uv.y - Mathf.Floor(uv.y);
            for (int c = 0; c < CreaseUV.Length; c++)
            {
                Vector2[] line = CreaseUV[c];
                float u0 = line[0].x, u1 = line[line.Length - 1].x;
                if (u < u0 - CreaseEndUV || u > u1 + CreaseEndUV) continue;
                float uc = Mathf.Clamp(u, u0, u1);
                for (int i = 0; i + 1 < line.Length; i++)
                {
                    if (uc < line[i].x || uc > line[i + 1].x) continue;
                    float t = (uc - line[i].x) / (line[i + 1].x - line[i].x);
                    dv = v - Mathf.Lerp(line[i].y, line[i + 1].y, t);
                    float outside = Mathf.Max(u0 - u, u - u1, 0f);
                    endFade = 1f - Mathf.Clamp01(outside / CreaseEndUV);
                    return true;
                }
            }
            return false;
        }

        private void BuildCrease(Mesh src, int[] butt)
        {
            var uvs = new List<Vector2>(N);
            src.GetUVs(0, uvs);
            if (uvs.Count != N) return;
            _creaseW = new float[N];
            _creaseOff = new Vector3[N];
            int onLine = 0;
            for (int i = 0; i < N; i++)
            {
                float dv, fade;
                if (!CreaseDistance(uvs[i], out dv, out fade)) continue;
                int c = _weld[i];
                float x = dv / CreaseWidthUV;
                float w = Mathf.Exp(-x * x) * fade;
                if (w > _creaseW[c]) _creaseW[c] = w;
                if (w > 0.5f) onLine++;
                // The butt wobble stops at the fold: thigh-side vertices near the line don't follow the cheek.
                if (Mathf.Abs(dv) < CreaseWindowUV && (_group[i] == butt[0] || _group[i] == butt[1]))
                {
                    float side = Mathf.Clamp01((dv + CreaseSideUV) / (2f * CreaseSideUV));
                    side = Mathf.Lerp(1f, side * side * (3f - 2f * side), fade);
                    _groupW[i] *= side;
                }
            }
            _hasCrease = onLine >= 4; // not a Koikatsu body layout: leave it alone
        }

        /// <summary>Set the fold depth (world units). Returns true when the written mesh must change.</summary>
        private bool UpdateCrease(float depthWorld)
        {
            if (!_hasCrease) return false;
            if (Mathf.Abs(depthWorld - _creaseApplied) < 1e-5f) return false;
            _creaseApplied = depthWorld;
            float d = depthWorld * MeshPerWorld();
            for (int k = 0; k < _canonCount; k++)
            {
                int v = _canon[k];
                _creaseOff[v] = _creaseW[v] > 0.01f ? _weldN[v] * (-d * _creaseW[v] * _lock[v]) : Vector3.zero;
            }
            return true;
        }

        private float _mpw = -1f;
        /// <summary>Mesh units per world unit. Median over all bones: KKABMX may rescale some of them.</summary>
        private float MeshPerWorld()
        {
            if (_mpw > 0f) return _mpw;
            var all = new List<float>();
            for (int b = 0; b < _bones.Length && b < _invBind.Length; b++)
            {
                if (_bones[b] == null) continue;
                float m = (_invBind[b] * _bones[b].worldToLocalMatrix).MultiplyVector(Vector3.up).magnitude;
                if (m > 1e-6f) all.Add(m);
            }
            if (all.Count == 0) return 1f;
            all.Sort();
            _mpw = all[all.Count / 2];
            return _mpw;
        }

        private Vector3 CreaseAt(int v) { return _hasCrease ? _creaseOff[v] : Vector3.zero; }

        private void Build(SkinnedMeshRenderer r, Mesh src, FleshSpring[] springs)
        {
            _r = r;
            _original = src;
            N = src.vertexCount;

            // ---- geometry (allocation is fine here: once per clone)
            var tmp = new List<Vector3>(N);
            src.GetVertices(tmp);
            _base = tmp.ToArray();
            tmp.Clear();
            src.GetNormals(tmp);
            _hasNormals = tmp.Count == N;
            _baseN = _hasNormals ? tmp.ToArray() : new Vector3[N];

            var tris = new List<int>();
            var sub = new List<int>();
            for (int s = 0; s < src.subMeshCount; s++)
            {
                sub.Clear();
                src.GetTriangles(sub, s);
                tris.AddRange(sub);
            }
            _tris = tris.ToArray();

            // ---- weld duplicates that share a position (UV / normal seams)
            _weld = new int[N];
            _canon = new int[N];
            var byPos = new Dictionary<Vector3, int>(N);
            for (int i = 0; i < N; i++)
            {
                // "+ 0f" turns -0 into +0: they compare equal but hash differently, which would
                // leave midline duplicates unwelded.
                Vector3 key = new Vector3(_base[i].x + 0f, _base[i].y + 0f, _base[i].z + 0f);
                int c;
                if (!byPos.TryGetValue(key, out c))
                {
                    c = i;
                    byPos[key] = i;
                    _canon[_canonCount++] = i;
                }
                _weld[i] = c;
            }
            _weldN = new Vector3[N];
            for (int i = 0; i < N; i++) _weldN[_weld[i]] += _baseN[i];
            for (int k = 0; k < _canonCount; k++)
            {
                int c = _canon[k];
                _weldN[c] = _weldN[c].sqrMagnitude > 1e-12f ? _weldN[c].normalized : Vector3.zero;
            }

            // ---- lock open boundary edges (edges used by exactly one triangle, after welding)
            // Median edge length: some uncensor bodies carry a few huge triangles that would inflate an average.
            var edgeLen = new float[_tris.Length];
            for (int t = 0; t + 2 < _tris.Length; t += 3)
            {
                Vector3 e0 = _base[_tris[t]], e1 = _base[_tris[t + 1]], e2 = _base[_tris[t + 2]];
                edgeLen[t] = (e1 - e0).magnitude;
                edgeLen[t + 1] = (e2 - e1).magnitude;
                edgeLen[t + 2] = (e0 - e2).magnitude;
            }
            System.Array.Sort(edgeLen);
            _spacing = edgeLen.Length > 0 ? edgeLen[edgeLen.Length / 2] : 0f;

            var edges = new Dictionary<long, int>(_tris.Length);
            for (int t = 0; t + 2 < _tris.Length; t += 3)
            {
                CountEdge(edges, _weld[_tris[t]], _weld[_tris[t + 1]]);
                CountEdge(edges, _weld[_tris[t + 1]], _weld[_tris[t + 2]]);
                CountEdge(edges, _weld[_tris[t + 2]], _weld[_tris[t]]);
            }
            var level = new int[N];
            for (int i = 0; i < N; i++) level[i] = 3;
            foreach (KeyValuePair<long, int> e in edges)
            {
                if (e.Value != 1) continue;
                level[(int)(e.Key >> 32)] = 0;
                level[(int)(e.Key & 0xffffffffL)] = 0;
            }
            for (int pass = 0; pass < 3; pass++)
                for (int t = 0; t + 2 < _tris.Length; t += 3)
                {
                    int a = _weld[_tris[t]], b = _weld[_tris[t + 1]], c = _weld[_tris[t + 2]];
                    int lo = Mathf.Min(level[a], Mathf.Min(level[b], level[c])) + 1;
                    if (level[a] > lo) level[a] = lo;
                    if (level[b] > lo) level[b] = lo;
                    if (level[c] > lo) level[c] = lo;
                }
            _lock = new float[N];
            for (int i = 0; i < N; i++)
                _lock[i] = level[i] == 0 ? 0f : level[i] == 1 ? LockRing1 : level[i] == 2 ? LockRing2 : 1f;

            // ---- skinning data
            _bones = r.bones;
            _bind = src.bindposes;
            _invBind = new Matrix4x4[_bind.Length];
            for (int i = 0; i < _bind.Length; i++) _invBind[i] = _bind[i].inverse;

            BoneWeight[] w = src.boneWeights;
            _dom = new int[N];
            _dom2 = new int[N];
            _domW = new float[N];
            _group = new sbyte[N];
            _groupW = new float[N];
            int boneCount = _bones == null ? 0 : _bones.Length;
            var boneGroup = new int[boneCount];
            for (int b = 0; b < boneCount; b++)
                boneGroup[b] = _bones[b] == null ? -1 : SoftFleshDeformer.SpringOfBone(_bones[b].name);

            var handBone = new bool[boneCount];
            for (int b = 0; b < boneCount; b++)
                handBone[b] = _bones[b] != null && IsHandBone(_bones[b].name);
            _handSkin = new bool[N];
            var boneRegion = new int[boneCount];
            for (int b = 0; b < boneCount; b++)
                boneRegion[b] = _bones[b] == null ? -1 : SoftFleshDeformer.RegionOfBone(_bones[b].name);
            _region = new int[N];

            var sums = new float[SoftFleshDeformer.SpringCount];
            for (int i = 0; i < N; i++)
            {
                if (w == null || w.Length != N) { _dom[i] = 0; _dom2[i] = -1; _domW[i] = 1f; _group[i] = -1; _region[i] = -1; continue; }
                BoneWeight bw = w[i];
                TopTwo(bw, out _dom[i], out _dom2[i], out _domW[i]);
                _handSkin[i] = _dom[i] < boneCount && handBone[_dom[i]];
                _region[i] = _dom[i] < boneCount ? boneRegion[_dom[i]] : -1;
                for (int g = 0; g < sums.Length; g++) sums[g] = 0f;
                AddGroup(sums, boneGroup, bw.boneIndex0, bw.weight0);
                AddGroup(sums, boneGroup, bw.boneIndex1, bw.weight1);
                AddGroup(sums, boneGroup, bw.boneIndex2, bw.weight2);
                AddGroup(sums, boneGroup, bw.boneIndex3, bw.weight3);
                int best = -1;
                float bestW = 0.02f;
                for (int g = 0; g < sums.Length; g++)
                    if (sums[g] > bestW) { bestW = sums[g]; best = g; }
                _group[i] = (sbyte)best;
                _groupW[i] = best < 0 ? 0f : Mathf.Clamp01(bestW);
            }

            // spring anchors: the first bone of each group that this mesh is skinned to
            for (int g = 0; g < SoftFleshDeformer.SpringCount; g++)
            {
                _groupBone[g] = -1;
                string anchor = SoftFleshDeformer.SpringAnchor(g);
                for (int b = 0; b < boneCount && _groupBone[g] < 0; b++)
                    if (_bones[b] != null && _bones[b].name == anchor) _groupBone[g] = b;
                for (int b = 0; b < boneCount && _groupBone[g] < 0; b++)
                    if (boneGroup[b] == g) _groupBone[g] = b;
                _groupHere[g] = _groupBone[g] >= 0;
                if (_groupHere[g] && springs[g].Anchor == null) springs[g].Anchor = _bones[_groupBone[g]];
            }

            // collider tables only for bones that influence some vertex
            _boneSlot = new int[boneCount];
            for (int b = 0; b < boneCount; b++) _boneSlot[b] = -1;
            var slots = new List<int>();
            for (int i = 0; i < N; i++)
                for (int pass = 0; pass < 2; pass++)
                {
                    int b = pass == 0 ? _dom[i] : _dom2[i];
                    if (b < 0 || b >= boneCount || _boneSlot[b] >= 0) continue;
                    _boneSlot[b] = slots.Count;
                    slots.Add(b);
                }
            _slotBone = slots.ToArray();
            _slotCount = _slotBone.Length;
            int sc = Mathf.Max(1, _slotCount);

            // bounding sphere per slot (rest pose, padded for expressions and blending)
            _slotCenter = new Vector3[sc];
            _slotRadius = new float[sc];
            var smin = new Vector3[sc];
            var smax = new Vector3[sc];
            var sany = new bool[sc];
            for (int i = 0; i < N; i++)
            {
                int s = _dom[i] < boneCount ? _boneSlot[_dom[i]] : -1;
                if (s < 0) continue;
                if (!sany[s]) { smin[s] = _base[i]; smax[s] = _base[i]; sany[s] = true; }
                else { smin[s] = Vector3.Min(smin[s], _base[i]); smax[s] = Vector3.Max(smax[s], _base[i]); }
            }
            for (int s = 0; s < sc; s++)
            {
                _slotCenter[s] = (smin[s] + smax[s]) * 0.5f;
                _slotRadius[s] = sany[s] ? (smax[s] - smin[s]).magnitude * 0.6f + 1e-4f : 0f;
            }

            int ca = sc * SoftFleshDeformer.MaxActive, cb = sc * SoftFleshDeformer.MaxBoxes;
            _capA = new Vector3[ca];
            _capB = new Vector3[ca];
            _capR = new float[ca];
            _toMesh = new float[sc];
            _slotCaps = new int[ca];
            _slotCapCount = new int[sc];
            _boxM = new Matrix4x4[cb];
            _boxInv = new Matrix4x4[cb];
            _meshToWorld = new Matrix4x4[sc];
            _slotBoxes = new int[cb];
            _slotBoxCount = new int[sc];

            // ---- simulation and output buffers
            if (r.name == SoftFleshDeformer.BodyMeshName)
                BuildCrease(src, new[] { SoftFleshDeformer.SpringButtL, SoftFleshDeformer.SpringButtR });
            _rest = (Vector3[])_base.Clone();
            _dent = new Vector3[N];
            _dentVel = new Vector3[N];
            _engaged = new bool[N];
            _disp = new Vector3[N];
            _accN = new Vector3[N];
            _restAccN = new Vector3[N];
            _outV = new List<Vector3>(_base);
            _outN = new List<Vector3>(_baseN);

            int shapes = src.blendShapeCount;
            _blend = new float[shapes];
            for (int i = 0; i < shapes; i++) _blend[i] = -1f; // force first refresh
            if (shapes > 0)
            {
                _dV = new Vector3[N];
                _dN = new Vector3[N];
                _dT = new Vector3[N];
            }

            // ---- finally swap in the per-character clone
            _clone = Object.Instantiate(src);
            _clone.name = src.name + " (SoftSway)";
            _clone.MarkDynamic();
            r.sharedMesh = _clone;
        }

        public void Dispose()
        {
            if (_r != null && _clone != null && _r.sharedMesh == _clone) _r.sharedMesh = _original;
            if (_clone != null) Object.Destroy(_clone);
            _clone = null;
            _r = null;
            Deformed = false;
        }

        public void Tick(FleshSpring[] springs, Contacts c, float dentScale, float squish, float recovery,
                         float torso, float dt, bool wake, float creaseWorld = 0f)
        {
            if (!Valid) return;
            if (UpdateCrease(creaseWorld)) wake = true;

            // ---- which spring groups on this mesh are moving, and their offset in mesh space
            bool anySpring = false;
            for (int g = 0; g < SoftFleshDeformer.SpringCount; g++)
            {
                _groupLive[g] = false;
                if (!_groupHere[g] || !springs[g].Moving) continue;
                Transform t = _bones[_groupBone[g]];
                if (t == null) continue;
                Matrix4x4 m = _invBind[_groupBone[g]] * t.worldToLocalMatrix;
                _groupOff[g] = m.MultiplyVector(springs[g].OffsetWorld);
                _groupLive[g] = true;
                anySpring = true;
            }

            // ---- colliders near this mesh
            Bounds bounds = _r.bounds;
            int active = 0, activeBoxes = 0;
            for (int k = 0; k < c.Count && active < _active.Length; k++)
            {
                float reach = c.R[k] * BulgeOuter + torso * 0.08f;
                if (SegmentBoundsSqr(bounds, c.A[k], c.B[k]) < reach * reach) _active[active++] = k;
            }
            float band = torso * BoxBandTorso;
            for (int b = 0; b < c.BoxCount && activeBoxes < _activeBox.Length; b++)
            {
                float reach = StudioColliders.BoxRadius[b] + band;
                if (bounds.SqrDistance(StudioColliders.BoxCenter[b]) < reach * reach) _activeBox[activeBoxes++] = b;
            }

            LastNear = active;
            LastNearBoxes = activeBoxes;

            // ---- sleep: nothing near, every spring and dent settled
            if (active == 0 && activeBoxes == 0 && !anySpring && _liveDents == 0 && !wake)
            {
                if (Deformed) WriteRest();
                LastPressed = 0;
                _lastMaxDent = 0f;
                return;
            }

            bool contacts = active > 0 || activeBoxes > 0;
            if (contacts) PrepareContacts(c, active, activeBoxes, band);

            float f = 0.8f + 3.2f * recovery;  // dent recovery frequency, Hz
            float w = 2f * Mathf.PI * f;
            float kRec = w * w, cRec = 2f * 0.45f * w;

            int live = 0, pressed = 0;
            float maxDent = 0f;
            for (int k = 0; k < _canonCount; k++)
            {
                int v = _canon[k];
                float lockW = _lock[v];
                if (lockW <= 0f) { _disp[v] = Vector3.zero; continue; }  // locked seams: crease is zero there too

                Vector3 x = _dent[v], vel = _dentVel[v];
                if (contacts || x.sqrMagnitude > 0f || vel.sqrMagnitude > 0f)
                {
                    _handHit = false;
                    Vector3 target = contacts ? ContactTarget(v, c, dentScale, squish, torso, band) * lockW : Vector3.zero;
                    _engaged[v] = _handHit;

                    if (target.sqrMagnitude >= x.sqrMagnitude && target.sqrMagnitude > 0f)
                    {
                        x = target;   // pressing: the skin never lets a collider pass through
                        vel = Vector3.zero;
                    }
                    else if (dt > 0f)
                    {
                        vel += ((target - x) * kRec - vel * cRec) * dt;
                        x += vel * dt;
                    }

                    if (target.sqrMagnitude == 0f && x.sqrMagnitude < 1e-12f && vel.sqrMagnitude < 1e-10f)
                    {
                        x = Vector3.zero;
                        vel = Vector3.zero;
                    }
                    else live++;
                    if (target.sqrMagnitude > 0f)
                    {
                        pressed++;
                        float m = x.magnitude;
                        if (m > maxDent) maxDent = m;
                    }

                    _dent[v] = x;
                    _dentVel[v] = vel;
                }

                Vector3 d = x;
                int g = _group[v];
                if (g >= 0 && _groupLive[g]) d += _groupOff[g] * (_groupW[v] * lockW);
                _disp[v] = d + CreaseAt(v);
            }
            _liveDents = live;
            LastPressed = pressed;
            _lastMaxDent = maxDent;
            if (_slotCount > 0 && _toMesh[0] > 0f) _meshPerWorld = _toMesh[0];

            for (int i = 0; i < N; i++) _outV[i] = _base[i] + _disp[_weld[i]];
            _clone.SetVertices(_outV);

            if (_hasNormals && (live > 0 || _normalsDirty))
            {
                if (live > 0) UpdateNormals();
                else for (int i = 0; i < N; i++) _outN[i] = _baseN[i];
                _clone.SetNormals(_outN);
                _normalsDirty = live > 0;
            }
            Deformed = true;
        }

        /// <summary>Colliders into each slot's mesh space, and a culled list per slot.</summary>
        private int _preparedFrame = -1;

        /// <summary>
        /// Diagnose button: compare where we think the skin is with where Unity actually draws it, and report
        /// every collider's distance to the real skin and the dent it produces. Allocates; never per frame.
        /// </summary>
        public string Diagnose(Contacts c, float dentScale, float squish, float torso)
        {
            var sb = new System.Text.StringBuilder();
            int twins = 0;
            Transform top = _r.transform.root;
            foreach (SkinnedMeshRenderer o in top.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (o != null && o != _r && o.name == _r.name) twins++;
            sb.Append(_r.name).Append(": active ").Append(_r.gameObject.activeInHierarchy).Append(", enabled ").Append(_r.enabled)
              .Append(", on screen ").Append(_r.isVisible).Append(", other renderers with this name ").Append(twins).Append('\n');
            sb.Append("  ").Append(N).Append(" verts, mesh ").Append(_r.sharedMesh == _clone ? "is ours" : "REPLACED by something else (" + (_r.sharedMesh != null ? _r.sharedMesh.name : "none") + ")")
              .Append(", spacing ").Append((_spacing / Mathf.Max(MeshPerWorld(), 1e-6f) / torso * 100f).ToString("0.0")).Append("% torso")
              .Append(", mesh/world ").Append(MeshPerWorld().ToString("0.###")).Append('\n');

            // 1. what is really on the GPU mesh right now vs what we wrote
            var now = new List<Vector3>(N);
            _clone.GetVertices(now);
            float maxOut = 0f, maxMine = 0f;
            for (int i = 0; i < N && i < now.Count; i++)
            {
                maxOut = Mathf.Max(maxOut, (now[i] - _base[i]).magnitude);
                maxMine = Mathf.Max(maxMine, (_outV[i] - _base[i]).magnitude);
            }
            float mpw = Mathf.Max(MeshPerWorld(), 1e-6f);
            sb.Append("  written displacement max ").Append((maxMine / mpw / torso * 100f).ToString("0.00"))
              .Append("% torso, read back ").Append((maxOut / mpw / torso * 100f).ToString("0.00")).Append("% torso\n");

            // 2. skinning check: our mesh->world against Unity's own skinned result
            var baked = new Mesh();
            _r.BakeMesh(baked);
            var bv = new List<Vector3>(N);
            baked.GetVertices(bv);
            Object.Destroy(baked);
            Transform rt = _r.transform;
            Matrix4x4 noScale = Matrix4x4.TRS(rt.position, rt.rotation, Vector3.one);
            Matrix4x4 withScale = rt.localToWorldMatrix;
            var bakedWorld = new Vector3[N];
            float errA = 0f, errB = 0f; int nErr = 0;
            for (int k = 0; k < _canonCount && bv.Count == N; k++)
            {
                int v = _canon[k];
                Transform bone = _dom[v] < _bones.Length ? _bones[_dom[v]] : null;
                if (bone == null || _domW[v] < 0.95f) continue;
                Vector3 mine = (bone.localToWorldMatrix * _bind[_dom[v]]).MultiplyPoint3x4(_rest[v] + _disp[v]);
                errA += (noScale.MultiplyPoint3x4(bv[v]) - mine).magnitude;
                errB += (withScale.MultiplyPoint3x4(bv[v]) - mine).magnitude;
                nErr++;
            }
            bool useScale = errB < errA;
            for (int i = 0; i < N && bv.Count == N; i++) bakedWorld[i] = (useScale ? withScale : noScale).MultiplyPoint3x4(bv[i]);
            if (nErr > 0)
                sb.Append("  skinning check (").Append(nErr).Append(" verts): our position vs drawn, mean error ")
                  .Append((Mathf.Min(errA, errB) / nErr / torso * 100f).ToString("0.00")).Append("% torso")
                  .Append(useScale ? " (bake with scale)" : "").Append('\n');

            // 3. every collider: distance to the real skin, and what we do about it
            bool prepared = _preparedFrame == Time.frameCount;
            float band = torso * BoxBandTorso;
            for (int k = 0; k < c.Count; k++)
            {
                int key = c.Key[k];
                string kind = key >= 100000 ? "item" : key == 99999 ? "test" : c.IsHand(k) ? (c.Self[k] ? "own hand" : "hand") : (c.Part[k] >= 0 ? "own body" : "body");
                float best = float.MaxValue; int bi = -1;
                int part = c.Part[k];
                for (int k2 = 0; k2 < _canonCount; k2++)
                {
                    int v = _canon[k2];
                    if (c.IsHand(k) && _handSkin[v]) continue; // a hand's distance to the BODY, not to fingers
                    if (part >= 0 && (_region[v] < 0 || (SoftFleshDeformer.SelfMask[part] & (1 << _region[v])) == 0)) continue;
                    Vector3 q = ClosestOnSegment(c.A[k], c.B[k], bakedWorld[v]);
                    float d = (bakedWorld[v] - q).sqrMagnitude;
                    if (d < best) { best = d; bi = v; }
                }
                if (bi < 0) continue;
                float gap = Mathf.Sqrt(best) - c.R[k]; // < 0: the collider is inside the drawn skin
                int hi = key % SoftFleshDeformer.KeyStride;
                bool palm = c.IsHand(k) && key != 99999 && (hi == SoftFleshDeformer.PalmIndexL || hi == SoftFleshDeformer.PalmIndexR);
                if (gap > torso * 0.1f && !palm) continue; // far away: not interesting (palms always listed)
                string bone = _dom[bi] < _bones.Length && _bones[_dom[bi]] != null ? _bones[_dom[bi]].name : "?";
                sb.Append("  ").Append(kind).Append(" #").Append(key % SoftFleshDeformer.KeyStride).Append(" r ")
                  .Append((c.R[k] / torso * 100f).ToString("0.0")).Append("%  gap to skin ")
                  .Append((gap / torso * 100f).ToString("0.0")).Append("%  nearest vertex on ").Append(bone);
                if (prepared)
                {
                    Vector3 t = ContactTarget(bi, c, dentScale, squish, torso, band);
                    int sl = _dom[bi] < _boneSlot.Length ? _boneSlot[_dom[bi]] : -1;
                    float tm = sl >= 0 && _toMesh[sl] > 0f ? _toMesh[sl] : mpw;
                    sb.Append("  dent there ").Append((t.magnitude / tm / torso * 100f).ToString("0.00")).Append('%');
                    if (c.Self[k] && _handSkin[bi]) sb.Append(" (own hand skin: skipped)");
                    if (_lock[bi] <= 0f) sb.Append(" (seam: locked)");
                }
                else sb.Append("  (no contacts prepared this frame)");
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private void PrepareContacts(Contacts c, int active, int activeBoxes, float band)
        {
            _preparedFrame = Time.frameCount;
            RefreshRestIfBlendChanged();
            const int MA = SoftFleshDeformer.MaxActive, MB = SoftFleshDeformer.MaxBoxes;
            for (int slot = 0; slot < _slotCount; slot++)
            {
                _slotCapCount[slot] = 0;
                _slotBoxCount[slot] = 0;
                int bi = _slotBone[slot];
                Transform bone = _bones[bi];
                int row = slot * MA;
                if (bone == null)
                {
                    for (int a = 0; a < active; a++) _capR[row + a] = 0f;
                    continue;
                }
                Matrix4x4 m = _invBind[bi] * bone.worldToLocalMatrix;       // world -> mesh
                float toMesh = m.MultiplyVector(Vector3.up).magnitude;
                _toMesh[slot] = toMesh;
                Matrix4x4 meshToWorld = bone.localToWorldMatrix * _bind[bi];
                _meshToWorld[slot] = meshToWorld;
                Vector3 sc = _slotCenter[slot];
                float sr = _slotRadius[slot];

                for (int a = 0; a < active; a++)
                {
                    int k = _active[a];
                    Vector3 pa = m.MultiplyPoint3x4(c.A[k]), pb = m.MultiplyPoint3x4(c.B[k]);
                    float r = c.R[k] * toMesh;
                    _capA[row + a] = pa;
                    _capB[row + a] = pb;
                    _capR[row + a] = r;
                    float reach = r * BulgeOuter + _spacing * (FootprintSpacings + 1f) + sr;
                    if (SegmentPointSqr(pa, pb, sc) < reach * reach) _slotCaps[row + _slotCapCount[slot]++] = a;
                }

                if (activeBoxes == 0) continue;
                int brow = slot * MB;
                for (int a = 0; a < activeBoxes; a++)
                {
                    int b = _activeBox[a];
                    Matrix4x4 bm = StudioColliders.BoxWorldToLocal[b] * meshToWorld; // mesh -> box (world units)
                    _boxM[brow + a] = bm;
                    _boxInv[brow + a] = bm.inverse;
                    float reach = sr / toMesh + band;
                    if (BoxSigned(bm.MultiplyPoint3x4(sc), StudioColliders.BoxHalf[b]) < reach)
                        _slotBoxes[brow + _slotBoxCount[slot]++] = a;
                }
            }
        }

        /// <summary>Where this vertex wants to be pushed by everything touching it (mesh space).</summary>
        private Vector3 ContactTarget(int v, Contacts c, float dentScale, float squish, float torso, float band)
        {
            const int MA = SoftFleshDeformer.MaxActive, MB = SoftFleshDeformer.MaxBoxes;
            int s1 = _dom[v] < _boneSlot.Length ? _boneSlot[_dom[v]] : -1;
            if (s1 < 0) return Vector3.zero;
            int s2 = _dom2[v] >= 0 && _dom2[v] < _boneSlot.Length ? _boneSlot[_dom2[v]] : -1;
            float w1 = _domW[v], w2 = 1f - w1;
            int row1 = s1 * MA, row2 = s2 * MA;
            Vector3 p = _rest[v];
            Vector3 n = _weldN[v];
            float toMesh = _toMesh[s1];

            float dent = 0f, bulge = 0f;
            Vector3 spread = Vector3.zero, dentDir = -n;

            // ---- capsules (hands, bodies, Studio spheres/capsules)
            int count = _slotCapCount[s1];
            for (int j = 0; j < count; j++)
            {
                int a = _slotCaps[row1 + j];
                Vector3 pa = _capA[row1 + a], pb = _capB[row1 + a];
                float r = _capR[row1 + a];
                if (s2 >= 0 && _capR[row2 + a] > 0f)
                {
                    // Inverse of linear blend skinning, top two bones.
                    pa = pa * w1 + _capA[row2 + a] * w2;
                    pb = pb * w1 + _capB[row2 + a] * w2;
                    r = r * w1 + _capR[row2 + a] * w2;
                }
                if (r <= 0f) continue;
                int k = _active[a];
                if (c.Self[k] && _handSkin[v]) continue; // own fingers must not crush their own skin
                int part = c.Part[k];
                if (part >= 0 && (_region[v] < 0 || (SoftFleshDeformer.SelfMask[part] & (1 << _region[v])) == 0)) continue;
                Vector3 centre = ClosestOnSegment(pa, pb, p);
                Vector3 diff = p - centre;
                float d2 = diff.sqrMagnitude;
                bool selfPart = part >= 0;
                bool hand = c.IsHand(k);
                bool presser = c.IsPresser(k);
                float sp = Mathf.Min(_spacing, torso * toMesh * 0.06f);  // never trust a weird mesh beyond 6% of torso
                float foot = selfPart ? r : r + Mathf.Min(sp * FootprintSpacings, Mathf.Max(r * 1.5f, sp)); // pressed patch
                float ring = selfPart ? 0f : Mathf.Max(r * (BulgeOuter - 1f), sp * 1.5f);
                float outer = foot + ring;
                if (d2 >= outer * outer) continue;
                float dist = Mathf.Sqrt(d2);

                // Footprint: how far the collider dips below this vertex's tangent plane, faded out
                // sideways, so neighbouring vertices sink too even when the collider sits between them.
                float above = -Vector3.Dot(diff, n);                     // collider axis height over the skin
                float lateral = Mathf.Sqrt(Mathf.Max(0f, d2 - above * above));
                float footPen = 0f;
                // Only skin facing the collider. A finger that has sunk into the skin (posed into the breast)
                // pushes the skin under it down too, but only close to the finger, never on the far side.
                // above < 0: the finger's centre line is below this skin. Catch it when the finger is still
                // shallow; once caught (engaged) keep holding it down to the deepest a dent can go.
                bool handOk = presser && (above > -r * 1.2f || (_engaged[v] && above > -(r + torso * toMesh * MaxDentTorso * 1.5f)));
                if (!selfPart && lateral < foot && (above > 0f || handOk))
                {
                    float x = lateral / foot;
                    float fall = (1f - x * x);
                    footPen = (r - above) * fall * fall;
                }
                float inside = dist < r ? r - dist : 0f;

                if (inside > 0f || footPen > 0f)
                {
                    if (presser && footPen > 0f) _handHit = true;
                    float pen = Mathf.Max(inside, footPen);                 // how far the skin must sink
                    float penWorld = pen / toMesh;
                    if (penWorld > c.Pen[k])
                    {
                        c.Pen[k] = penWorld;
                        c.HitPoint[k] = _meshToWorld[s1].MultiplyPoint3x4(p);
                    }
                    float cap = hand ? Mathf.Max(r * 1.5f, sp) : Mathf.Max(r * DentCap, sp * 0.8f);
                    float t = Mathf.Min(SoftPen(pen, r * SoftEdge), cap) * dentScale;
                    // Her own parts meet halfway and flatten against each other, gently.
                    if (selfPart) t = Mathf.Min(pen * 0.5f, torso * toMesh * SelfCapTorso) * Mathf.Min(dentScale, 1.5f);
                    t = Mathf.Min(t, torso * toMesh * MaxDentTorso);
                    if (t > dent && selfPart)
                    {
                        dent = t;
                        dentDir = -n;
                        spread = Vector3.zero;
                    }
                    else if (t > dent)
                    {
                        dent = t;
                        // In front of the skin (a hand, a body pressing on it): dent straight in.
                        // Inside the body (something pushed in): move the skin out of its way instead.
                        float front = presser ? 1f : Mathf.Clamp01(Vector3.Dot(centre - p, n) / r * 2f + 0.5f); // pressers dent straight in
                        Vector3 away = dist > 1e-6f ? diff / dist : n;
                        dentDir = Normalized(-n * front + away * (1f - front), -n);
                        // squish: skin slides away from the contact centre across the surface
                        Vector3 tangent = diff - n * Vector3.Dot(diff, n);
                        float tl = tangent.magnitude;
                        spread = tl > 1e-6f ? tangent * (t * 0.35f * squish * front / tl) : Vector3.zero;
                    }
                }
                else if (squish > 0f && !selfPart)
                {
                    // bulge: a soft ring rises around a collider that is pressing in (sized by last frame)
                    float pressed = Mathf.Min(c.PrevPen[k] * toMesh, hand ? Mathf.Max(r * 1.5f, sp) : Mathf.Max(r * DentCap, sp * 0.8f));
                    if (pressed > 0f)
                    {
                        float u = Mathf.Clamp01((lateral - foot * 0.7f) / (outer - foot * 0.7f));
                        bulge += pressed * dentScale * squish * 0.5f * Mathf.Sin(u * Mathf.PI);
                    }
                }
            }

            // ---- Studio boxes
            int boxes = _slotBoxCount[s1];
            if (boxes > 0)
            {
                int brow1 = s1 * MB, brow2 = s2 * MB;
                float cap = torso * BoxCapTorso;
                for (int j = 0; j < boxes; j++)
                {
                    int a = _slotBoxes[brow1 + j];
                    int b = _activeBox[a];
                    Vector3 q = _boxM[brow1 + a].MultiplyPoint3x4(p);
                    if (s2 >= 0) q = q * w1 + _boxM[brow2 + a].MultiplyPoint3x4(p) * w2;
                    float sd = BoxSigned(q, StudioColliders.BoxHalf[b]);     // world units, < 0 inside
                    if (sd < 0f)
                    {
                        float pen = -sd;
                        if (pen > c.BoxPen[b])
                        {
                            c.BoxPen[b] = pen;
                            c.BoxHitPoint[b] = _meshToWorld[s1].MultiplyPoint3x4(p);
                        }
                        float t = Mathf.Min(Mathf.Min(SoftPen(pen, band * 0.25f), cap) * dentScale, torso * MaxDentTorso) * toMesh;
                        if (t > dent)
                        {
                            dent = t;
                            spread = Vector3.zero;
                            Matrix4x4 inv = _boxInv[brow1 + a];
                            // Same rule as capsules: box in front of the skin -> dent in,
                            // box inside the body -> push out through the nearest box face.
                            Vector3 boxCentre = inv.MultiplyPoint3x4(Vector3.zero);
                            float front = Vector3.Dot(boxCentre - p, n) > 0f ? 1f : 0f;
                            Vector3 face = inv.MultiplyVector(NearestFace(q, StudioColliders.BoxHalf[b]));
                            dentDir = front > 0f ? -n : Normalized(face, -n);
                        }
                    }
                    else if (sd < band && squish > 0f)
                    {
                        float pressed = Mathf.Min(c.BoxPrevPen[b], cap);
                        if (pressed > 0f)
                            bulge += pressed * toMesh * dentScale * squish * 0.3f * Mathf.Sin(sd / band * Mathf.PI);
                    }
                }
            }

            if (dent > 0f) return spread + dentDir * dent;
            if (bulge > 0f) return n * Mathf.Min(bulge, torso * 0.03f * toMesh * Mathf.Max(1f, dentScale));
            return Vector3.zero;
        }

        private static bool IsHandBone(string name)
        {
            return name.Contains("hand") || name.Contains("wrist") || name.Contains("forearm") || name.Contains("elbo") ||
                   name.Contains("index") || name.Contains("middle") || name.Contains("ring") ||
                   name.Contains("little") || name.Contains("thumb");
        }

        private static Vector3 Normalized(Vector3 v, Vector3 fallback)
        {
            float m = v.magnitude;
            return m > 1e-6f ? v / m : fallback;
        }

        /// <summary>Outward normal (box space) of the box face nearest to a point inside it.</summary>
        private static Vector3 NearestFace(Vector3 q, Vector3 half)
        {
            float dx = half.x - Mathf.Abs(q.x), dy = half.y - Mathf.Abs(q.y), dz = half.z - Mathf.Abs(q.z);
            if (dx <= dy && dx <= dz) return new Vector3(q.x >= 0f ? 1f : -1f, 0f, 0f);
            if (dy <= dz) return new Vector3(0f, q.y >= 0f ? 1f : -1f, 0f);
            return new Vector3(0f, 0f, q.z >= 0f ? 1f : -1f);
        }

        /// <summary>Penetration with a rounded start, so dents have no hard rim.</summary>
        private static float SoftPen(float pen, float soft)
        {
            if (soft <= 0f) return pen;
            return pen < soft ? pen * pen / (2f * soft) : pen - soft * 0.5f;
        }

        private static Vector3 ClosestOnSegment(Vector3 a, Vector3 b, Vector3 p)
        {
            Vector3 ab = b - a;
            float l2 = ab.sqrMagnitude;
            if (l2 < 1e-12f) return a;
            float t = Vector3.Dot(p - a, ab) / l2;
            return a + ab * (t < 0f ? 0f : t > 1f ? 1f : t);
        }

        private static float SegmentPointSqr(Vector3 a, Vector3 b, Vector3 p)
        {
            return (p - ClosestOnSegment(a, b, p)).sqrMagnitude;
        }

        /// <summary>Squared distance from a segment to an AABB (conservative: tests both ends and the middle).</summary>
        private static float SegmentBoundsSqr(Bounds bounds, Vector3 a, Vector3 b)
        {
            float d = bounds.SqrDistance(a);
            float e = bounds.SqrDistance(b);
            float m = bounds.SqrDistance((a + b) * 0.5f);
            float best = d < e ? d : e;
            if (m < best) best = m;
            if (best > 0f) best = Mathf.Max(0f, Mathf.Sqrt(best) - (b - a).magnitude * 0.25f);
            return best * best;
        }

        /// <summary>Signed distance from a point to a box centred at the origin (negative inside).</summary>
        private static float BoxSigned(Vector3 q, Vector3 half)
        {
            float x = Mathf.Abs(q.x) - half.x, y = Mathf.Abs(q.y) - half.y, z = Mathf.Abs(q.z) - half.z;
            float ox = x > 0f ? x : 0f, oy = y > 0f ? y : 0f, oz = z > 0f ? z : 0f;
            float outside = Mathf.Sqrt(ox * ox + oy * oy + oz * oz);
            float inside = Mathf.Min(Mathf.Max(x, Mathf.Max(y, z)), 0f);
            return outside + inside;
        }

        /// <summary>Exact original vertices and normals back on the clone (used before sleeping).</summary>
        private void WriteRest()
        {
            bool crease = _hasCrease && _creaseApplied > 0f;
            for (int i = 0; i < N; i++)
            {
                _disp[i] = crease ? _creaseOff[i] : Vector3.zero;
                _dent[i] = Vector3.zero;
                _engaged[i] = false;
                _dentVel[i] = Vector3.zero;
            }
            for (int i = 0; i < N; i++) _outV[i] = crease ? _base[i] + _disp[_weld[i]] : _base[i];
            _clone.SetVertices(_outV);
            if (_hasNormals)
            {
                if (crease) UpdateNormals(); // the fold's shading stays while asleep
                else for (int i = 0; i < N; i++) _outN[i] = _baseN[i];
                _clone.SetNormals(_outN);
            }
            _liveDents = 0;
            _normalsDirty = false;
            Deformed = false;
        }

        /// <summary>
        /// Seam-safe replacement for RecalculateNormals: face normals are accumulated on welded vertices,
        /// and only the change from the rest shape is added to the original (authored) normals.
        /// </summary>
        private void UpdateNormals()
        {
            AccumulateNormals(true, _accN);
            for (int i = 0; i < N; i++)
            {
                int c = _weld[i];
                Vector3 n = _baseN[i] + (_accN[c] - _restAccN[c]) * ShadeBoost;
                float m2 = n.sqrMagnitude;
                _outN[i] = m2 > 1e-12f ? n / Mathf.Sqrt(m2) : _baseN[i];
            }
        }

        private void AccumulateNormals(bool deformed, Vector3[] acc)
        {
            for (int k = 0; k < _canonCount; k++) acc[_canon[k]] = Vector3.zero;
            for (int t = 0; t + 2 < _tris.Length; t += 3)
            {
                int a = _weld[_tris[t]], b = _weld[_tris[t + 1]], c = _weld[_tris[t + 2]];
                Vector3 pa = _rest[a], pb = _rest[b], pc = _rest[c];
                if (deformed)
                {
                    pa += _disp[a];
                    pb += _disp[b];
                    pc += _disp[c];
                }
                Vector3 n = Vector3.Cross(pb - pa, pc - pa);
                acc[a] += n;
                acc[b] += n;
                acc[c] += n;
            }
            for (int k = 0; k < _canonCount; k++)
            {
                int c = _canon[k];
                float m2 = acc[c].sqrMagnitude;
                acc[c] = m2 > 1e-20f ? acc[c] / Mathf.Sqrt(m2) : Vector3.zero;
            }
        }

        /// <summary>
        /// Blendshapes (facial expressions, mouth shapes) move the real surface. Rebuild the rest
        /// positions contact tests use whenever any weight changed.
        /// </summary>
        private void RefreshRestIfBlendChanged()
        {
            int shapes = _blend.Length;
            for (int i = 0; i < shapes; i++)
            {
                float wgt = _r.GetBlendShapeWeight(i);
                if (Mathf.Abs(wgt - _blend[i]) > 0.01f)
                {
                    _blend[i] = wgt;
                    _restDirty = true;
                }
            }
            if (!_restDirty) return;
            _restDirty = false;

            for (int i = 0; i < N; i++) _rest[i] = _base[i];
            for (int sh = 0; sh < shapes; sh++)
            {
                float wgt = _blend[sh];
                if (wgt <= 0.01f) continue;
                int frame = _original.GetBlendShapeFrameCount(sh) - 1;
                if (frame < 0) continue;
                float full = _original.GetBlendShapeFrameWeight(sh, frame);
                if (full <= 0f) continue;
                _original.GetBlendShapeFrameVertices(sh, frame, _dV, _dN, _dT);
                float f = wgt / full;
                for (int i = 0; i < N; i++) _rest[i] += _dV[i] * f;
            }
            if (_hasNormals) AccumulateNormals(false, _restAccN);
        }

        private static void CountEdge(Dictionary<long, int> edges, int a, int b)
        {
            if (a == b) return;
            long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            int n;
            edges.TryGetValue(key, out n);
            edges[key] = n + 1;
        }

        private static void TopTwo(BoneWeight w, out int first, out int second, out float firstShare)
        {
            int b1 = -1, b2 = -1;
            float m1 = -1f, m2 = -1f;
            Consider(w.boneIndex0, w.weight0, ref b1, ref m1, ref b2, ref m2);
            Consider(w.boneIndex1, w.weight1, ref b1, ref m1, ref b2, ref m2);
            Consider(w.boneIndex2, w.weight2, ref b1, ref m1, ref b2, ref m2);
            Consider(w.boneIndex3, w.weight3, ref b1, ref m1, ref b2, ref m2);
            first = b1 < 0 ? 0 : b1;
            if (b2 < 0 || m2 < 0.05f) { second = -1; firstShare = 1f; return; }
            second = b2;
            firstShare = m1 / (m1 + m2);
        }

        private static void Consider(int bone, float weight, ref int b1, ref float m1, ref int b2, ref float m2)
        {
            if (weight <= 0f) return;
            if (weight > m1) { b2 = b1; m2 = m1; b1 = bone; m1 = weight; }
            else if (weight > m2) { b2 = bone; m2 = weight; }
        }

        private static void AddGroup(float[] sums, int[] boneGroup, int bone, float weight)
        {
            if (weight <= 0f || bone < 0 || bone >= boneGroup.Length) return;
            int g = boneGroup[bone];
            if (g >= 0) sums[g] += weight;
        }
    }
}
