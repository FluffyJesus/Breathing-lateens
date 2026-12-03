# Breathing Lateens

**Authentic lateen seamanship, living sailcloth physics, and real Lift & Drag aerodynamics for Sailwind.**

Inspired by traditional Mediterranean feluccas, dhows, and *Following Seas*, **Breathing Lateens** turns Sailwind's lateen rigs from stiff single-axis triangles into living, breathing, deeply trimmable sails — without breaking vanilla controls or modded ships.

<img width="1190" height="902" alt="image" src="https://github.com/user-attachments/assets/c3f938a7-664c-4ec4-86cb-e7c49a792816" />

---

## Key Features

### 1. Alt-Mode Controls on Vanilla Winches
No extra cluttered winches — just hold **`Alt`** while using your existing lateen reef and sheet winches (works in both mouse-drag and sticky-click modes):
- **Yard Pitch (`Alt + LMB` on Reef Winch):** Hoist the yard steep for upwind pointing or lower it nearly horizontal for stable downwind running, with progressive gravity resistance as you hoist.
- **Yard Dipping (`Alt + RMB` on Reef Winch):** Dip the lateen yard smoothly across the mast from the **Bad Tack** (pressed against the mast) to the **Good Tack** (clean leeward airflow). Requires aligning the yard within `±10°` of the mast and reefing to `<= 50%`.
- **Sheet Ease & Belly (`Alt + LMB` on Angle/Sheet Winch):** Continuously ease or flatten the sail's belly/camber on a true constant-length 3D sheet rope — zero artificial bungee stretching.

### 2. Manual Running Shrouds
On lateen rigs with one-sided running shrouds (vanilla Dhow, Sanbuq, Boum, ShipyardExpansion parts, and modded ships like San Juan):
- Walk up to the shrouds at the rail, hold **`Alt`**, and press **`Alt + RMB`** (same `±10°` vertical + `<= 50%` reef prep) to cast them off and shift them smoothly to the opposite rail — including attached ratlines and shroud pennants!
- Automatically detects one-sided vs. double shrouds by pure 3D geometry (double shrouds are left untouched) and always stays synced opposite the yard after Shipyard visits or loading a save.

### 3. Physical Tack Line / Vang
Need to back a lateen sail out of irons or trim the lower yard tip by hand?
- With empty hands, look at the **lower tip of the yard (Tack)** while holding **`Alt`** → **`Alt + RMB`** grabs a physical 3D catenary tack line.
- **`RMB`** on **any nearby winch** belays the line onto that winch.
- **`Alt + LMB`** on that winch hauls or eases the yard tack with realistic wind & tension resistance; **`Alt + RMB`** casts it off.

### 4. Shipyard Clew-Corner Shaping
Customize the proportions of your lateen sails right inside the Shipyard (compatible with **ShipyardExpansion**):
- Native **`Clew ◄ ► ▲ ▼`** buttons on the Shipyard parchment UI let you reshape the free clew corner independently of the wooden yard — craft tall, high-aspect upwind sails or long, low downwind scoops!
- Widens Shipyard yard tilt limits to match full physical range (`-10°` past mast to `+10°` past deck horizon).
- Shapes and trim states persist automatically per save slot.

### 5. Living Sailcloth & Real Lift + Drag Aerodynamics
- **True Lift + Drag vector model:** Sail force is no longer a single scalar along a rigid yard — it combines real **Lift ($\perp$ apparent wind)** and **Drag ($\parallel$ apparent wind)** driven by angle of attack, belly/camber, aspect ratio, yard pitch, and tack side.
- **Upward bow-lift downwind:** Lowering a lateen yard on a broad reach or run creates gentle, bounded upward lift that lightens the bow and reduces nose-diving in following waves.
- **Readable living canvas:** The cloth visually tells you how well your sail is trimmed — smooth taut airfoil when dialed in, crisp transverse waves & swaying sheet when luffing, heavy leeward buffet when over-sheeted/stalled, and natural gravity drapes with gentle breathing ripples in calm air.

<img width="1758" height="1362" alt="Screenshot_59" src="https://github.com/user-attachments/assets/48d36313-3703-4be8-ac23-988220c623ca" />

---

## Controls Quick Reference

| Action | Control | Notes |
| :--- | :--- | :--- |
| **Normal Reef / Sheet** | Vanilla `LMB` | Completely unchanged! |
| **Yard Pitch (Hoist / Lower)** | `Alt + LMB` on **Reef Winch** | Up = steeper upwind, Down = flat downwind |
| **Dip Yard Across Mast** | `Alt + RMB` on **Reef Winch** | Needs yard within `±10°` of mast & `<= 50%` reef |
| **Sheet Ease / Belly** | `Alt + LMB` on **Sheet Winch** | Pull = flat upwind, Ease = full belly downwind |
| **Shift Running Shrouds** | `Alt + RMB` looking at **Shroud Rail** | Same `±10°` + `<= 50%` prep as dipping |
| **Grab / Cast Off Tack Line** | `Alt + RMB` looking at **Yard Tack** | Empty hands; `RMB` on any winch to belay |
| **Haul / Cast Off Tack Line** | `Alt + LMB` / `Alt + RMB` on **Belayed Winch** | Great for backing out of irons! |
| **Shipyard Clew Shaping** | `Clew ◄ ► ▲ ▼` buttons in Shipyard | Also available in `F8` window |
| **Live Tuning & Telemetry** | `F8` | Customize physics & view live `α`, `P`, `CL`, `CD` |

---

## Beginner's Guide: How to Trim a Lateen Sail

You don't need to be an aerodynamicist to sail faster with **Breathing Lateens** — just watch the cloth and follow this simple cheat sheet:

### Reading Your Sail Visually
- **Smooth, firm, quiet curve:** Sweet spot! Maximum drive for your course.
- **Rolling waves & swaying sheet rope:** **Luffing** — you're pointing too high or your sheet is too loose. Pull the sheet in or bear away slightly.
- **Heavy, low shuddering pouch:** **Stalled / over-bellied** — too much belly for upwind, or sheet strapped too tight on a reach. Flatten the sheet upwind, or ease it on a reach.
- **Soft hanging folds / clew dropping down:** **Calm air or yard hoisted too vertical** for the current wind — lower the yard to catch light breeze, or wait for more wind.

### Wind Direction → Best Trim → What to Avoid

| Wind Direction | Recommended Sail Setup | Pros & Cons / Common Mistakes |
| :--- | :--- | :--- |
| **Close-Hauled (Upwind)**<br>*(30°–50° off the wind)* | **Good Tack** (yard on leeward side of mast), **Yard raised** (`65%–85%`), **Flat sheet** (`0%–10%` ease), tall/narrow clew shape. | **Pros:** Sharpest pointing, fastest upwind VMG, minimal sideways drift.<br>**Cons:** Higher heel on gusts; narrow margin before luffing.<br>**Avoid:** Staying on the **Bad Tack** (mast blocks airflow → `-15%` lift & early luffing) or carrying a **deep belly** (induced drag turns your speed into sideways heel!). |
| **Close Reach**<br>*(50°–75° off the wind)* | **Good Tack**, **Medium-high yard** (`50%–75%`), **Slightly eased sheet** (`15%–30%` ease) for a modest belly. | **Pros:** Peak aerodynamic lift — often your boat's top speed!<br>**Cons:** Strong heeling force; ease the sheet on gusts.<br>**Avoid:** Strapping the sheet dead flat (`0%`) — pushes the sail into stall (lots of heel, less speed). |
| **Beam Reach**<br>*(75°–110° off the wind)* | **Good Tack**, **Neutral-to-low yard** (`35%–60%`), **Eased sheet** (`30%–55%`). | **Pros:** Blistering speed from combined Lift + Drag, easy steering groove.<br>**Cons:** Can heel hard if wind builds — lower the yard if gusts hit.<br>**Avoid:** Hoisting the yard **straight vertical (`100%`)** with a tight sheet — huge capsize risk in gusts! |
| **Broad Reach**<br>*(110°–150° off the wind)* | **Lowered yard** (`10%–35%`), **Well-eased sheet** (`55%–85%`), full rounded belly, wider/aft clew shape. | **Pros:** Big wind-catching scoop, much less heel, and gentle bow-lift.<br>**Cons:** Watch out for aft sails blanketing forward sails.<br>**Avoid:** Keeping a steep vertical yard — shrinks catching area and increases rolling. |
| **Dead Downwind (Running)**<br>*(150°–180° off the wind)* | **Horizontal yard** (`0%–15%`), **Fully eased sheet** (`75%–100%`), full belly. | **Pros:** Calm, steady, low-roll ride (like a low square sail); upward sail tilt gently lifts the bow out of following waves.<br>**Cons:** Naturally slower than a beam reach (because you're running away from the wind).<br>**Avoid:** Tight flat sheet (blocks the sail from squaring up) or steep vertical yard (pushes the bow down into waves). |
| **Squalls & Heavy Weather** | **Reefed `<= 50%`**, **Lowered yard** (`0%–35%`), eased sheet to spill gusts. | **Pros:** Low center of effort dramatically cuts heel; running off with a lowered yard keeps the bow dry.<br>**Avoid:** Full unreefed sail + **vertical yard (`100%`)** + tight sheet — a squall will fill the entire high cantilevered canvas and aggressively heel or capsize your vessel! |

---

## Installation

1. Install **BepInEx 5** for Sailwind.
2. Download `BreathingLateens.dll` from Releases.
3. Place `BreathingLateens.dll` into `Sailwind/BepInEx/plugins/`.
4. Launch the game! Press **`F8`** in-game at any time to tweak settings or view live telemetry.

**Compatibility:**
- Works with all vanilla lateen ships (Dhow, Sanbuq, Baghlah) and modded ships (including custom lateen masts & **ShipyardExpansion**).
- [Sail Rebalance](https://github.com/DogEggz01/Sail-Rebalance): Automatically disables Sail Rebalance's duplicate lateen brace-winch dipping & bad-tack penalty while keeping its Junk & Gaff rebalance 100% active.
- [Sailwind Hand Over Hand](https://github.com/DiamondMiner99/sailwind-handoverhand): Seamlessly yields Alt + LMB on lateen winches to Breathing Lateens and spawns a real on-demand Hand Over Hand rope coil (yard pitch / sheet ease) beside the winch the first time you use Alt + LMB on it (zero deck clutter until used; coils reset cleanly on Shipyard entry or save reload).
- Safe to add to or remove from existing saves (trim & clew shape states are stored in a lightweight sidecar file next to your save).

---

## Under the Hood (Technical Notes)

For curious modders and sailors:
- **3-Bone Curved-Yard Rigging (`BL_StaticLuffBone`):** Sailwind's lateen yards are curved, while vanilla sails only have 2 bones (`Armature -> YardBone -> ClewBone`). Breathing Lateens adds a 3rd static bone directly on the visual root and remaps only the outer curved luff-edge vertices (`<= 3.5 cm` from vanilla spar pins) onto it. This lets the sail body and clew swing freely without ever detaching from the curved wooden spar or desyncing the sheet rope.
- **Runtime Yard Collar Splitter (`BL_YardCollar`):** Uses a Union-Find triangle-island pass to separate the mast parrel/collar baked inside Sailwind's yard meshes into a counter-tilted static collar around the real wooden mast.
- **3D PBD Sheet Sphere & Aerodynamic Polar:** Clew position is solved via a 3-constraint PBD projection (leech, foot, and constant-length sheet sphere around the deck block) fed by a true deck-plane **Lift + Drag** vector (`C_L * e_L + C_D * e_D`) with physical aspect-ratio induced drag, cantilevered clew gravity droop on steep yards, and bounded upward vertical lift (`<= 12%` vessel weight) applied in `Sail.ApplyForce`.
- **Pure-Geometry Shroud Detection:** Running shrouds are identified purely from 3D mesh topology (tall, rail-anchored, inward-tapering toward the masthead, fore/aft rake `<= 45°`, strictly one-sided) and mirrored via exact 3D plane reflection — zero reliance on prefab naming conventions.
