using System.Collections.Generic;
using ExtensibleSaveFormat;
using KKAPI;
using KKAPI.Chara;
using UnityEngine;

namespace SoftSway
{
    public enum WearState { Naked = 0, Bra = 1, Top = 2, BraAndTop = 3 }

    /// <summary>One per character. Owns that character's settings and keeps the native chains in sync.</summary>
    public sealed class SoftSwayController : CharaCustomFunctionController
    {
        private const string DataKey = "settings";

        internal static readonly List<SoftSwayController> All = new List<SoftSwayController>();

        public CharacterSettings Settings = new CharacterSettings();

        private NativeChainApplier _applier;
        private SoftFleshDeformer _flesh;

        /// <summary>Mesh soft-body (Touch / Dent, Face Wobble, Limb Jelly). Null until the first reload.</summary>
        internal SoftFleshDeformer Flesh { get { return _flesh; } }
        private HandPush _push;
        internal HandPush Push { get { return _push; } }

        // Impulse triggers (Breast, Butt, Cheek). Runtime only, never saved to the card.
        public const int ImpulseBreast = 0, ImpulseButt = 1, ImpulseCheek = 2;
        private readonly bool[] _impulse = new bool[3];

        // Created once per character so applying in LateUpdate allocates nothing.
        private readonly BoneValues[] _breastBuffer = NewBuffer(Region.Breast);
        private readonly BoneValues[] _buttBuffer = NewBuffer(Region.Butt);
        private bool _dirty = true;
        private bool _hadCardData;
        private bool _touched;

        // Last state the chains were built for; any change triggers a re-apply.
        private WearState _lastWear = (WearState)(-1);
        private int _lastSizeBucket = -1;

        public WearState CurrentWear { get; private set; }
        public float CurrentSize { get; private set; }
        public bool IsMale { get { return ChaControl != null && ChaControl.sex == 0; } }
        public bool HasChains { get { return NativeChainApplier.HasChains(ChaControl); } }

        /// <summary>True while this plugin owns the breast chain (the game's ReCalc is blocked).</summary>
        public bool OwnsBreasts
        {
            get { return Settings.Enabled && Settings.Breast.Enabled && _applier != null && _applier.BreastApplied; }
        }

        public string DisplayName
        {
            get
            {
                string n = null;
                try { n = ChaControl.fileParam.fullname; } catch { }
                if (string.IsNullOrEmpty(n)) n = ChaControl != null ? ChaControl.name : "?";
                return IsMale ? n + " (M)" : n;
            }
        }

        protected override void OnDestroy()
        {
            if (_push != null) { _push.Remove(); _push = null; }
            All.Remove(this);
            if (_flesh != null) _flesh.Restore();
            base.OnDestroy();
        }

        /// <summary>Call after editing Settings from code or UI.</summary>
        public void MarkChanged()
        {
            _touched = true;
            _dirty = true;
        }

        protected override void OnReload(GameMode currentGameMode)
        {
            if (!All.Contains(this)) All.Add(this);

            // Put the previous card's chains back before taking over the new ones.
            if (_applier != null) _applier.RestoreAll();
            _applier = new NativeChainApplier(ChaControl);
            if (_flesh != null) _flesh.Restore(); // original meshes back before the new card loads
            _flesh = new SoftFleshDeformer(ChaControl);
            if (_push != null) _push.Remove();
            _push = new HandPush(ChaControl);
            for (int i = 0; i < _impulse.Length; i++) _impulse[i] = false;

            PluginData data = GetExtendedData();
            _hadCardData = data != null && data.data != null && data.data.ContainsKey(DataKey);
            _touched = false;

            if (_hadCardData)
            {
                Settings = CharacterSettings.FromDictionary(data.data[DataKey] as Dictionary<string, object>
                                                            ?? ToStringDict(data.data[DataKey]));
            }
            else
            {
                Settings = SoftSwayPlugin.DefaultSettings.Clone();
                bool auto = SoftSwayPlugin.AutoEnable.Value;
                if (IsMale && SoftSwayPlugin.MalesOffByDefault.Value) auto = false;
                Settings.Enabled = auto;
            }

            _lastWear = (WearState)(-1);
            _lastSizeBucket = -1;
            _dirty = true;
        }

        protected override void OnCardBeingSaved(GameMode currentGameMode)
        {
            // Keep cards clean: only write data when the plugin is actually in use for this character.
            if (!Settings.Enabled && !_hadCardData && !_touched)
            {
                SetExtendedData(null);
                return;
            }
            var data = new PluginData { version = CharacterSettings.DataVersion };
            data.data[DataKey] = Settings.ToDictionary();
            SetExtendedData(data);
        }

        private FleshSettings _fleshSettings;
        private int _fleshFrame = -1, _fleshDone = -1;
        private static bool _hooked;

        /// <summary>
        /// Unity's own per-camera callback (no patching): the first camera of each frame runs every character's
        /// soft flesh once, after all LateUpdates, so fingers are measured where they are drawn.
        /// </summary>
        private static void FleshBeforeRender(Camera cam)
        {
            int frame = Time.frameCount;
            for (int i = 0; i < All.Count; i++)
            {
                SoftSwayController c = All[i];
                if (c == null || c._flesh == null || c._fleshFrame != frame || c._fleshDone == frame) continue;
                c._fleshDone = frame;
                try { c._flesh.Tick(c._fleshSettings, c); }
                catch (System.Exception e) { SoftSwayPlugin.Log.LogWarning("Soft flesh: " + e.Message); }
            }
        }

        private void LateUpdate()
        {
            // Character maker: never soft flesh, even while the character is still loading.
            if (KKAPI.Maker.MakerAPI.InsideMaker)
            {
                if (_flesh != null) _flesh.Restore();
                _fleshSettings = null;
            }
            if (ChaControl == null || !ChaControl.loadEnd || _applier == null) return;

            bool on = Settings.Enabled && SoftSwayPlugin.MasterSwitch.Value;
            // Soft flesh runs just before the camera draws (see FleshBeforeRender): Studio FK, KKPE and
            // other pose tools move the hand bones late in the frame, after this LateUpdate.
            // Never in the character maker: the original body mesh is shown there, untouched.
            _fleshSettings = on && !KKAPI.Maker.MakerAPI.InsideMaker ? Settings.Flesh : null;
            _fleshFrame = Time.frameCount;
            HandPush.SyncFrame(); // once per frame for everyone
            if (!_hooked) { Camera.onPreCull += FleshBeforeRender; _hooked = true; }

            CurrentWear = DetectWear();
            CurrentSize = DetectBreastSize();
            int sizeBucket = Mathf.RoundToInt(CurrentSize * 50f); // ignore sub-2% jitter while dragging sliders

            if (!_dirty && CurrentWear == _lastWear && sizeBucket == _lastSizeBucket) return;

            _lastWear = CurrentWear;
            _lastSizeBucket = sizeBucket;
            _dirty = false;
            Apply();
        }

        private void Apply()
        {
            if (!HasChains) return; // low-poly or not loaded yet; LateUpdate retries when state changes

            bool on = Settings.Enabled && SoftSwayPlugin.MasterSwitch.Value;

            if (on && Settings.Breast.Enabled)
                _applier.ApplyBreast(FillBones(Region.Breast, Settings.Breast, _breastBuffer), PhysicsMapper.Gravity(Settings.Breast));
            else
                _applier.RestoreBreast();

            if (on && Settings.Butt.Enabled)
                _applier.ApplyButt(FillBones(Region.Butt, Settings.Butt, _buttBuffer), PhysicsMapper.Gravity(Settings.Butt));
            else
                _applier.RestoreButt();
        }

        /// <summary>
        /// The exact values that are (or would be) sent to the game for a region right now.
        /// Allocates a fresh array: for the UI only, never call it from Update/LateUpdate.
        /// </summary>
        public BoneValues[] ComputeBones(Region region, bool ignoreManual = false)
        {
            RegionSettings s = Settings.Get(region);
            if (ignoreManual && s.Manual)
            {
                s = s.Clone(region);
                s.Manual = false;
            }
            return FillBones(region, s, NewBuffer(region));
        }

        /// <summary>Compute a region's values into an existing buffer (no allocation).</summary>
        private BoneValues[] FillBones(Region region, RegionSettings s, BoneValues[] buffer)
        {
            float mul = 1f;
            if (region == Region.Breast)
            {
                if (CurrentWear == WearState.Bra) mul = s.BraBounce;
                else if (CurrentWear == WearState.Top) mul = s.TopBounce;
                else if (CurrentWear == WearState.BraAndTop) mul = Mathf.Min(s.BraBounce, s.TopBounce);
            }
            for (int i = 0; i < buffer.Length; i++)
                PhysicsMapper.ComputeInto(region, i, s, mul, CurrentSize, buffer[i]);
            return buffer;
        }

        private static BoneValues[] NewBuffer(Region region)
        {
            var buffer = new BoneValues[PhysicsMapper.BoneNames(region).Length];
            for (int i = 0; i < buffer.Length; i++) buffer[i] = new BoneValues();
            return buffer;
        }

        private WearState DetectWear()
        {
            // Unlike checking clothesState alone, also require the item to exist,
            // so "no top equipped" counts as not wearing one.
            bool bra = IsWorn((int)ChaFileDefine.ClothesKind.bra);
            bool top = IsWorn((int)ChaFileDefine.ClothesKind.top);
            if (bra && top) return WearState.BraAndTop;
            if (bra) return WearState.Bra;
            if (top) return WearState.Top;
            return WearState.Naked;
        }

        private bool IsWorn(int kind)
        {
            try
            {
                byte[] state = ChaControl.fileStatus.clothesState;
                GameObject[] objs = ChaControl.objClothes;
                if (state == null || kind >= state.Length || state[kind] != 0) return false;
                return objs == null || kind >= objs.Length || objs[kind] != null;
            }
            catch { return false; }
        }

        private float DetectBreastSize()
        {
            try
            {
                float[] shape = ChaControl.fileBody.shapeValueBody;
                const int bustSizeIndex = 1; // ChaFileDefine body shape index for "Breast size"
                if (shape != null && shape.Length > bustSizeIndex)
                    return Mathf.Clamp01(shape[bustSizeIndex]);
            }
            catch { }
            return 0.5f;
        }

        private static Dictionary<string, object> ToStringDict(object o)
        {
            // MessagePack can hand back Dictionary<object, object> for nested maps.
            var result = new Dictionary<string, object>();
            var generic = o as System.Collections.IDictionary;
            if (generic == null) return result;
            foreach (System.Collections.DictionaryEntry e in generic)
                if (e.Key != null) result[e.Key.ToString()] = e.Value;
            return result;
        }

        internal static SoftSwayController FindByBustSoft(BustSoft soft)
        {
            for (int i = 0; i < All.Count; i++)
                if (All[i] != null && All[i].ChaControl != null && ReferenceEquals(All[i].ChaControl.bustSoft, soft))
                    return All[i];
            return null;
        }

        internal static SoftSwayController FindByBustGravity(BustGravity gravity)
        {
            for (int i = 0; i < All.Count; i++)
                if (All[i] != null && All[i].ChaControl != null && ReferenceEquals(All[i].ChaControl.bustGravity, gravity))
                    return All[i];
            return null;
        }

        /// <summary>
        /// Called by Timeline while scrubbing/playing. Chains are rebuilt only when a chain value changed
        /// (rebuilding resets the game's simulation), the mesh deformer is woken either way.
        /// </summary>
        internal void MarkTimelineDirty(bool chains)
        {
            _touched = true;
            if (chains) _dirty = true;
            if (_flesh != null) _flesh.Wake();
        }

        public bool GetImpulse(int which) { return _impulse[which]; }

        /// <summary>
        /// Rising-edge trigger: only a false -> true change fires, so a Timeline keyframe held "on"
        /// gives exactly one velocity spike instead of a continuous force.
        /// </summary>
        public void SetImpulse(int which, bool value)
        {
            bool fire = value && !_impulse[which];
            _impulse[which] = value;
            if (fire) FireImpulse(which, 1f);
        }

        /// <summary>One velocity spike right now (UI "poke" buttons and Timeline triggers).</summary>
        public void FireImpulse(int which, float strength)
        {
            if (ChaControl == null || !Settings.Enabled || !SoftSwayPlugin.MasterSwitch.Value) return;
            float scale = _flesh != null ? _flesh.BodyScale : 0.5f;
            Vector3 up = ChaControl.transform.up;
            if (which == ImpulseBreast && _applier != null) _applier.Kick(true, up * (scale * 0.03f * strength));
            else if (which == ImpulseButt)
            {
                if (_applier != null) _applier.Kick(false, up * (scale * 0.025f * strength));
                if (_flesh != null) _flesh.KickButt(strength, up);
            }
            else if (which == ImpulseCheek && _flesh != null) _flesh.KickCheeks(strength);
        }

        /// <summary>Velocity spike on the breast or butt jiggle bones from a hit (Impact Ripple).</summary>
        internal void KickChains(bool breast, Vector3 worldDelta)
        {
            if (_applier == null || !Settings.Enabled || !SoftSwayPlugin.MasterSwitch.Value) return;
            if (worldDelta.sqrMagnitude < 1e-12f) return;
            _applier.Kick(breast, worldDelta);
        }

        /// <summary>Re-apply on every character, e.g. after the master switch changes.</summary>
        internal static void MarkAllDirty()
        {
            for (int i = 0; i < All.Count; i++)
                if (All[i] != null) All[i]._dirty = true;
        }
    }
}
