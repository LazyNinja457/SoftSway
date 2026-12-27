using System.Collections.Generic;
using UnityEngine;

namespace SoftSway
{
    /// <summary>
    /// Mesh-level soft flesh for one character: Touch / Dent, Face Wobble and Limb Jelly.
    ///
    /// Safety rules (see CLAUDE.md):
    ///  - The body / face sharedMesh is cloned per character (MarkDynamic) and the original is put back
    ///    on disable, so characters sharing the base mesh are never affected.
    ///  - Vertices are welded by position, so UV-seam duplicates always move together; open boundary
    ///    edges (neck, wrists, ankles, lips) are locked to zero with a two-ring soft falloff.
    ///  - Only the skin meshes o_body_a and cf_O_face are touched; eyes, lashes, teeth etc. never are.
    ///  - Face blendshape weights are polled and the rest pose is rebuilt whenever they change.
    ///  - When nothing touches the skin and every spring and dent has settled, it sleeps: no vertex
    ///    loops, no normal work, no mesh upload.
    ///  - Everything is pre-allocated when a mesh is cloned; per-frame code allocates nothing.
    /// </summary>
    internal sealed class SoftFleshDeformer
    {
        internal const int MaxIndenters = 32;  // all touch points in the scene considered per frame
        internal const int MaxActive = 8;      // touch points actually inside one mesh's bounds

        // Spring groups. Weights come from the game's own skin weights for these bones.
        internal const int SpringThighL = 0, SpringThighR = 1, SpringCalfL = 2, SpringCalfR = 3,
                           SpringArmL = 4, SpringArmR = 5, SpringCheekL = 6, SpringCheekR = 7, SpringCount = 8;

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
        };

        //                                 thigh  thigh  calf  calf  arm   arm   cheek cheek
        private static readonly float[] Freq = { 3.2f, 3.2f, 4.2f, 4.2f, 3.6f, 3.6f, 5.5f, 5.5f };
        private static readonly float[] Ratio = { 0.22f, 0.22f, 0.25f, 0.25f, 0.24f, 0.24f, 0.30f, 0.30f };
        private static readonly float[] MaxLen = { 0.022f, 0.022f, 0.014f, 0.014f, 0.016f, 0.016f, 0.007f, 0.007f }; // x torso length

        internal const string BodyMeshName = "o_body_a";
        internal const string FaceMeshName = "cf_O_face";
        private static readonly string[] NeverDeform = { "cf_O_eyeball", "cf_O_eyelash", "cf_O_tooth" };

        // Touch points on every character's hands: (bone A, bone B, t, radius x torso length).
        private static readonly string[] TouchA = { "cf_j_index03_L", "cf_j_middle03_L", "cf_j_thumb03_L", "cf_j_hand_L",
                                                     "cf_j_index03_R", "cf_j_middle03_R", "cf_j_thumb03_R", "cf_j_hand_R" };
        private static readonly string[] TouchB = { null, null, null, "cf_j_middle01_L", null, null, null, "cf_j_middle01_R" };
        private static readonly float[] TouchT = { 0f, 0f, 0f, 0.55f, 0f, 0f, 0f, 0.55f };
        private static readonly float[] TouchRadius = { 0.035f, 0.035f, 0.038f, 0.09f, 0.035f, 0.035f, 0.038f, 0.09f };

        private readonly ChaControl _cha;
        private readonly FleshSpring[] _springs = new FleshSpring[SpringCount];
        private readonly Transform[] _touchA = new Transform[TouchA.Length];
        private readonly Transform[] _touchB = new Transform[TouchA.Length];
        private Transform _hips, _neck;

        private FleshMesh _body, _face;
        private int _nextSearchFrame;
        private int _searchesLeft = SearchAttempts; // bounded, so a mesh that cannot be cloned never causes per-frame work
        private const int SearchAttempts = 4;
        private bool _wake;

        // Scene-wide touch points gathered each frame (pre-allocated).
        private readonly Vector3[] _indPos = new Vector3[MaxIndenters];
        private readonly float[] _indRad = new float[MaxIndenters];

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
        public void KickCheeks(float strength)
        {
            Vector3 v = (_cha != null ? _cha.transform.up : Vector3.up) * (BodyScale * 0.9f * strength);
            _springs[SpringCheekL].Kick(v);
            _springs[SpringCheekR].Kick(v * 0.85f); // slightly asymmetric reads more natural
            _wake = true;
        }

        /// <summary>Writes this character's hand touch points into a shared buffer. Returns the new count.</summary>
        public int CollectTouchPoints(Vector3[] pos, float[] rad, int count)
        {
            float scale = BodyScale;
            for (int i = 0; i < _touchA.Length && count < pos.Length; i++)
            {
                Transform a = _touchA[i];
                if (a == null) continue;
                Transform b = _touchB[i];
                pos[count] = b == null ? a.position : Vector3.LerpUnclamped(a.position, b.position, TouchT[i]);
                rad[count] = TouchRadius[i] * scale;
                count++;
            }
            return count;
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

            // Springs (cheap: eight points, no per-vertex work).
            bool limbs = s.LimbEnabled && s.LimbAmount > 0f;
            bool face = s.FaceEnabled && s.FaceAmount > 0f;
            for (int i = 0; i < SpringCount; i++)
            {
                bool cheek = i >= SpringCheekL;
                bool on = cheek ? face : limbs;
                float amount = cheek ? s.FaceAmount : s.LimbAmount;
                _springs[i].Step(on, dt, Freq[i], Ratio[i], MaxLen[i] * scale * amount, amount, scale);
            }

            int indCount = 0;
            if (s.TouchEnabled && s.TouchDepth > 0f)
                indCount = GatherTouchPoints(s.TouchSelf ? null : self);

            bool wake = _wake;
            _wake = false;
            if (_body != null) _body.Tick(s, _springs, _indPos, _indRad, indCount, dt, wake);
            if (_face != null) _face.Tick(s, _springs, _indPos, _indRad, indCount, dt, wake);
        }

        /// <summary>Puts the game's original meshes back and frees the clones.</summary>
        public void Restore()
        {
            if (_body != null) { _body.Dispose(); _body = null; }
            if (_face != null) { _face.Dispose(); _face = null; }
            for (int i = 0; i < SpringCount; i++) _springs[i].Reset();
            _searchesLeft = SearchAttempts;
        }

        private int GatherTouchPoints(SoftSwayController exclude)
        {
            int count = 0;
            List<SoftSwayController> all = SoftSwayController.All;
            for (int i = 0; i < all.Count && count < MaxIndenters; i++)
            {
                SoftSwayController c = all[i];
                if (c == null || c == exclude || c.Flesh == null || c.ChaControl == null) continue;
                if (!c.ChaControl.visibleAll) continue;
                count = c.Flesh.CollectTouchPoints(_indPos, _indRad, count);
            }
            return count;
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
            for (int i = 0; i < TouchA.Length; i++)
            {
                _touchA[i] = FindDeep(root, TouchA[i]);
                _touchB[i] = TouchB[i] == null ? null : FindDeep(root, TouchB[i]);
            }
        }

        private static SkinnedMeshRenderer FindRenderer(GameObject root, string name)
        {
            if (root == null) return null;
            SkinnedMeshRenderer[] all = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                SkinnedMeshRenderer r = all[i];
                if (r == null || r.name != name || IsNeverDeform(r.name)) continue;
                return r;
            }
            return null;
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

        public void Step(bool on, float dt, float freq, float ratio, float maxLen, float gain, float scale)
        {
            if (!on || Anchor == null)
            {
                if (_init) Reset();
                return;
            }

            Vector3 p = Anchor.position;
            if (!_init || (p - _last).sqrMagnitude > scale * scale * 0.25f) // first frame or teleport
            {
                _mass = p;
                _vel = Vector3.zero;
                _init = true;
            }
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
        private const float DentMax = 0.6f;    // max dent depth as a fraction of the touch radius

        public int N;
        public bool Deformed;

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
        private Matrix4x4[] _invBind;
        private int[] _dom;         // most-weighted bone per vertex
        private int[] _dom2;        // second bone (-1 none), blended so dents sit right at bent joints
        private float[] _domW;      // share of _dom between the two
        private int[] _boneSlot;    // bone index -> slot in the per-frame touch tables (-1 unused)
        private int[] _slotBone;
        private int _slotCount;

        private sbyte[] _group;     // spring group per vertex (-1 none)
        private float[] _groupW;
        private readonly int[] _groupBone = new int[SoftFleshDeformer.SpringCount];
        private readonly bool[] _groupHere = new bool[SoftFleshDeformer.SpringCount];
        private readonly Vector3[] _groupOff = new Vector3[SoftFleshDeformer.SpringCount];
        private readonly bool[] _groupLive = new bool[SoftFleshDeformer.SpringCount];

        private float[] _dent, _dentVel;
        private Vector3[] _disp;
        private int _liveDents;
        private bool _normalsDirty;

        private Vector3[] _accN, _restAccN;

        private Vector3[] _indMesh;  // touch point per (slot, active indenter) in mesh space
        private float[] _indRad;
        private readonly int[] _active = new int[SoftFleshDeformer.MaxActive];

        private float[] _blend;      // last seen blendshape weights
        private Vector3[] _dV, _dN, _dT;
        private bool _restDirty = true;

        public bool Valid { get { return _r != null && _clone != null && _r.sharedMesh == _clone; } }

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
            Matrix4x4[] bind = src.bindposes;
            _invBind = new Matrix4x4[bind.Length];
            for (int i = 0; i < bind.Length; i++) _invBind[i] = bind[i].inverse;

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

            var sums = new float[SoftFleshDeformer.SpringCount];
            for (int i = 0; i < N; i++)
            {
                if (w == null || w.Length != N) { _dom[i] = 0; _dom2[i] = -1; _domW[i] = 1f; _group[i] = -1; continue; }
                BoneWeight bw = w[i];
                TopTwo(bw, out _dom[i], out _dom2[i], out _domW[i]);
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

            // touch tables only for bones that actually dominate some vertex
            _boneSlot = new int[boneCount];
            for (int b = 0; b < boneCount; b++) _boneSlot[b] = -1;
            var slots = new List<int>();
            for (int i = 0; i < N; i++)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    int b = pass == 0 ? _dom[i] : _dom2[i];
                    if (b < 0 || b >= boneCount || _boneSlot[b] >= 0) continue;
                    _boneSlot[b] = slots.Count;
                    slots.Add(b);
                }
            }
            _slotBone = slots.ToArray();
            _slotCount = _slotBone.Length;
            _indMesh = new Vector3[Mathf.Max(1, _slotCount) * SoftFleshDeformer.MaxActive];
            _indRad = new float[Mathf.Max(1, _slotCount) * SoftFleshDeformer.MaxActive];

            // ---- simulation and output buffers
            _rest = (Vector3[])_base.Clone();
            _dent = new float[N];
            _dentVel = new float[N];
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

        public void Tick(FleshSettings s, FleshSpring[] springs, Vector3[] indPos, float[] indRad, int indCount,
                         float dt, bool wake)
        {
            if (!Valid) return;

            // Which spring groups on this mesh are moving, and their offset in mesh space.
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

            // Touch points close enough to this mesh to matter.
            int active = 0;
            if (indCount > 0)
            {
                Bounds bounds = _r.bounds;
                for (int k = 0; k < indCount && active < _active.Length; k++)
                    if (bounds.SqrDistance(indPos[k]) < indRad[k] * indRad[k]) _active[active++] = k;
            }

            // Sleep: nothing pressing, every spring and dent settled.
            if (active == 0 && !anySpring && _liveDents == 0 && !wake)
            {
                if (Deformed) WriteRest();
                return;
            }

            if (active > 0)
            {
                RefreshRestIfBlendChanged();
                for (int slot = 0; slot < _slotCount; slot++)
                {
                    Transform bone = _bones[_slotBone[slot]];
                    int row = slot * SoftFleshDeformer.MaxActive;
                    if (bone == null)
                    {
                        for (int a = 0; a < active; a++) _indRad[row + a] = 0f;
                        continue;
                    }
                    Matrix4x4 m = _invBind[_slotBone[slot]] * bone.worldToLocalMatrix;
                    float toMesh = m.MultiplyVector(Vector3.up).magnitude;
                    for (int a = 0; a < active; a++)
                    {
                        _indMesh[row + a] = m.MultiplyPoint3x4(indPos[_active[a]]);
                        _indRad[row + a] = indRad[_active[a]] * toMesh;
                    }
                }
            }

            float depth = s.TouchDepth * DentMax;
            float f = 0.8f + 3.2f * s.TouchRecovery;        // recovery frequency, Hz
            float w = 2f * Mathf.PI * f;
            float kRec = w * w, cRec = 2f * 0.45f * w;
            bool dentsWanted = s.TouchEnabled;

            int live = 0;
            for (int k = 0; k < _canonCount; k++)
            {
                int v = _canon[k];
                float lockW = _lock[v];
                if (lockW <= 0f) { _disp[v] = Vector3.zero; continue; }

                Vector3 d = Vector3.zero;

                // ---- Touch / Dent
                float x = _dent[v], vel = _dentVel[v];
                if (active > 0 || x != 0f || vel != 0f)
                {
                    float target = 0f;
                    if (active > 0 && dentsWanted)
                    {
                        int slot = _dom[v] < _boneSlot.Length ? _boneSlot[_dom[v]] : -1;
                        int slot2 = _dom2[v] >= 0 && _dom2[v] < _boneSlot.Length ? _boneSlot[_dom2[v]] : -1;
                        if (slot >= 0)
                        {
                            int row = slot * SoftFleshDeformer.MaxActive;
                            int row2 = slot2 * SoftFleshDeformer.MaxActive;
                            float w1 = _domW[v], w2 = 1f - w1;
                            Vector3 p = _rest[v];
                            for (int a = 0; a < active; a++)
                            {
                                float r = _indRad[row + a];
                                Vector3 centre = _indMesh[row + a];
                                if (slot2 >= 0 && _indRad[row2 + a] > 0f)
                                {
                                    // Inverse of linear blend skinning, top two bones.
                                    centre = centre * w1 + _indMesh[row2 + a] * w2;
                                    r = r * w1 + _indRad[row2 + a] * w2;
                                }
                                if (r <= 0f) continue;
                                Vector3 diff = p - centre;
                                float d2 = diff.sqrMagnitude;
                                if (d2 >= r * r) continue;
                                float q = 1f - Mathf.Sqrt(d2) / r;           // 0 at rim, 1 at centre
                                float t = r * depth * q * q * (3f - 2f * q);  // smoothstep falloff
                                if (t > target) target = t;
                            }
                        }
                        target *= lockW;
                    }

                    if (target >= x)
                    {
                        x = target;   // the skin never lets a finger pass through
                        vel = 0f;
                    }
                    else if (dt > 0f)
                    {
                        vel += ((target - x) * kRec - vel * cRec) * dt;
                        x += vel * dt;
                    }

                    if (target == 0f && Mathf.Abs(x) < 1e-6f && Mathf.Abs(vel) < 1e-5f)
                    {
                        x = 0f;
                        vel = 0f;
                    }
                    else live++;

                    _dent[v] = x;
                    _dentVel[v] = vel;
                    d -= _weldN[v] * x;
                }

                // ---- Limb Jelly / Face Wobble
                int g = _group[v];
                if (g >= 0 && _groupLive[g]) d += _groupOff[g] * (_groupW[v] * lockW);

                _disp[v] = d;
            }
            _liveDents = live;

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

        /// <summary>Exact original vertices and normals back on the clone (used before sleeping).</summary>
        private void WriteRest()
        {
            for (int i = 0; i < N; i++)
            {
                _outV[i] = _base[i];
                _disp[i] = Vector3.zero;
                _dent[i] = 0f;
                _dentVel[i] = 0f;
            }
            _clone.SetVertices(_outV);
            if (_hasNormals)
            {
                for (int i = 0; i < N; i++) _outN[i] = _baseN[i];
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
                Vector3 n = _baseN[i] + (_accN[c] - _restAccN[c]);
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
        /// positions touch tests use whenever any weight changed.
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
