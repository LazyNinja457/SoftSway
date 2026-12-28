using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SoftSway
{
    public enum Region { Breast = 0, Butt = 1 }

    /// <summary>Raw DynamicBone values for one bone of a chain.</summary>
    public sealed class BoneValues
    {
        public bool Rotation;
        public float Damping;
        public float Elasticity;
        public float Stiffness;
        public float Inert;

        public BoneValues() { }

        public BoneValues(bool rotation, float damping, float elasticity, float stiffness, float inert)
        {
            Rotation = rotation;
            Damping = damping;
            Elasticity = elasticity;
            Stiffness = stiffness;
            Inert = inert;
        }

        public BoneValues Clone()
        {
            return new BoneValues(Rotation, Damping, Elasticity, Stiffness, Inert);
        }

        public void CopyFrom(BoneValues other)
        {
            Rotation = other.Rotation;
            Damping = other.Damping;
            Elasticity = other.Elasticity;
            Stiffness = other.Stiffness;
            Inert = other.Inert;
        }
    }

    /// <summary>
    /// Settings for one body region. The three "feel" sliders are centred on 1.0,
    /// which reproduces a well-tested soft baseline; 0 is firm/still, 2 is extreme.
    /// </summary>
    public sealed class RegionSettings
    {
        public const float SliderMax = 2f;
        public const float GravityScale = 0.003f; // UI droop of 1.0 == this much native gravity

        public bool Enabled = true;
        public float Bounce = 1f;      // amplitude of the wobble
        public float Softness = 1f;    // how loosely it springs back
        public float Response = 1f;    // how strongly body motion drives it
        public float Droop;            // -1 (lift) .. +1 (sag)

        // Breast only
        public float BraBounce = 0.8f; // bounce multiplier while a bra is worn
        public float TopBounce = 0.9f; // bounce multiplier while a top is worn (and no bra)
        public bool SizeAware = true;  // heavier breasts lag and swing more

        public bool Manual;            // use the per-bone values below verbatim
        public BoneValues[] Bones;

        public RegionSettings(Region region)
        {
            Bones = PhysicsMapper.CreateBaseline(region);
        }

        public RegionSettings Clone(Region region)
        {
            var r = new RegionSettings(region);
            r.CopyFrom(this);
            return r;
        }

        public void CopyFrom(RegionSettings o)
        {
            Enabled = o.Enabled;
            Bounce = o.Bounce;
            Softness = o.Softness;
            Response = o.Response;
            Droop = o.Droop;
            BraBounce = o.BraBounce;
            TopBounce = o.TopBounce;
            SizeAware = o.SizeAware;
            Manual = o.Manual;
            for (int i = 0; i < Bones.Length && i < o.Bones.Length; i++)
                Bones[i].CopyFrom(o.Bones[i]);
        }

        public void SetFeel(float bounce, float softness, float response)
        {
            Bounce = bounce;
            Softness = softness;
            Response = response;
            Manual = false;
        }

        internal void Write(Dictionary<string, object> d, string p)
        {
            d[p + "enabled"] = Enabled;
            d[p + "bounce"] = Bounce;
            d[p + "softness"] = Softness;
            d[p + "response"] = Response;
            d[p + "droop"] = Droop;
            d[p + "braBounce"] = BraBounce;
            d[p + "topBounce"] = TopBounce;
            d[p + "sizeAware"] = SizeAware;
            d[p + "manual"] = Manual;
            for (int i = 0; i < Bones.Length; i++)
            {
                string b = p + "bone" + i + ".";
                d[b + "rotation"] = Bones[i].Rotation;
                d[b + "damping"] = Bones[i].Damping;
                d[b + "elasticity"] = Bones[i].Elasticity;
                d[b + "stiffness"] = Bones[i].Stiffness;
                d[b + "inert"] = Bones[i].Inert;
            }
        }

        internal void Read(Dictionary<string, object> d, string p)
        {
            Enabled = Val.Bool(d, p + "enabled", Enabled);
            Bounce = Val.Float(d, p + "bounce", 0f, SliderMax, Bounce);
            Softness = Val.Float(d, p + "softness", 0f, SliderMax, Softness);
            Response = Val.Float(d, p + "response", 0f, SliderMax, Response);
            Droop = Val.Float(d, p + "droop", -1f, 1f, Droop);
            BraBounce = Val.Float(d, p + "braBounce", 0f, 1.5f, BraBounce);
            TopBounce = Val.Float(d, p + "topBounce", 0f, 1.5f, TopBounce);
            SizeAware = Val.Bool(d, p + "sizeAware", SizeAware);
            Manual = Val.Bool(d, p + "manual", Manual);
            for (int i = 0; i < Bones.Length; i++)
            {
                string b = p + "bone" + i + ".";
                BoneValues v = Bones[i];
                v.Rotation = Val.Bool(d, b + "rotation", v.Rotation);
                v.Damping = Val.Float(d, b + "damping", 0f, 1f, v.Damping);
                v.Elasticity = Val.Float(d, b + "elasticity", 0f, 1f, v.Elasticity);
                v.Stiffness = Val.Float(d, b + "stiffness", 0f, 1f, v.Stiffness);
                v.Inert = Val.Float(d, b + "inert", 0f, 1f, v.Inert);
            }
        }
    }

    /// <summary>
    /// Mesh-level soft-body features (SoftFleshDeformer). Everything defaults to Off so cards saved
    /// before these features existed behave exactly as before. Stored under new keys only.
    /// </summary>
    public sealed class FleshSettings
    {
        /// <summary>Flesh sliders go to 3: 1 is "a bit stronger than real", 3 is "much stronger".</summary>
        public const float SliderMax = 3f;

        public bool TouchEnabled;          // Touch / Dent
        public float TouchDepth = 1f;      // 0..2, how deep fingers and palms press in
        public float TouchRecovery = 1f;   // 0..2, how fast the dent springs back (low = slow, gooey)
        public bool TouchSelf = true;      // own hands dent own body too (only matters once Touch is on)
        public bool TouchSelfBody;
        public float CreaseAmount;         // 0..3, under-butt fold depth (0 = off)         // own arms, breasts, thighs press against each other
        public bool TouchBodies;           // other characters' whole bodies collide, not only hands
        public bool TouchItems;            // Studio items marked as colliders press into the skin
        public float TouchSquish = 1f;     // 0..3, skin spreads and bulges around a dent (grab & stretch)

        public bool RippleEnabled;         // Impact Ripple: hits send a wobble through nearby soft parts
        public float RippleAmount = 1f;    // 0..3

        public bool FaceEnabled;           // Face Wobble
        public float FaceAmount = 1f;      // 0..2

        public bool LimbEnabled;           // Limb Jelly
        public float LimbAmount = 1f;      // 0..2

        public bool PushEnabled;           // Hands push breasts & butt (jiggle-bone colliders on every finger)
        public float PushStrength = 1f;    // 0..3, collider size

        public bool AnyEnabled { get { return TouchEnabled || FaceEnabled || LimbEnabled || RippleEnabled || CreaseAmount > 0f; } }

        public void CopyFrom(FleshSettings o)
        {
            TouchEnabled = o.TouchEnabled;
            TouchDepth = o.TouchDepth;
            TouchRecovery = o.TouchRecovery;
            TouchSelf = o.TouchSelf;
            TouchSelfBody = o.TouchSelfBody;
            CreaseAmount = o.CreaseAmount;
            TouchBodies = o.TouchBodies;
            TouchItems = o.TouchItems;
            TouchSquish = o.TouchSquish;
            RippleEnabled = o.RippleEnabled;
            RippleAmount = o.RippleAmount;
            FaceEnabled = o.FaceEnabled;
            FaceAmount = o.FaceAmount;
            LimbEnabled = o.LimbEnabled;
            LimbAmount = o.LimbAmount;
            PushEnabled = o.PushEnabled;
            PushStrength = o.PushStrength;
        }

        internal void Write(Dictionary<string, object> d)
        {
            d["touch.enabled"] = TouchEnabled;
            d["touch.depth"] = TouchDepth;
            d["touch.recovery"] = TouchRecovery;
            d["touch.self"] = TouchSelf;
            d["touch.selfbody"] = TouchSelfBody;
            d["crease.amount"] = CreaseAmount;
            d["touch.bodies"] = TouchBodies;
            d["touch.items"] = TouchItems;
            d["touch.squish"] = TouchSquish;
            d["ripple.enabled"] = RippleEnabled;
            d["ripple.amount"] = RippleAmount;
            d["face.enabled"] = FaceEnabled;
            d["face.amount"] = FaceAmount;
            d["limb.enabled"] = LimbEnabled;
            d["limb.amount"] = LimbAmount;
            d["push.enabled"] = PushEnabled;
            d["push.strength"] = PushStrength;
        }

        internal void Read(Dictionary<string, object> d)
        {
            TouchEnabled = Val.Bool(d, "touch.enabled", TouchEnabled);
            TouchDepth = Val.Float(d, "touch.depth", 0f, SliderMax, TouchDepth);
            TouchRecovery = Val.Float(d, "touch.recovery", 0f, RegionSettings.SliderMax, TouchRecovery);
            TouchSelf = Val.Bool(d, "touch.self", TouchSelf);
            TouchSelfBody = Val.Bool(d, "touch.selfbody", TouchSelfBody);
            CreaseAmount = Val.Float(d, "crease.amount", 0f, SliderMax, CreaseAmount);
            TouchBodies = Val.Bool(d, "touch.bodies", TouchBodies);
            TouchItems = Val.Bool(d, "touch.items", TouchItems);
            TouchSquish = Val.Float(d, "touch.squish", 0f, SliderMax, TouchSquish);
            FaceEnabled = Val.Bool(d, "face.enabled", FaceEnabled);
            FaceAmount = Val.Float(d, "face.amount", 0f, SliderMax, FaceAmount);
            LimbEnabled = Val.Bool(d, "limb.enabled", LimbEnabled);
            LimbAmount = Val.Float(d, "limb.amount", 0f, SliderMax, LimbAmount);
            RippleEnabled = Val.Bool(d, "ripple.enabled", RippleEnabled);
            RippleAmount = Val.Float(d, "ripple.amount", 0f, SliderMax, RippleAmount);
            PushEnabled = Val.Bool(d, "push.enabled", PushEnabled);
            PushStrength = Val.Float(d, "push.strength", 0f, SliderMax, PushStrength);
        }
    }

    /// <summary>Everything stored per character (on the card) and in preset files.</summary>
    public sealed class CharacterSettings
    {
        public const int DataVersion = 1;

        public bool Enabled;
        public RegionSettings Breast = new RegionSettings(Region.Breast);
        public RegionSettings Butt = new RegionSettings(Region.Butt);
        public FleshSettings Flesh = new FleshSettings();

        public RegionSettings Get(Region region)
        {
            return region == Region.Breast ? Breast : Butt;
        }

        public CharacterSettings Clone()
        {
            var c = new CharacterSettings();
            c.CopyFrom(this);
            return c;
        }

        public void CopyFrom(CharacterSettings o)
        {
            Enabled = o.Enabled;
            Breast.CopyFrom(o.Breast);
            Butt.CopyFrom(o.Butt);
            Flesh.CopyFrom(o.Flesh);
        }

        public Dictionary<string, object> ToDictionary()
        {
            var d = new Dictionary<string, object>();
            d["enabled"] = Enabled;
            Breast.Write(d, "breast.");
            Butt.Write(d, "butt.");
            Flesh.Write(d);
            return d;
        }

        public static CharacterSettings FromDictionary(Dictionary<string, object> d)
        {
            var c = new CharacterSettings();
            if (d == null) return c;
            c.Enabled = Val.Bool(d, "enabled", c.Enabled);
            c.Breast.Read(d, "breast.");
            c.Butt.Read(d, "butt.");
            c.Flesh.Read(d); // missing on older cards -> stays Off
            return c;
        }

        /// <summary>Plain "key=value" text, used for presets and the global default.</summary>
        public string ToText()
        {
            var sb = new StringBuilder();
            sb.Append("# SoftSway preset v").Append(DataVersion).Append('\n');
            foreach (KeyValuePair<string, object> kv in ToDictionary())
            {
                string value = kv.Value is float
                    ? ((float)kv.Value).ToString("R", CultureInfo.InvariantCulture)
                    : Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                sb.Append(kv.Key).Append('=').Append(value).Append('\n');
            }
            return sb.ToString();
        }

        public static CharacterSettings FromText(string text)
        {
            var d = new Dictionary<string, object>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return FromDictionary(d);
        }
    }

    /// <summary>Tolerant value readers (card data may hold float, double, int or string).</summary>
    internal static class Val
    {
        public static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            object o;
            if (!d.TryGetValue(key, out o) || o == null) return fallback;
            try { return Convert.ToBoolean(o, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static float Float(Dictionary<string, object> d, string key, float min, float max, float fallback)
        {
            object o;
            if (!d.TryGetValue(key, out o) || o == null) return fallback;
            float v;
            try { v = Convert.ToSingle(o, CultureInfo.InvariantCulture); }
            catch { return fallback; }
            if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
            return v < min ? min : v > max ? max : v;
        }
    }
}
