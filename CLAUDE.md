# SoftSway Build & Architecture Rules

## Target Runtimes & Language
- **Multi-Target Build:** Maintain dual compilation for **Koikatsu (`net35`, Unity 5.6.2, KKAPI)** and **Koikatsu Sunshine (`net46`, Unity 2019.4, KKSAPI)** using C# 7.3 (`<LangVersion>7.3</LangVersion>`).
- **Zero-Allocation Hot Loops:** Never allocate `new` arrays, lists, dictionaries, or LINQ queries inside `Update()`, `LateUpdate()`, or per-vertex deformation loops. Pre-allocate buffers on initialization/mesh-clone.

## Core Architecture & Safety Rules
- **Snapshot & Restore:** Always capture original bone scales, rotations, and `DynamicBone_Ver02` parameters before modifying them, and restore exact original values when a feature or master switch is disabled.
- **Mesh Cloning & Seam Safety (`SoftFleshDeformer.cs`):**
  - Always clone `sharedMesh` (`mesh.MarkDynamic()`) per character so other characters sharing the base mesh are unaffected.
  - Lock open boundary-edge vertices (vertices belonging to only one triangle) to zero displacement so neck, wrist, ankle, and lip seams never tear.
  - Ignore non-skin facial meshes (`cf_O_eyeball`, `cf_O_eyelash`, `cf_O_tooth`).
  - Monitor `SkinnedMeshRenderer` blendshape weights and refresh `restVertices` whenever facial expressions or body sliders change.
  - Sleep at 0% CPU (skip vertex loops and `RecalculateNormals()`) when no indenters are within bounding distance and all vertex velocities are near zero.
- **Timeline Compatibility (`TimelineCompat.cs`):**
  - Use `[BepInDependency("com.joan6694.illusionplugins.timeline", BepInDependency.DependencyFlags.SoftDependency)]` and reflection (`Timeline.Timeline.AddInterpolableModelDynamic`) so the plugin runs cleanly even when Timeline is not installed.
  - Guard initialization with `KKAPI.Studio.StudioAPI.InsideStudio`.
  - Mark `SoftSwayController` dirty when Timeline scrubs or interpolates float tracks so bones and meshes update immediately.
  - Implement rising-edge detection (`false` -> `true`) for boolean impulse triggers (`Breast Impulse`, `Butt Impulse`, `Cheek Impulse`) so each keyframe fires a single velocity spike rather than continuous force.
- **Card & Scene Persistence (`SoftSwaySettings.cs`):**
  - Keep existing `ExtendedSave` card keys intact so previously saved character cards remain 100% compatible.
  - Default new features (`Touch / Dent`, `Face Wobble`, `Limb Jelly`) to **Off** so legacy character cards retain their original behavior unless explicitly enabled.

## Verification
- Always compile **both** `net35` (KK) and `net46` (KKS) targets after making changes and verify zero compiler errors or warnings before completing a task.
