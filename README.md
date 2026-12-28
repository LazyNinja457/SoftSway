# Soft Sway

**Breast and butt jiggle physics for Koikatsu, with a simple one-window UI.**

Works with **Koikatsu / Koikatsu Party** and **Koikatsu Sunshine**. Open the window with **Shift + J** in the character maker, Studio or H scenes, pick a preset or move a few sliders, and save the card.

---

## Download

**[⬇ Latest release](https://github.com/LazyNinja457/SoftSway/releases/latest)**

| Game | Direct download (v1.0.0) |
|---|---|
| Koikatsu / Koikatsu Party | [**KK_SoftSway_v1.0.0.zip**](https://github.com/LazyNinja457/SoftSway/releases/download/v1.0.0/KK_SoftSway_v1.0.0.zip) |
| Koikatsu Sunshine | [**KKS_SoftSway_v1.0.0.zip**](https://github.com/LazyNinja457/SoftSway/releases/download/v1.0.0/KKS_SoftSway_v1.0.0.zip) |

Only download the one for your game. Older and newer versions are on the [Releases page](https://github.com/LazyNinja457/SoftSway/releases).

---

## Install

1. You need **BepInEx 5**, **BepisPlugins** and **KKAPI / KKSAPI 1.38 or newer**. These all come with [HF Patch](https://github.com/ManlyMarco/KK-HF_Patch) (Koikatsu) or [KKS HF Patch](https://github.com/ManlyMarco/KKS-HF_Patch) (Sunshine).
2. Extract the zip **directly into your game folder** (the folder that has `Koikatsu.exe` or `KoikatsuSunshine.exe`). You should end up with:
   ```
   <game folder>\BepInEx\plugins\SoftSway\KK_SoftSway.dll      (or KKS_SoftSway.dll)
   ```
3. **Turn off other plugins that change breast/butt physics**, such as BreastPhysicsController or the breast/butt part of SomaDynamics. They change the same bones and will fight each other.
4. Start the game.

To uninstall, delete the `BepInEx\plugins\SoftSway` folder.

---

## How to use

### Quick start

1. Load a character (in the maker, Studio or an H scene).
2. Press **Shift + J**. The Soft Sway window opens.
3. Make sure **Enable Soft Sway for this character** is ticked.
4. Click the **Breasts** tab, then click a preset, for example **Bouncy**.
5. Click the **Butt** tab and pick a preset there too.
6. **Save the card** (or the Studio scene). The settings are stored inside it and come back every time it's loaded.

### The window, top to bottom

| Part | What it does |
|---|---|
| **◀ Name ▶** | Choose which character you're editing. In Studio and the maker it automatically follows the character you have selected. **X** closes the window. |
| **Enable Soft Sway for this character** | Main on/off switch for this character. Off = the game's normal physics. |
| **Breasts / Butt tabs** | Each body part has its own settings. |
| **Override … physics** | Turn one part on/off. For example, leave breasts on and butt off. |
| **Firm · Natural · Soft · Bouncy · Jelly** | One-click presets. The active one is highlighted. |
| **Sliders** | Fine-tune the feel (see below). **R** resets a slider. |
| **Clothing & body** *(breasts only)* | How much clothing calms the bounce, and size adaptation. |
| **[+] Advanced** | Shows the exact physics numbers. Optionally edit them by hand. |
| **Reset / Copy to everyone** | Reset this tab, or copy it to every other character in the scene. |
| **My presets** | Save your own settings under a name and load them later. |
| **Set as default** | New characters start with these settings. |
| **Apply to everyone** | Copy both tabs to every loaded character. |

### The sliders

All sliders go from **0 to 2**. **1.00 is "natural"**, and the presets are just different slider combinations.

| Slider | Lower | Higher |
|---|---|---|
| **Bounce** | Barely moves | Big, long wobble |
| **Softness** | Tight, snaps back quickly | Heavy, slow, fluid |
| **Motion response** | Ignores body movement | Swings and lags behind movement |
| **Droop** (−1 to 1) | Lifts up | Sags down (0 = game default) |

Breasts only:

| Option | What it does |
|---|---|
| **With bra** | Bounce multiplier while a bra is worn (default 0.80 = 20% less) |
| **With top** | Bounce multiplier while a top is worn without a bra (default 0.90) |
| **Adapt to breast size** | Bigger breasts move heavier and lag more, smaller ones stay tighter. Updates live as you change the size in the maker. |

The line under these shows what the plugin currently sees, e.g. `Now: bra + top · size 62%`.

### Advanced mode (optional)

Click **[+] Advanced** to see the exact values sent to the game for each bone: Damping, Elasticity, Stiffness and Inert. Tick **Edit raw values manually** to take full control of each bone. Manual mode starts from your current slider result, so nothing jumps. Click **Use sliders** to go back.

### Soft flesh tab (new in 1.1, expanded in 1.2, all off by default)

These deform the skin mesh itself, on top of the jiggle bones. Each one is **off** until you tick it, so old cards look exactly as before.

| Option | What it does |
|---|---|
| **Touch / Dent** | Fingers of *other* characters and Studio items press into the skin, the flesh bulges around them, and fast hits send a wave across the skin. With only one character in the scene, tick *Own hands too* so her own hands squish her skin (her fingers never dent themselves). *Dent depth* sets how deep; *Spring back* sets how fast it recovers (low = gooey). Tick *Own hands too* if a character should dent themselves. |
| **Bodies collide too** | Other characters' thighs, hips, belly, chest, breasts and arms press in as well, not only their hands. |
| **Squish** | Pressed skin spreads away from the contact and a soft bulge rises around it. With several fingertips this gives the "grab" look: skin puffs up between the fingers. |
| **Studio items press in** | Items you marked as colliders flatten the skin when the body rests on or pushes into them (see *Studio item colliders* below). |
| **Impact Ripple** | A fast hit sends a wobble through the belly, butt, thighs and breasts around the contact. |
| **Face Wobble** | Cheeks lag a little behind quick head movement and settle back. |
| **Limb Jelly** | Thighs, calves and upper arms jiggle when the character moves. |
| **Strength** | 1.00 is a bit stronger than real life. The flesh sliders go up to 3.00 for an exaggerated, much stronger look. |
| **Poke buttons** | Give the breasts, butt or cheeks a single bounce right now. Handy for testing. |

The status line at the bottom says whether the mesh is *active* or *sleeping*. When nothing is moving or touching, it costs nothing.

### Studio item colliders

Item shapes can't be detected automatically: the box around a sofa would include the air above the seat. So you choose:

1. Select an item in the Studio workspace, open the *Soft flesh* tab and click **Make collider**.
2. Pick **Box** (beds, floors, tables, seats), **Sphere** or **Capsule** (balls, poles, rounded props). Use **Size** to shrink the shape if skin dents before it touches the item.
3. Tick **Studio items press in** on every character that should react.

**Seeing colliders:** item colliders are drawn as **green outlines** while the Soft Sway window is open. Tick *Show body colliders* to also see every character's colliders (**yellow** = hands, **blue** = body parts), and *Always show* to keep the outlines on with the window closed. Outlines are never saved into renders unless *Always show* is on.

**Make collider** picks the shape for you: **Fitted** for most props (a chain of capsules that follows the item's real thickness along its length, so a shaft is thin and its base round), **Sphere** for balls, **Box** for flat things like beds and floors. **Press** (default) dents the skin straight in like a hand and holds it; **Insert** lets the skin open and stretch around the item (a mouth). You can still switch shapes and adjust *Size*.

Colliders follow the item when it moves, are saved with the scene, and are copied or removed along with the item. Use one collider per flat part: for a sofa, make the seat cushion and the back separate items, or use a box only for the seat.

### Timeline (Studio)

If you have [Timeline](https://github.com/IllusionMods/KK_Plugins) installed, Soft Sway adds tracks you can keyframe on a character:

- **Sliders:** breast/butt bounce, softness, motion response and droop, plus dent depth, squish, dent recovery, face wobble, limb jelly and impact ripple amount.
- **Impulses:** *Breast Impulse*, *Butt Impulse*, *Cheek Impulse*. In the Soft flesh tab, turn the impulse on and add a keyframe where the hit should happen, then turn it off and add another keyframe a little later. Each off → on change fires **one** bounce.

Without Timeline, the plugin works normally and these tracks just don't appear.

### Presets and defaults

- **Save a preset:** type a name under *My presets* and click **Save**. Click the name later to load it onto any character.
- Preset files are plain text in `BepInEx\config\SoftSway\presets\`, so you can share them with friends.
- **Set as default:** every character whose card has no Soft Sway data yet starts with these settings.

---

## How it works

Koikatsu already has jiggle physics. Each breast and butt cheek is a small chain of bones driven by the game's **DynamicBone** system. The game sets those bones' physics values from the card's softness/weight sliders, and those values are quite limited.

Soft Sway takes over those same bones instead of adding new physics on top. That keeps it fast and compatible with poses, animations and H scenes.

1. **Sliders → physics values.** Your Bounce / Softness / Motion response / Droop settings are turned into the four values each bone understands:
   - **Damping:** how quickly movement dies out.
   - **Elasticity:** how strongly it is pulled back to rest.
   - **Stiffness:** how far it can move away from rest.
   - **Inert:** how much it just follows the body instead of lagging.

   At 1.00 every slider gives a well-tested "soft" baseline. Moving away from 1.00 scales the values up or down smoothly.
2. **Context adjustments.** Before the values are applied, bounce is reduced when a bra or top is worn, and the result is adjusted for breast size.
3. **Safety limits.** Values are kept inside a range where the bones stay stable, so extreme settings can't make them vibrate forever.
4. **Writing to the game.** The values are written into the game's own breast and hip bone chains. The game is stopped from overwriting them while Soft Sway is in control.
5. **Watching for changes.** Every frame the plugin checks (very cheaply) whether clothing or breast size changed, and only re-applies when something did.
6. **Clean off switch.** Before changing anything, the plugin remembers the game's original values. Turning a part or character off puts those back exactly.
7. **Saving.** Settings are stored inside the character card (and Studio scenes). Cards are only touched if Soft Sway is actually used on that character.

**Soft flesh (mesh) features:**

- **Own copy of the mesh.** Each character gets a private copy of its body (`o_body_a`) and face (`cf_O_face`) mesh, so other characters using the same base mesh are never affected. Eyes, lashes, teeth and tongue are never touched. Turning the features off puts the game's original mesh back.
- **No torn seams.** Copies of a vertex that sit at the same spot (texture seams) always move together. Real openings, like the neck edge where body and head meet, are locked in place and the effect fades in over the next two rows of vertices.
- **Springs, not a full simulation.** Limb Jelly and Face Wobble are a few springs per character (thighs, calves, upper arms, cheeks). The game's own skin weights decide how much each part of the skin follows them.
- **Butt crease** (*Fold depth*, 0 = off): the fold under the butt cheeks is traced in Koikatsu's body UV layout, which uncensor bodies share, and pulled in so the cheeks read as separate from the thighs. The butt wobble always stops at the fold, so the cheek bounces and the thigh below stays put.
- **Her own body presses itself** (*Own hands too*, on by default, and *Own body presses itself*): her fingers sink into her own breasts, her arms squeeze her breasts, her thighs press together, and her calves press into her thighs and butt when she kneels. Each part may only press the parts listed for it, never itself or the joint it hangs from, so armpits, hips and knees don't dent at rest.
- **How the skin moves (1.9).** The same model as the SoftFlesh plugin, written from scratch: every skin vertex is pushed in along its normal until it sits on the surface of whatever presses it, never deeper than *Dent depth*. Overlapping fingers blend smoothly, the flesh bulges in a ring around them (*Squish*), and the result is smoothed across neighbouring vertices. Each vertex is a spring tied to its neighbours, so a press spreads softly and a fast hit sends a wave across the skin that settles in about half a second.
- **Not in the character maker:** soft flesh (dents, face wobble, limb jelly, crease) and hand pushing are switched off in the maker, which always shows her original mesh. They work in Studio and in the game.
- **Hands push breasts & butt** (1.10, off by default): every finger joint, fingertip and palm of every character gets a small jiggle-bone collider (the same kind of collider KKPE can add by hand). They're added to the breast and butt jiggle bones of each character with the option on, so a hand shoves the whole breast or butt cheek aside and it springs back, while the dents sink the fingers into the skin. *Push strength* sets the collider size. Turning it off takes exactly those colliders out again.
- **Fingers catch the skin.** Once a finger (or a Press item) has pressed a spot, the skin stays pushed under it however deep it sinks, so a posed grab shows the flesh squeezed instead of fingers passing through. Hand poses often sink fingers much deeper: each finger knows where its wrist is, so the skin where it went in (on the wrist side) is still held down for fingers buried up to about 6 cm, while the far side of the breast is left alone.
- **No game-breaking tricks.** SoftFlesh subdivides the mesh, runs worker threads and hooks the camera; Soft Sway does none of that. The vertex count never changes, so overlays, uncensors, clothes and other plugins keep working. To still catch fingers on the game's coarse mesh (1-2 cm between vertices), a finger presses like one 1.5x its real size, and a slap's wave is capped so it can't shake half the body.
- **Colliders.** Each finger is two capsules (base joint, and middle joint to past the fingertip). Body colliders are sized from each character's own skin, so thick thighs or a big butt get matching colliders. Studio items are boxes, spheres, capsules or a fitted chain of capsules. Each part of the skin only tests the colliders near it, so two characters pressed together stay fast.
- **Dents follow the real surface.** Touches are measured against the skin's current shape, including facial expressions and mouth shapes, and shading is updated without seam lines.
- **Sleeps when idle.** If no hand is near and everything has settled, no mesh work happens at all.

Based on ideas from [BreastPhysicsController](https://github.com/IllusionMods/BreastPhysicsController) (native bone control, card saving, restoring originals) and [SomaDynamics](https://github.com/DevoLutioner/SomaDynamics) (simple feel sliders, presets, males off by default). The code is new.

---

## Settings file

`BepInEx\config\softsway.koikatsu.cfg`. You can also change these in-game from the plugin settings menu (**F1**).

| Setting | Default | |
|---|---|---|
| Open window | Shift + J | Keyboard shortcut |
| Master switch | On | Turns the plugin off for everyone without changing cards |
| Auto-enable on new characters | On | Characters without Soft Sway data start enabled with your default |
| Males off by default | On | Male characters start disabled (can still be enabled by hand) |
| Follow Studio/Maker selection | On | Window follows the selected character |
| Window scale (%) | 100 | Make the window bigger or smaller (75–200) |

---

## Troubleshooting

| Problem | Fix |
|---|---|
| Shift + J does nothing | Check the DLL is in `BepInEx\plugins\SoftSway\` and that KKAPI is installed. Look for errors in `BepInEx\LogOutput.log`. |
| "No breast/butt physics bones" message | The character is low-poly or still loading. Wait a moment, or use the full model. |
| Physics feel wrong or jumpy | Make sure BreastPhysicsController / SomaDynamics breast & butt control are turned off. |
| Settings lost after reloading | Save the card or scene after changing settings. |
| Soft flesh does nothing | Each option must be ticked in the *Soft flesh* tab. Touch / Dent needs another character's hand on the skin (or *Own hands too*). |
| Skin dents in the air near a Studio item | Lower that collider's **Size**, or switch Box to Sphere/Capsule for rounded items. |
| Skin pushes through clothing | Bulges and jiggle move the skin only; clothes are separate. Lower *Squish* or the jiggle *Amount* for clothed scenes. |
| Body looks wrong with an uncensor or body-mesh mod | Soft flesh copies whatever mesh the character has and re-copies it if another mod swaps it. If something still looks off, untick the Soft flesh options for that character and report it. |
| Males don't jiggle | Intended by default. Tick *Enable* for that character, or turn off *Males off by default*. |

Found a bug? Open an issue and attach your `BepInEx\LogOutput.log`.

---

## Building from source

Requires the .NET SDK (6 or newer). The NuGet feeds are set up in `nuget.config`.

```bash
dotnet build SoftSway.sln -c Release
```

The DLLs and release zips appear in `bin/`.

## License

GPL-3.0
