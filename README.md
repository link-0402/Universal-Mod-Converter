# Universal Mod Converter

A [Dalamud](https://github.com/goatcorp/Dalamud) plugin that moves [Penumbra](https://github.com/xivdev/Penumbra) mods to a different item, slot or race, keeping the mod's options and toggles intact.

## What it does

- **Gear and facewear:** retarget an item to any other wearable item, including a different slot. Weapons are not supported.
- **Head gear, facewear and accessories for another race:** keep the item and reshape the model a mod has for one race for another (Lalafell only among Lalafell). The race gets the item's EQDP entry so the game loads its new model, and head gear the EST entry of the extra skeleton its physics bones need, with the source race's skeleton copied for a race that has none. This is a conversion of its own: choose **Another race** under **To**. Several races can be added in one plan; converting the same item to another item has to run separately.
- **Hair, faces, tails, Viera ears and skins:** retarget to another ID and/or race, reshaped for the target. Tails and Viera ears can convert into each other.
- **Retextures:** add a mod's textures (and face or skin materials) for other races and IDs at once (the other faces of a race, for example), either beside the original in its existing options or in new option groups per race. This covers skins, faces, and any hair, tail or ear mod that only replaces textures. A skin has no slots, so it only lists the races that have a skin of their own (Elezen and Miqo'te wear the Midlander one, for example).
- **Animations:** play an idle in any idle slots you tick (ticking several gives every race an option group to choose its slot in), optionally retargeted to other races and with a facial expression; move an emote's animations to another emote, move a facial expression to another expression, retarget body animations to other races, and attach a facial expression from the game's list or another mod. Retargeting finds the skeleton an animation was made for among the game's and your installed skeleton mods (IVCS, YAS or larger ones), so the animation mod doesn't need to include it, and rebuilds it for the smallest standard skeleton of the target race (the game's, IVCS or IVCS + YAS) that has every bone it moves. Only races that have a file of their own for the animation are listed to retarget to. A race that borrows another race's file (most do, for most emotes) plays that race's copy, so it gets the animation with it; the race list names those races under the race they borrow from, and the technical details say which races each file covers.
- **Merge modpacks:** combine two modpacks into one new mod, with an explicit choice of which one wins where they overlap.
- **Batch conversions:** queue up several gear, facewear and animation conversions and apply or revert them together as one result. Hair, face, tail, ear and skin conversions (retextures included) run on their own.
- **Safe by default:** everything is previewed before anything is written, and every conversion can be reverted.

## Installation

The plugin is distributed through my shared [DalamudPlugins](https://github.com/link-0402/DalamudPlugins) repository.

1. Open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, add this URL and click **Save**:
   ```
   https://raw.githubusercontent.com/link-0402/DalamudPlugins/main/repo.json
   ```
3. Find **Universal Mod Converter** in `/xlplugins` and install it.

Penumbra must be installed. Without it the plugin still works on mod folders you enter by path, but new mods have to be added to Penumbra by hand.

## Using it

Open the window with `/umc` (settings: `/umcconfig` or the cog icon).

1. **Pick a mod** in the browser on the left, or enter a folder path under **Other folder**.
2. **From/To:** pick the source item, hair, face, tail, ear, skin or animation, and its target.
3. **Add selection to conversion plan.** Repeat for anything else to convert in the same pass (hair, face, tail, ear and skin conversions have to run on their own).
4. **Output:**
   - **Create a new mod**, **Add to this mod** to put the result beside the original, or **Convert in place** to replace it. A hair, face, tail or ear added to this mod loads the same textures as the original; only the model and the files the conversion changes are copied.
   - With **New files in their own option** ticked, a gear item, hair, face, tail or ear added to this mod puts what the conversion makes new (the converted model, copies it had to change, files it takes from the game) and the metadata it adds into an option of its own beside the original's, switched on, so the converted item can be turned on and off by itself. The option goes into the group whose option holds the original's model: a multi-select group as it is, a single-select group with only that option turned into a multi-select one (each collection keeps its choices in it, and Revert puts them back). A model in Default goes into a multi-select **Converted** group instead, which later conversions add their options to. Its paths to files the mod already has (textures, shared materials) are still added beside the original's. New files the mod's options choose between (a material per colour option) stay in those options, and so does anything a single-select group loads only for some of its choices; when that is the model itself (a model per variant), nothing gets an option of its own, and a note above the convert button says so.
   - With **Only what's converted** ticked (the default), a new mod holds only the converted items or animations, without the groups and options that end up empty, and without any group when only one option is left. An option named exactly after the idle slot it comes from ("Idle 3", "Standing idle 3") is named after the new slot; every other name stays. Untick it to copy the whole mod instead, everything else included, with the conversions made in it as converting in place would.
   - Retextures instead offer **Add paths on existing options** or **Create new groups for new paths**, optionally with **Create as a new mod** to write them to a copy of the whole mod; the original always keeps working.
   - An idle plays in every slot you tick; its current slot keeps it only while ticked, so converting in place with it unticked moves the idle away.
   - Ticking more than one slot puts the idle into a single-select option group per race instead, with an option for each ticked slot in slot order. Every group starts on "-", so choose each race's slot in Penumbra. In every output mode the idle's own files move out of the options they were in, into the option for its own slot, and a retarget's source race keeps a group of its own (unless a new mod leaves it out).
   - Retargeting lists the source race ticked: a new mod holds its animation too unless you untick it, adding to this mod always keeps it, and converting in place moves the animation from it to the ticked races.
   - An expression added to this mod gets an option group of its own, so the animation can still be played without it.
   - Hovering an option explains it, and hovering the text under it says what it does with what you planned.
5. **Review:** the plan previews automatically, and anything that stops it or changes the result is listed above the convert button. **Parts** on a plan row lets you leave parts of a model out, for gear, hair, face, tail and ear conversions, with a live preview on your character (Glamourer can put the original gear item on for you). Body parts of a model that changes slots start switched off; the button says how many are off.
6. Click **Create a new mod**, **Add to this mod** or **Convert in place** based on the selection above. The result is verified and loaded in Penumbra.

Nothing converts until it's added to the **conversion plan**; the plan is previewed and applied as a whole, so one apply is one revertable entry in **History** (top right).
**Merge modpacks** (top right) is a separate flow for combining two modpacks, such as separate mods containing only textures and only models. I'd recommend using this before attempting to swap such mods.
**Show technical details** in the settings adds two tabs to the bottom of the window: every note, path and metadata entry of the plan, and the log. When a conversion fails, **Copy log** on its message copies what to paste into a bug report.
The **changelog** opens by itself after an update, and any time from the book icon in the window header.
During gear conversion you can tick off parts of the mesh you'd like to remove. When converting to a different slot, body parts will automatically be removed. Note that this cannot automatically add body meshes for the new output slot. Part toggles move with the model: a tag like `atr_tv_a` becomes the new slot's `atr_nv_a`, so the mod's IMC options keep switching those parts. On an accessory the game itself only switches `_a`; `_b` to `_j` rely on Penumbra's custom shape and attribute support, which is on by default.

## Safety and reverting

- Nothing is written during preview, and new mods are validated in a staging folder before being moved into place.
- Converting in place or adding to a mod keeps a backup and swaps in atomically; a failed load restores the original automatically. Merges always create a new mod, so they leave both modpacks untouched.
- Reverting never deletes anything — it moves the output into a backup folder (by default a hidden `.umc-backups` folder next to your mods). Backups expire after a configurable age/count (never one you could still revert to), and a crash is cleaned up on the next start whether or not old backups are deleted automatically.

## License

[AGPL-3.0-or-later](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for behavior references and attribution.
