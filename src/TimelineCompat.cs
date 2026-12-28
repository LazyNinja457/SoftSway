using System;
using System.Globalization;
using System.Xml;
using KKAPI.Studio;
using KKAPI.Utilities;
using UnityEngine;

namespace SoftSway
{
    /// <summary>
    /// Timeline (Studio) support. Timeline is a soft dependency: KKAPI's TimelineCompatibility reaches
    /// Timeline.Timeline.AddInterpolableModelDynamic through reflection, so nothing here references
    /// Timeline's assembly and the plugin loads normally when Timeline is not installed.
    /// </summary>
    internal static class TimelineCompat
    {
        public const string TimelineGuid = "com.joan6694.illusionplugins.timeline";

        private const float ChainEpsilon = 0.005f; // smaller chain changes are not worth a rebuild

        public static void Init()
        {
            if (!StudioAPI.InsideStudio) return;
            try
            {
                if (!TimelineCompatibility.IsTimelineAvailable()) return;
                Register();
                SoftSwayPlugin.Log.LogInfo("Timeline found, Soft Sway tracks registered.");
            }
            catch (Exception e)
            {
                SoftSwayPlugin.Log.LogWarning("Timeline support disabled: " + e.Message);
            }
        }

        private static void Register()
        {
            // Jiggle chains (rebuild the game's chain when the value really changed).
            Chain("breastBounce", "Breast bounce", c => c.Settings.Breast.Bounce, (c, v) => c.Settings.Breast.Bounce = v, 0f, 2f);
            Chain("breastSoftness", "Breast softness", c => c.Settings.Breast.Softness, (c, v) => c.Settings.Breast.Softness = v, 0f, 2f);
            Chain("breastResponse", "Breast motion response", c => c.Settings.Breast.Response, (c, v) => c.Settings.Breast.Response = v, 0f, 2f);
            Chain("breastDroop", "Breast droop", c => c.Settings.Breast.Droop, (c, v) => c.Settings.Breast.Droop = v, -1f, 1f);
            Chain("buttBounce", "Butt bounce", c => c.Settings.Butt.Bounce, (c, v) => c.Settings.Butt.Bounce = v, 0f, 2f);
            Chain("buttSoftness", "Butt softness", c => c.Settings.Butt.Softness, (c, v) => c.Settings.Butt.Softness = v, 0f, 2f);
            Chain("buttResponse", "Butt motion response", c => c.Settings.Butt.Response, (c, v) => c.Settings.Butt.Response = v, 0f, 2f);
            Chain("buttDroop", "Butt droop", c => c.Settings.Butt.Droop, (c, v) => c.Settings.Butt.Droop = v, -1f, 1f);

            // Mesh soft body (read live every frame, so no rebuild is needed; just wake the deformer).
            Flesh("touchDepth", "Touch dent depth", c => c.Settings.Flesh.TouchDepth, (c, v) => c.Settings.Flesh.TouchDepth = v);
            Flesh("touchSquish", "Touch squish", c => c.Settings.Flesh.TouchSquish, (c, v) => c.Settings.Flesh.TouchSquish = v);
            Flesh("rippleAmount", "Impact ripple amount", c => c.Settings.Flesh.RippleAmount, (c, v) => c.Settings.Flesh.RippleAmount = v);
            Flesh("touchRecovery", "Touch dent recovery", c => c.Settings.Flesh.TouchRecovery, (c, v) => c.Settings.Flesh.TouchRecovery = v);
            Flesh("faceAmount", "Face wobble amount", c => c.Settings.Flesh.FaceAmount, (c, v) => c.Settings.Flesh.FaceAmount = v);
            Flesh("limbAmount", "Limb jelly amount", c => c.Settings.Flesh.LimbAmount, (c, v) => c.Settings.Flesh.LimbAmount = v);

            // Impulses: keyframe "on" where the hit should happen; each off -> on change fires once.
            Impulse("breastImpulse", "Breast Impulse", SoftSwayController.ImpulseBreast);
            Impulse("buttImpulse", "Butt Impulse", SoftSwayController.ImpulseButt);
            Impulse("cheekImpulse", "Cheek Impulse", SoftSwayController.ImpulseCheek);
        }

        private static void Chain(string id, string name, Func<SoftSwayController, float> get,
                                  Action<SoftSwayController, float> set, float min, float max)
        {
            FloatTrack(id, name, get, (c, v) =>
            {
                v = Mathf.Clamp(v, min, max);
                if (Mathf.Abs(get(c) - v) < ChainEpsilon) return;
                set(c, v);
                c.MarkTimelineDirty(true);
            });
        }

        private static void Flesh(string id, string name, Func<SoftSwayController, float> get,
                                  Action<SoftSwayController, float> set)
        {
            FloatTrack(id, name, get, (c, v) =>
            {
                v = Mathf.Clamp(v, 0f, FleshSettings.SliderMax);
                if (get(c) == v) return;
                set(c, v);
                c.MarkTimelineDirty(false);
            });
        }

        private static void FloatTrack(string id, string name, Func<SoftSwayController, float> get,
                                       Action<SoftSwayController, float> apply)
        {
            TimelineCompatibility.AddCharaFunctionInterpolable<float, SoftSwayController>(
                SoftSwayPlugin.GUID, id, "Soft Sway: " + name,
                (oci, ctrl, left, right, factor) => apply(ctrl, Mathf.LerpUnclamped(left, right, factor)),
                null,
                (oci, ctrl) => get(ctrl),
                (ctrl, node) => ReadFloat(node),
                (ctrl, writer, value) => writer.WriteAttributeString("value", value.ToString("R", CultureInfo.InvariantCulture)));
        }

        private static void Impulse(string id, string name, int which)
        {
            TimelineCompatibility.AddCharaFunctionInterpolable<bool, SoftSwayController>(
                SoftSwayPlugin.GUID, id, "Soft Sway: " + name,
                // Bools are not interpolated: the left keyframe's value holds until the next keyframe.
                (oci, ctrl, left, right, factor) => ctrl.SetImpulse(which, left),
                null,
                (oci, ctrl) => ctrl.GetImpulse(which),
                (ctrl, node) => ReadBool(node),
                (ctrl, writer, value) => writer.WriteAttributeString("value", value ? "true" : "false"));
        }

        private static float ReadFloat(XmlNode node)
        {
            XmlAttribute a = node == null || node.Attributes == null ? null : node.Attributes["value"];
            float v;
            return a != null && float.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0f;
        }

        private static bool ReadBool(XmlNode node)
        {
            XmlAttribute a = node == null || node.Attributes == null ? null : node.Attributes["value"];
            return a != null && string.Equals(a.Value, "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
