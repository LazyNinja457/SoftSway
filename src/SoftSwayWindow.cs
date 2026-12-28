using System.Collections.Generic;
using KKAPI.Maker;
using KKAPI.Studio;
using KKAPI.Utilities;
using UnityEngine;

namespace SoftSway
{
    internal sealed class SoftSwayWindow
    {
        private const int WindowId = 0x4A1660;
        private const float Width = 410f;

        public bool Visible;

        private Rect _rect = new Rect(40f, 120f, Width, 10f);
        private int _tab; // 0 breasts, 1 butt, 2 soft flesh
        private SoftSwayController _selected;
        private SoftSwayController _lastFollowed;
        private bool _showAdvanced;
        private int _advancedBone;
        private string _presetName = "";
        private Vector2 _presetScroll;
        private List<string> _userPresets;
        private string _status = "";
        private float _statusUntil;

        private GUIStyle _bold, _header, _small, _selectedButton;

        private static readonly string[] Tabs = { "Breasts", "Butt", "Soft flesh" };
        private static readonly string[] MakerTabs = { "Breasts", "Butt" };
        private const int FleshTab = 2;

        public void Draw()
        {
            InitStyles();
            float scale = Mathf.Clamp(SoftSwayPlugin.UiScalePercent.Value, 75, 200) / 100f;

            Matrix4x4 oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            _rect.width = Width;
            _rect.x = Mathf.Clamp(_rect.x, 0f, Mathf.Max(0f, Screen.width / scale - 60f));
            _rect.y = Mathf.Clamp(_rect.y, 0f, Mathf.Max(0f, Screen.height / scale - 40f));

            IMGUIUtils.DrawSolidBox(_rect);
            _rect = GUILayout.Window(WindowId, _rect, DrawContents, SoftSwayPlugin.PluginName + "  v" + SoftSwayPlugin.Version);

            GUI.matrix = oldMatrix;
            // Stop clicks/scrolls on the window from moving the game camera.
            IMGUIUtils.EatInputInRect(new Rect(_rect.x * scale, _rect.y * scale, _rect.width * scale, _rect.height * scale));
        }

        private void InitStyles()
        {
            if (_bold != null) return;
            _bold = new GUIStyle(GUI.skin.toggle) { richText = true };
            _header = new GUIStyle(GUI.skin.label) { richText = true };
            _small = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
            _selectedButton = new GUIStyle(GUI.skin.button);
            _selectedButton.normal.textColor = new Color(1f, 0.85f, 0.4f);
        }

        // ------------------------------------------------------------------ layout

        private void DrawContents(int id)
        {
            SyncSelection();

            if (!SoftSwayPlugin.MasterSwitch.Value)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(B("Plugin is switched off for everyone."), _header);
                if (GUILayout.Button("Turn on", GUILayout.Width(80f))) SoftSwayPlugin.MasterSwitch.Value = true;
                GUILayout.EndHorizontal();
            }

            DrawCharacterRow();

            if (_selected == null)
            {
                GUILayout.Label("No characters loaded yet.", _small);
                DrawTooltipAndDrag();
                return;
            }

            CharacterSettings s = _selected.Settings;
            bool enabled = GUILayout.Toggle(s.Enabled, B(" Enable Soft Sway for this character"), _bold);
            if (enabled != s.Enabled)
            {
                s.Enabled = enabled;
                _selected.MarkChanged();
            }

            if (!_selected.HasChains)
                GUILayout.Label("This character has no breast/butt physics bones right now (low-poly, or still loading).", _small);

            GUI.enabled = s.Enabled;
            // No Soft flesh tab in the character maker: it only works in Studio and the game.
            if (MakerAPI.InsideMaker)
            {
                if (_tab == FleshTab) _tab = 0;
                _tab = GUILayout.Toolbar(_tab, MakerTabs);
            }
            else _tab = GUILayout.Toolbar(_tab, Tabs);
            if (_tab == FleshTab) DrawFlesh(s.Flesh);
            else DrawRegion(s, (Region)_tab);
            GUI.enabled = true;

            GUILayout.Space(6f);
            DrawPresetsAndDefaults();
            DrawTooltipAndDrag();
        }

        private void DrawTooltipAndDrag()
        {
            string line = Time.realtimeSinceStartup < _statusUntil ? _status : GUI.tooltip;
            GUILayout.Label(string.IsNullOrEmpty(line) ? " " : line, _small);
            GUI.DragWindow();
        }

        private void DrawCharacterRow()
        {
            List<SoftSwayController> all = SoftSwayController.All;
            GUILayout.BeginHorizontal();
            GUI.enabled = all.Count > 1;
            if (GUILayout.Button("<", GUILayout.Width(26f))) Step(-1);
            GUI.enabled = true;
            string name = _selected == null ? "-" : _selected.DisplayName;
            int index = _selected == null ? 0 : all.IndexOf(_selected) + 1;
            GUILayout.Label(B(name.Replace("<", "(").Replace(">", ")")) + "   (" + index + "/" + all.Count + ")", _header, GUILayout.ExpandWidth(true));
            GUI.enabled = all.Count > 1;
            if (GUILayout.Button(">", GUILayout.Width(26f))) Step(1);
            GUI.enabled = true;
            if (GUILayout.Button(new GUIContent("X", "Close (" + SoftSwayPlugin.ToggleKey.Value + ")"), GUILayout.Width(26f)))
                Visible = false;
            GUILayout.EndHorizontal();
        }

        private void DrawRegion(CharacterSettings cs, Region region)
        {
            RegionSettings r = cs.Get(region);
            string part = region == Region.Breast ? "breast" : "butt";

            bool on = GUILayout.Toggle(r.Enabled, " Override " + part + " physics  (off = game default)");
            if (on != r.Enabled) { r.Enabled = on; _selected.MarkChanged(); }

            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && r.Enabled;

            // One-click feel presets
            GUILayout.BeginHorizontal();
            foreach (Presets.Feel f in Presets.BuiltIn)
            {
                bool active = !r.Manual && Near(r.Bounce, f.Bounce) && Near(r.Softness, f.Softness) && Near(r.Response, f.Response);
                if (GUILayout.Button(new GUIContent(f.Name, f.Tip), active ? _selectedButton : GUI.skin.button))
                {
                    r.SetFeel(f.Bounce, f.Softness, f.Response);
                    _selected.MarkChanged();
                }
            }
            GUILayout.EndHorizontal();

            if (r.Manual)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Manual per-bone values are active; the sliders below are ignored.", _small);
                if (GUILayout.Button("Use sliders", GUILayout.Width(90f))) { r.Manual = false; _selected.MarkChanged(); }
                GUILayout.EndHorizontal();
            }

            bool changed = false;
            changed |= Slider("Bounce", "How big the wobble is. 0 = almost still, 1 = natural, 2 = extreme.", ref r.Bounce, 0f, 2f, 1f);
            changed |= Slider("Softness", "How loosely it springs back. Higher = heavier, slower, more fluid.", ref r.Softness, 0f, 2f, 1f);
            changed |= Slider("Motion response", "How strongly body movement drives the jiggle. Higher = more lag and swing.", ref r.Response, 0f, 2f, 1f);
            changed |= Slider("Droop", "Extra gravity. Positive sags, negative lifts. 0 = game default.", ref r.Droop, -1f, 1f, 0f);

            if (region == Region.Breast)
            {
                GUILayout.Label(B("Clothing & body"), _header);
                changed |= Slider("With bra", "Bounce multiplier while wearing a bra.", ref r.BraBounce, 0f, 1.5f, 0.8f);
                changed |= Slider("With top", "Bounce multiplier while wearing a top without a bra.", ref r.TopBounce, 0f, 1.5f, 0.9f);
                bool size = GUILayout.Toggle(r.SizeAware, new GUIContent(" Adapt to breast size",
                    "Larger breasts get heavier, laggier movement; smaller ones stay tighter."));
                if (size != r.SizeAware) { r.SizeAware = size; changed = true; }
                GUILayout.Label("Now: " + WearLabel(_selected.CurrentWear) + "   ·   size " +
                                Mathf.RoundToInt(_selected.CurrentSize * 100f) + "%", _small);
            }
            if (changed) _selected.MarkChanged();

            DrawAdvanced(r, region);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Reset " + part, "Back to Natural with default options.")))
            {
                bool keepEnabled = r.Enabled;
                r.CopyFrom(new RegionSettings(region));
                r.Enabled = keepEnabled;
                _selected.MarkChanged();
                Flash("Reset " + part + " settings.");
            }
            if (GUILayout.Button(new GUIContent("Copy " + part + " to everyone", "Copy this tab's settings to every other loaded character.")))
            {
                int n = 0;
                foreach (SoftSwayController c in SoftSwayController.All)
                {
                    if (c == null || c == _selected) continue;
                    c.Settings.Get(region).CopyFrom(r);
                    c.MarkChanged();
                    n++;
                }
                Flash("Copied " + part + " settings to " + n + " character(s).");
            }
            GUILayout.EndHorizontal();

            GUI.enabled = wasEnabled;
        }

        private void DrawFlesh(FleshSettings f)
        {
            GUILayout.Label("Soft-body skin. Each option is off until you turn it on.", _small);
            bool changed = false;

            GUILayout.Label(B("Touch / Dent"), _header);
            changed |= Toggle(ref f.TouchEnabled, " Hands press into the skin",
                "Fingers and items push the skin in, the flesh bulges around them, and fast hits send a wave across the skin.");
            GUI.enabled = _selected.Settings.Enabled && f.TouchEnabled;
            changed |= Toggle(ref f.TouchBodies, " Bodies collide too",
                "Other characters' thighs, hips, belly, chest, breasts and arms press in, not only their hands.");
            if (StudioAPI.InsideStudio)
                changed |= Toggle(ref f.TouchItems, " Studio items press in",
                    "Items you marked as colliders (below) flatten the skin when the body rests on or pushes into them.");
            changed |= Slider("Dent depth", "Deepest a dent can go. 1 = 1.4 cm on a default-size body, 2.5 = the most (3.5 cm).", ref f.TouchDepth, 0f, 3f, 1f);
            changed |= Slider("Squish", "Flesh squeezed up in a ring around fingers and items.", ref f.TouchSquish, 0f, 3f, 1f);
            changed |= Slider("Spring back", "Spring firmness. Low = slow and gooey with long wobbles, high = quick and firm.", ref f.TouchRecovery, 0f, 2f, 1f);
            changed |= Toggle(ref f.TouchSelf, " Own hands too", "Her own fingers press into her own body (grabbing her breasts, hands on hips).");
            changed |= Toggle(ref f.TouchSelfBody, " Own body presses itself",
                "Her arms squeeze her breasts, breasts press together, thighs press together, calves press into thighs and butt when kneeling.");
            if (f.TouchEnabled && !f.TouchSelf && SoftSwayController.All.Count <= 1)
                GUILayout.Label("Only one character here: tick \"Own hands too\" so her hands can squish her skin.", _small);
            GUI.enabled = _selected.Settings.Enabled;

            GUILayout.Label(B("Face Wobble"), _header);
            changed |= Toggle(ref f.FaceEnabled, " Cheeks wobble with head movement",
                "Cheeks lag a little behind fast head motion and settle back.");
            GUI.enabled = _selected.Settings.Enabled && f.FaceEnabled;
            changed |= Slider("Amount", "Size of the cheek wobble.", ref f.FaceAmount, 0f, 3f, 1f);
            GUI.enabled = _selected.Settings.Enabled;

            GUILayout.Label(B("Limb Jelly"), _header);
            changed |= Toggle(ref f.LimbEnabled, " Thighs, calves and upper arms jiggle",
                "Flesh on the limbs lags behind quick movement and wobbles back.");
            GUI.enabled = _selected.Settings.Enabled && f.LimbEnabled;
            changed |= Slider("Amount", "Size of the limb jiggle.", ref f.LimbAmount, 0f, 3f, 1f);
            GUI.enabled = _selected.Settings.Enabled;

            GUILayout.Label(B("Impact Ripple"), _header);
            changed |= Toggle(ref f.RippleEnabled, " Hits send a wobble through the body",
                "A fast hit kicks the breast and butt bones and the soft parts around it. The wave across the skin is part of Touch / Dent; this also scales it.");
            GUI.enabled = _selected.Settings.Enabled && f.RippleEnabled;
            changed |= Slider("Amount", "Size of the ripple.", ref f.RippleAmount, 0f, 3f, 1f);
            GUI.enabled = _selected.Settings.Enabled;

            GUILayout.Label(B("Hands push breasts & butt"), _header);
            changed |= Toggle(ref f.PushEnabled, " Hands shove the breasts and butt",
                "Every finger and palm (hers and other characters') pushes her breast and butt jiggle bones, so a hand moves the whole breast aside and it springs back. Works with the dents.");
            GUI.enabled = _selected.Settings.Enabled && f.PushEnabled;
            changed |= Slider("Push strength", "Size of the finger and palm colliders. Bigger = the hand shoves further.", ref f.PushStrength, 0f, 3f, 1f);
            GUI.enabled = _selected.Settings.Enabled;

            GUILayout.Label(B("Butt Crease"), _header);
            changed |= Slider("Fold depth", "Pulls in the fold under the butt cheeks so they read as separate from the thighs, " +
                "and stops the butt wobble at the fold. 0 = off.", ref f.CreaseAmount, 0f, 3f, 0f);

            if (changed)
            {
                _selected.MarkChanged();
                if (_selected.Flesh != null) _selected.Flesh.Wake();
            }

            GUILayout.Label(B("Impulses"), _header);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Poke breasts", "One bounce now."))) _selected.FireImpulse(SoftSwayController.ImpulseBreast, 1f);
            if (GUILayout.Button(new GUIContent("Poke butt", "One bounce now."))) _selected.FireImpulse(SoftSwayController.ImpulseButt, 1f);
            GUI.enabled = _selected.Settings.Enabled && f.FaceEnabled;
            if (GUILayout.Button(new GUIContent("Poke cheeks", "One cheek wobble now (needs Face Wobble)."))) _selected.FireImpulse(SoftSwayController.ImpulseCheek, 1f);
            GUI.enabled = _selected.Settings.Enabled;
            GUILayout.EndHorizontal();

            if (StudioAPI.InsideStudio)
            {
                GUILayout.Label("Timeline: set a trigger on here, then add a keyframe. Each off -> on keyframe fires once.", _small);
                GUILayout.BeginHorizontal();
                ImpulseToggle(SoftSwayController.ImpulseBreast, "Breast");
                ImpulseToggle(SoftSwayController.ImpulseButt, "Butt");
                ImpulseToggle(SoftSwayController.ImpulseCheek, "Cheek");
                GUILayout.EndHorizontal();
            }

            if (StudioAPI.InsideStudio) DrawStudioItems();

            GUILayout.BeginHorizontal();
            ColliderGizmos.ShowItems = GUILayout.Toggle(ColliderGizmos.ShowItems, new GUIContent(" Show item colliders",
                "Green outlines of Studio item colliders while this window is open."));
            ColliderGizmos.ShowBodies = GUILayout.Toggle(ColliderGizmos.ShowBodies, new GUIContent(" Show body colliders",
                "Yellow = hands, blue = body parts."));
            GUILayout.EndHorizontal();
            ColliderGizmos.ShowAlways = GUILayout.Toggle(ColliderGizmos.ShowAlways, new GUIContent(" Always show (even with this window closed)",
                "Keep the outlines visible while you pose. Turn off before taking screenshots or renders."));

            SoftFleshDeformer d = _selected.Flesh;
            string state = d == null || !d.HasClones ? "not in use (turn on an option above)"
                : (d.Active ? "active" : "sleeping") + "  (body " + d.BodyVertexCount + ", face " + d.FaceVertexCount + " vertices)";
            GUILayout.Label("Mesh: " + state, _small);
            if (d != null && d.HasClones)
            {
                GUILayout.Label("Colliders: " + d.LastColliders + " in scene" + (d.LastBoxes > 0 ? " + " + d.LastBoxes + " item boxes" : ""), _small);
                if (d.Body != null) GUILayout.Label("Body: " + d.Body.Report(d.BodyScale), _small);
                if (d.Face != null) GUILayout.Label("Face: " + d.Face.Report(d.BodyScale), _small);
            }
            GUILayout.BeginHorizontal();
            GUI.enabled = d != null && d.HasClones && !d.Testing;
            if (GUILayout.Button(new GUIContent(d != null && d.Testing ? "Testing..." : "Test dent (2 s)",
                "Presses a test ball into her left breast for 2 seconds and writes the result to the log. " +
                "If you see a dent, the mesh side works.")))
            {
                d.TestDent();
                Flash("Testing: watch her left breast. Result is written to the log.");
            }
            GUI.enabled = d != null && d.HasClones;
            if (GUILayout.Button(new GUIContent("Diagnose", "Writes a report to the log: where the skin really is, and how far each hand, finger and item is from it.")))
            {
                d.Diagnose();
                Flash("Diagnose report written to output_log.txt. Pose the problem first, then press it.");
            }
            GUI.enabled = _selected.Settings.Enabled;
            GUILayout.EndHorizontal();
        }

        private void DrawStudioItems()
        {
            GUILayout.Label(B("Studio item colliders") + "  (" + StudioColliders.Entries.Count + " in scene)", _header);
            Studio.OCIItem item = null;
            foreach (Studio.ObjectCtrlInfo o in StudioAPI.GetSelectedObjects())
            {
                item = o as Studio.OCIItem;
                if (item != null) break;
            }
            if (item == null)
            {
                GUILayout.Label("Select an item in the Studio workspace to make it a collider.", _small);
                return;
            }

            string name = item.treeNodeObject != null ? item.treeNodeObject.textName : "item";
            StudioColliders.Entry e = StudioColliders.Find(item);
            GUILayout.BeginHorizontal();
            GUILayout.Label(name.Replace("<", "(").Replace(">", ")"), GUILayout.ExpandWidth(true));
            if (e == null)
            {
                if (GUILayout.Button(new GUIContent("Make collider", "Fit a shape to this item (picked automatically, change it below)."), GUILayout.Width(110f)))
                {
                    StudioColliders.Entry added = StudioColliders.AddAuto(item);
                    // Making a collider means "I want characters to feel this": switch it on for everyone.
                    int on = 0;
                    for (int i = 0; i < SoftSwayController.All.Count; i++)
                    {
                        SoftSwayController c = SoftSwayController.All[i];
                        if (c == null || c.Settings == null) continue;
                        if (!c.Settings.Flesh.TouchEnabled || !c.Settings.Flesh.TouchItems) on++;
                        c.Settings.Flesh.TouchEnabled = true;
                        c.Settings.Flesh.TouchItems = true;
                    }
                    Flash(added.Shape + " collider added" + (on > 0 ? "; Touch and \"Studio items press in\" turned on for " + on + " character(s)." : "."));
                }
            }
            else if (GUILayout.Button("Remove", GUILayout.Width(80f)))
            {
                StudioColliders.Remove(item);
                e = null;
            }
            GUILayout.EndHorizontal();
            if (e == null) return;

            int shape = GUILayout.Toolbar((int)e.Shape, ShapeNames);
            if (shape != (int)e.Shape) { e.Shape = (ColliderShape)shape; if (e.Shape == ColliderShape.Fitted && e.SegR.Length == 0) StudioColliders.Fit(e); }
            int mode = GUILayout.Toolbar(e.Insert ? 1 : 0, ModeNames);
            e.Insert = mode == 1;
            float size = e.Size;
            if (Slider("Size", "Shrink or grow the fitted shape. Shrink it when skin dents before touching the item.", ref size, 0.5f, 1.5f, 1f))
                e.Size = size;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Fitted: follows the item's real shape (best for most props). Box: flat things (beds, floors).", _small);
            if (GUILayout.Button(new GUIContent("Refit", "Fit the shape again after changing the item."), GUILayout.Width(60f))) StudioColliders.Fit(e);
            GUILayout.EndHorizontal();
        }

        private static readonly string[] ShapeNames = { "Box", "Sphere", "Capsule", "Fitted" };
        private static readonly GUIContent[] ModeNames =
        {
            new GUIContent("Press", "Dents the skin straight in, like a hand (butt, belly, breasts)."),
            new GUIContent("Insert", "The skin opens and stretches around it (mouth)."),
        };

        private void ImpulseToggle(int which, string label)
        {
            bool v = _selected.GetImpulse(which);
            bool nv = GUILayout.Toggle(v, " " + label + " impulse");
            if (nv != v) _selected.SetImpulse(which, nv);
        }

        private static bool Toggle(ref bool value, string label, string tip)
        {
            bool v = GUILayout.Toggle(value, new GUIContent(label, tip));
            if (v == value) return false;
            value = v;
            return true;
        }

        private void DrawAdvanced(RegionSettings r, Region region)
        {
            if (GUILayout.Button((_showAdvanced ? "[-]" : "[+]") + " Advanced (per-bone values)", GUI.skin.label))
                _showAdvanced = !_showAdvanced;
            if (!_showAdvanced) return;

            string[] labels = PhysicsMapper.BoneLabels(region);
            BoneValues[] live = _selected.ComputeBones(region);
            BoneValues[] fromSliders = _selected.ComputeBones(region, true);

            bool manual = GUILayout.Toggle(r.Manual, new GUIContent(" Edit raw values manually",
                "Take full control of Damping/Elasticity/Stiffness/Inert. Starts from the current slider result."));
            if (manual != r.Manual)
            {
                if (manual)
                    for (int i = 0; i < r.Bones.Length && i < fromSliders.Length; i++) r.Bones[i].CopyFrom(fromSliders[i]);
                r.Manual = manual;
                _selected.MarkChanged();
            }

            if (!r.Manual)
            {
                // Read-only view of what is actually being sent to the game.
                GUILayout.BeginHorizontal();
                GUILayout.Label("Bone", _small, GUILayout.Width(120f));
                foreach (string h in new[] { "Damp", "Elast", "Stiff", "Inert" })
                    GUILayout.Label(h, _small, GUILayout.Width(52f));
                GUILayout.EndHorizontal();
                for (int i = 0; i < live.Length; i++)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(labels[i], _small, GUILayout.Width(120f));
                    GUILayout.Label(live[i].Damping.ToString("0.000"), _small, GUILayout.Width(52f));
                    GUILayout.Label(live[i].Elasticity.ToString("0.000"), _small, GUILayout.Width(52f));
                    GUILayout.Label(live[i].Stiffness.ToString("0.000"), _small, GUILayout.Width(52f));
                    GUILayout.Label(live[i].Inert.ToString("0.000"), _small, GUILayout.Width(52f));
                    GUILayout.EndHorizontal();
                }
                return;
            }

            if (_advancedBone >= labels.Length) _advancedBone = 0;
            _advancedBone = GUILayout.Toolbar(_advancedBone, labels);
            BoneValues b = r.Bones[_advancedBone];
            bool changed = false;
            bool rot = GUILayout.Toggle(b.Rotation, new GUIContent(" Rotation calc", "Let this bone rotate as well as move."));
            if (rot != b.Rotation) { b.Rotation = rot; changed = true; }
            changed |= Slider("Damping", "Slows movement down. Low = wobbles longer.", ref b.Damping, 0f, 1f, fromSliders[_advancedBone].Damping);
            changed |= Slider("Elasticity", "Pull back towards the rest pose.", ref b.Elasticity, 0f, 1f, fromSliders[_advancedBone].Elasticity);
            changed |= Slider("Stiffness", "Limits how far it can move from the rest pose.", ref b.Stiffness, 0f, 1f, fromSliders[_advancedBone].Stiffness);
            changed |= Slider("Inert", "How much it simply follows the body. Low = more lag.", ref b.Inert, 0f, 1f, fromSliders[_advancedBone].Inert);
            if (changed) _selected.MarkChanged();
        }

        private void DrawPresetsAndDefaults()
        {
            GUILayout.Label(B("My presets"), _header);
            if (_userPresets == null) _userPresets = Presets.ListUserPresets();

            GUILayout.BeginHorizontal();
            _presetName = GUILayout.TextField(_presetName, 40, GUILayout.ExpandWidth(true));
            GUI.enabled = Presets.SanitizeName(_presetName).Length > 0;
            if (GUILayout.Button(new GUIContent("Save", "Save both tabs as a preset file."), GUILayout.Width(60f)))
            {
                if (Presets.SaveUser(_presetName, _selected.Settings))
                {
                    Flash("Saved preset '" + Presets.SanitizeName(_presetName) + "'.");
                    _userPresets = null;
                }
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (_userPresets != null && _userPresets.Count > 0)
            {
                _presetScroll = GUILayout.BeginScrollView(_presetScroll, GUILayout.Height(Mathf.Min(24f * _userPresets.Count + 6f, 96f)));
                string toDelete = null;
                foreach (string p in _userPresets)
                {
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button(new GUIContent(p, "Load this preset onto the selected character.")))
                    {
                        CharacterSettings loaded = Presets.LoadUser(p);
                        if (loaded != null)
                        {
                            _selected.Settings.CopyFrom(loaded);
                            _selected.Settings.Enabled = true;
                            _selected.MarkChanged();
                            _presetName = p;
                            Flash("Loaded preset '" + p + "'.");
                        }
                    }
                    if (GUILayout.Button(new GUIContent("Del", "Delete this preset file."), GUILayout.Width(40f))) toDelete = p;
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndScrollView();
                if (toDelete != null)
                {
                    Presets.DeleteUser(toDelete);
                    _userPresets = null;
                    Flash("Deleted preset '" + toDelete + "'.");
                }
            }
            else
            {
                GUILayout.Label("No saved presets yet. Type a name and press Save.", _small);
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Set as default", "New characters (cards without Soft Sway data) will start with these settings.")))
            {
                SoftSwayPlugin.SaveDefault(_selected.Settings);
                Flash("Saved as the default for new characters.");
            }
            if (GUILayout.Button(new GUIContent("Apply to everyone", "Copy both tabs to every loaded character and enable them.")))
            {
                int n = 0;
                foreach (SoftSwayController c in SoftSwayController.All)
                {
                    if (c == null || c == _selected) continue;
                    if (c.IsMale && SoftSwayPlugin.MalesOffByDefault.Value) continue;
                    c.Settings.CopyFrom(_selected.Settings);
                    c.Settings.Enabled = true;
                    c.MarkChanged();
                    n++;
                }
                Flash("Applied to " + n + " character(s)" + (SoftSwayPlugin.MalesOffByDefault.Value ? " (males skipped)." : "."));
            }
            GUILayout.EndHorizontal();
            GUILayout.Label("Settings are saved into the character card / scene when you save it.", _small);
        }

        // ------------------------------------------------------------------ helpers

        private bool Slider(string label, string tip, ref float value, float min, float max, float def)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(label, tip), GUILayout.Width(118f));
            float v = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true));
            v = Mathf.Round(v * 100f) / 100f;
            GUILayout.Label(v.ToString("0.00"), GUILayout.Width(38f));
            if (GUILayout.Button(new GUIContent("R", "Reset to " + def.ToString("0.00")), GUILayout.Width(24f))) v = def;
            GUILayout.EndHorizontal();
            if (Mathf.Abs(v - value) < 0.0001f) return false;
            value = v;
            return true;
        }

        private void SyncSelection()
        {
            List<SoftSwayController> all = SoftSwayController.All;
            all.RemoveAll(c => c == null);

            if (SoftSwayPlugin.FollowSelection.Value)
            {
                SoftSwayController followed = GetFollowTarget();
                if (followed != null && followed != _lastFollowed) _selected = followed;
                _lastFollowed = followed;
            }
            if (_selected == null || !all.Contains(_selected))
                _selected = all.Count > 0 ? all[0] : null;
        }

        private static SoftSwayController GetFollowTarget()
        {
            try
            {
                if (StudioAPI.InsideStudio)
                {
                    foreach (SoftSwayController c in StudioAPI.GetSelectedControllers<SoftSwayController>())
                        return c;
                }
                else if (MakerAPI.InsideMaker)
                {
                    ChaControl cha = MakerAPI.GetCharacterControl();
                    if (cha != null) return cha.GetComponent<SoftSwayController>();
                }
            }
            catch { }
            return null;
        }

        private void Step(int dir)
        {
            List<SoftSwayController> all = SoftSwayController.All;
            if (all.Count == 0) return;
            int i = _selected == null ? 0 : all.IndexOf(_selected);
            _selected = all[((i + dir) % all.Count + all.Count) % all.Count];
        }

        private void Flash(string message)
        {
            _status = message;
            _statusUntil = Time.realtimeSinceStartup + 3f;
            SoftSwayPlugin.Log.LogInfo(message);
        }

        private static string B(string text)
        {
            return "<b>" + text + "</b>";
        }

        private static bool Near(float a, float b)
        {
            return Mathf.Abs(a - b) < 0.011f;
        }

        private static string WearLabel(WearState w)
        {
            switch (w)
            {
                case WearState.Bra: return "bra";
                case WearState.Top: return "top, no bra";
                case WearState.BraAndTop: return "bra + top";
                default: return "naked";
            }
        }
    }
}
