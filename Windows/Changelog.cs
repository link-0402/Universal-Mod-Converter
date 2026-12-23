namespace UniversalModConverter.Windows;

/// <summary>One change; a highlight is one of the main changes of its release.</summary>
internal sealed record ChangelogEntry(string Text, bool IsHighlight);

internal sealed record ChangelogRelease(string Version, IReadOnlyList<ChangelogEntry> Entries);

/// <summary>
/// What changed in each release, newest first; <see cref="ChangelogWindow"/> shows it. Needs no Dalamud, so the tests
/// can check that the newest release is the csproj's version: a version bump without notes fails there.
/// </summary>
internal static class Changelog
{
    public static IReadOnlyList<ChangelogRelease> Releases { get; } =
    [
        Release("1.8.0.1",
            Entry("The plugin now shows its icon in the plugin installer once installed, and the icon is purple to match the window's colours.")),
        Release("1.8.0",
            Highlight("An emote pack whose options each hold their own version (for example many dances on one emote) can now go to several emotes at once with every version kept: tick the emotes, then choose a group per emote (the versions as options) or a group per version (the emotes as options)."),
            Entry("A mod already laid out as a group per version can take more emotes: they are added as options in name order, and the original emote stays selectable."),
            Entry("Swapping an emote to several emotes now makes one group per emote for every race instead of one group per race."),
            Entry("Emote swaps now also cover the races that played the mod's file through another race's copy, so the dance no longer goes missing for them."),
            Entry("Collections keep their choices when a conversion renames, moves or adds option groups."),
            Highlight("The emote list marks looping emotes, filters to dances, other emotes, looping or one-shot emotes, and has tick boxes with \"Tick all looped\" (which follows the filter)."),
            Entry("Emotes are shown by name, without a slash."),
            Entry("Large in-place conversions no longer fail with \"Access to the path ... is denied\" while a virus scanner still holds the new files."),
            Entry("The From/To cards and the conversion plan can be resized by dragging their dividers."),
            Entry("New plugin icon.")),
        Release("1.7.1",
            Entry("Swapping one emote's animation to several different emotes no longer fails as a conflict: the mod gets an option group per race where you pick which emote plays it."),
            Entry("Mods with one option per race in each of several groups (for example Idle on / Au Ra and No IVCS / Au Ra) can now be converted: choosing which option to take it from settles every race instead of blocking all the others.")),
        Release("1.7.0",
            Entry("Retargeting an animation to another race no longer fails with a \"would need shear\" error, and the converted animation keeps standing feet on the floor and the hips at the right height."),
            Entry("The retarget race list now shows only races with an animation file of their own, and names the races that play each file."),
            Highlight("Idles can now be put into idle slots of another idle family, like looped emotes."),
            Highlight("New window style shared with XIV Instant Edit; Ko-fi, Discord and Settings sit in the window header."),
            Entry("A preview that runs into a problem now opens the Plan tab and writes the problem to the log.")),
        Release("1.6.3",
            Highlight("Converting a hair to another race now rebuilds a custom hair skeleton for that race, so hair with physics no longer floats above the head."),
            Entry("Lying poses (/Sleep in bed and the lying ground poses) are recognised as their own idle family, so mods replacing them can be swapped like other idles."),
            Entry("Top, legs and feet of one set can now be converted to one target set in a single run when they share textures or materials."),
            Entry("No more false missing-material warnings for a model an option loads from its own material folder.")),
        Release("1.6.2",
            Highlight("Idle animations can now be swapped to looped emotes, and looped emotes can be put into idle slots of any race family (as slot groups when several are ticked)."),
            Entry("Converting a hair to another race now copies a custom hair skeleton the mod ships (such as Instant Edit's), so the hair keeps its physics bones."),
            Entry("Gear converted to another race keeps its material names (rings, hats) and its part toggles; switching the converted item's option off gives you the mod as it was."),
            Entry("Head pieces and accessories with a mesh that has no bones can now be converted to another race."),
            Entry("A Hrothgar tail converted twice and a converted Xaela, The Lost or Veena face now load correctly."),
            Entry("After a conversion is rolled back because Penumbra could not reload the mod, it is previewed again instead of offering an Apply that wrote empty files."),
            Entry("A retarget that would remove the animation and add nothing is now refused."),
            Entry("Backups a revert still needs are no longer deleted by the age or count limit."),
            Entry("The merge window no longer shows \"Already exists\" right after creating a merge."),
            Entry("The log's scroll bar no longer jitters at the bottom.")),
        Release("1.6.1",
            Highlight("New \"Free set\" filter for gear and accessory targets: lists only items of sets in which exactly the slots your mod has items in are free and every other slot is already modded in your collection."),
            Entry("Variants of one item that the game and the mod give the same look are now listed as one entry (for example \"0585-1/2\") instead of once per variant."),
            Entry("Animation conversions now write each race's copy to the file that race actually plays: most races borrow another race's file for most emotes, and before, their converted animation never played. The plan says which other races share a file."),
            Entry("Converting gear in place now also moves textures and other files nothing else loads, instead of leaving them behind where they conflicted with the original mod."),
            Entry("Models whose exporter leaves names out of the string count (some hair mods) are no longer refused."),
            Entry("Long names in the mod's item list are cut short instead of running into the tags; hover for the full name.")),
        Release("1.6.0",
            Highlight("New \"Another race\" conversion for head gear, facewear and accessories: keep the item and reshape a mod's model made for one race for others (Lalafell only among Lalafell). Several races can be added in one plan, and head gear brings the extra skeleton its physics bones need."),
            Highlight("A hair, face, tail, ear or skin can be converted to several races at once: those conversions share one plan and, added to the mod, each goes into its own option."),
            Entry("Converted faces now fit their neck onto the target race's body instead of leaving a gap of up to a few centimetres (Roegadyn, Hrothgar, Lalafell)."),
            Entry("Fixed Midlander hairs converted to another race with the same ID (101-200) loading no material and not showing."),
            Entry("Gear converted for races without a model of their own on the source item no longer shows the wrong model before conversion."),
            Entry("Left ring retextures and left ring sources now work with the right ring material the game actually uses."),
            Entry("Emote swaps cover every position an animation plays in (sitting, ground sitting, upper body)."),
            Entry("The Xaela skin can go to other races' skin and the other way round; Hrothgar skins get every fur folder."),
            Entry("Face, tail and ear materials are named the way the game reads them, so converted tails (including to Hrothgar) and Au Ra, Lost and Veena faces load their materials. A face whose mod only has one clan's material uses the other clan's copy."),
            Entry("New plan warnings for a converted hair whose material can't be found and for hair weighted to physics bones the target doesn't load."),
            Entry("A Discord invite button in the title bar.")),
        Release("1.5.5",
            Highlight("New \"New files in their own option\" setting: a gear item, hair, face, tail or ear added to an existing mod can put everything the conversion makes new into an option of its own, switched on, so the converted item can be turned on and off by itself."),
            Entry("When that turns a single-choice group into a multi-choice one, every collection keeps the choice it had, and Revert puts the group back.")),
        Release("1.5.4",
            Entry("Fixed \"Only what's converted\" leaving out things the converted item uses: VFX options (such as an effect's colours), the sounds an effect plays, decals, and the extra skeleton files that move physics bones."),
            Entry("Gear converted into an accessory, or the other way round, keeps its VFX: it is renamed to the file the new item actually loads."),
            Entry("Animations made into a new mod keep the effects and sounds they play from the mod, such as a dance's music or a prop's flash, in the options they were in."),
            Entry("Hair and faces made into a new mod keep the extra skeleton (physics bones) the mod ships for them.")),
        Release("1.5.3",
            Highlight("An idle ticked for several slots now gets a slot choice per race in Penumbra, such as \"Standing idle (Miqo'te Female)\" with an option for each slot, instead of playing in all of them at once. An attached expression comes along in every option."),
            Entry("Gear moved to another slot keeps its part toggles working: the model's part tags are renamed for the new slot, the way Penumbra's item swap does it."),
            Entry("Fixed retargeted animations stretching a fingertip (or the first tail bone) to the floor on IVCS and YAS skeletons."),
            Entry("\"Hide modded\" no longer hides slots or races depending on what is ticked in the other list, and both lists now say how many entries they hide and why.")),
        Release("1.5.2",
            Highlight("Hair, face, tail and ear conversions can now be added to the mod beside the original, which keeps working, or made into a new mod holding only the converted part. Only the files the conversion changes are copied; the rest keep loading the original's textures."),
            Highlight("New \"Only what's converted\" option beside \"Create a new mod\": untick it to get a copy of the whole mod, everything else included, with the conversion made in it."),
            Entry("Retargeting now finds the skeleton an animation was made for among the game's and your installed skeleton mods (IVCS, YAS or larger), and rebuilds it for the smallest skeleton of the target race that has every bone it moves."),
            Entry("An idle can now play in several slots at once, optionally retargeted and with an expression. Mesh groups now also cover hair, face, tail and ear conversions."),
            Entry("Hair and face conversions now take their own shape and attribute switches with them."),
            Entry("Models whose LOD data is a few bytes off the file header now load, so hair and face conversions using them are no longer blocked."),
            Entry("Fixed hair that names its material by a complete path failing with \"material could not be read\", and gear sets or hair roots that only hold files another one loads being listed as items of their own."),
            Entry("Skin variants only one race has (the Xaela skin) are no longer offered to other races."),
            Entry("Fixed IVCS and YAS not being recognised for races without tail bones, removing mesh parts dropping a kept mesh's shapes, an expression doubling on a face, and an animation file the conversion replaced sometimes being left behind."),
            Entry("Safer applying and reverting: a backup folder on another drive is refused up front, older backups stay protected during chained reverts, and an interrupted conversion is recovered after two minutes."),
            Entry("Clearer plans and messages: every problem the plan shows has a title, and the mesh preview says when it could not build a model.")),
        Release("1.5.1",
            Highlight("Targets another mod already changes in your character's collection are now marked red in the target lists, like in Penumbra's item swap, and the tooltip names the mods. This covers gear, hair, faces, tails, ears, skins, idle slots, emotes, expressions and retarget races."),
            Highlight("New \"Hide modded\" toggle on the To card leaves those targets out of the lists. Whatever is selected or ticked stays."),
            Entry("Retargets, emote swaps and idle swaps now only offer races and targets that have an animation of their own in the game. Other races play their parent race's animation and never load one of their own, so no more files are written that would never be used."),
            Entry("Suggested names for new mods now end in \" - UMC\", and a finished conversion no longer shows an \"Already exists\" warning right away.")),
        Release("1.5.0",
            Highlight("Facial expressions are now attached by editing the animation's timeline, can come from the game's expression list, and one facial expression can be moved onto another. Added to a mod, an expression gets its own option group, so the animation can still play without it."),
            Highlight("Retextures now also cover hair, tail and ear mods that only replace textures, and go into the mod itself by default (with a backup). They never overwrite a path the mod already has for a target race."),
            Entry("When several options of a mod have their own version of an animation, you now choose which one the new option group uses, on the card or right in the plan."),
            Entry("Mesh groups now work for every gear conversion in a batch, each with its own Equip button and live preview. Body parts of a model that changes slots start switched off."),
            Entry("The output options now explain what each mode will do with what you've planned. Source cards show what each item replaces, and the preview refreshes on its own."),
            Entry("Fixed batch conversions: later conversions no longer lose the metadata of earlier ones or duplicate shared files, and converting in place removes unused files for every conversion, not just the first."),
            Entry("Fixed merges breaking group conditions or skipping renamed files, shapes bringing back removed mesh parts, option-specific material folders not being carried over, and a crashed conversion not being recovered when automatic backup cleanup was off."),
            Entry("Lower memory use after applying, and fewer disk and Penumbra checks every frame.")),
        Release("1.4.0",
            Highlight("Texture-only conversions (skin, face, tail, ear retextures) now build a Penumbra option group per race instead of rewriting keys in place, and can target several races and IDs at once."),
            Entry("Output mode now decides how a texture-only source is handled: Add to this mod always keeps it working, Convert in place always replaces it, Create a new mod follows your choice."),
            Entry("Fixed a skin root showing a misleading NPC label and ID picker."),
            Entry("Added a Ko-fi button to the title bar.")),
        Release("1.3.1",
            Entry("Renamed from Advanced Penumbra Mod Converter to Universal Mod Converter. The commands are now /umc and /umcconfig. Settings and conversion history from 1.3.0 do not carry over."),
            Entry("Promoted from testing-only to a full release.")),
        Release("1.3.0",
            Highlight("Added a conversion plan: batch several conversions and apply or revert them together as one result."),
            Highlight("Added \"Add to this mod\" output, alongside Create a new mod and Convert in place."),
            Entry("Skin and face textures can be shared across races from a single texture-only root."),
            Entry("Added facial expressions: attach a donor emote's or mod's face animations onto a converted animation."),
            Entry("Mesh group and part removal can be previewed live on your character via Glamourer."),
            Highlight("Added Merge modpacks: combine two modpacks into one new mod with an explicit conflict winner."),
            Entry("Replaced the fixed .apmc-backups folder with a configurable, size- and age-limited backup store; a crash is cleaned up and rolled back on the next start.")),
        Release("1.2.0",
            Highlight("Added animation conversion: move an idle to another idle slot (optionally as a Penumbra option group with one option per slot), move an emote's animations to another emote, and retarget body animations to other races' skeletons."),
            Entry("Retargeting rebuilds every animation against the target race's skeleton, with race-inheritance-aware previews.")),
        Release("1.1.1",
            Entry("Renamed from Advanced Penumbra Item Converter. The commands are now /apmc and /apmcconfig. Settings and conversion history from 1.1.0 do not carry over.")),
        Release("1.1.0",
            Entry("First testing release in the shared repository."),
            Highlight("Redesigned two-pane window with background previews, a plan view and a conversion history with Revert."),
            Entry("Gear slot changes warn that the model keeps its geometry; unwanted mesh groups can be removed before converting."),
            Entry("Hair, face, tail and ear targets are limited to options players can choose, labelled like \"Face 101 (Keeper of the Moon)\"."),
            Entry("Lalafell convert only among Lalafell; faces stay within their gender.")),
    ];

    /// <summary>A version as the releases name it: three parts, and the fourth only for a hotfix ("1.8.0", "1.8.0.1").</summary>
    public static string DisplayVersion(Version version) => version.ToString(version.Revision > 0 ? 4 : 3);

    /// <summary>
    /// Whether the changelog opens by itself at load: once for each new version, but not on a fresh install, where nothing
    /// is new. An update from a version without a changelog has no <paramref name="lastSeenVersion"/>, so it opens then too.
    /// </summary>
    public static bool OpensAtLoad(bool freshInstall, string lastSeenVersion, string currentVersion)
        => !freshInstall && lastSeenVersion != currentVersion;

    private static ChangelogRelease Release(string version, params ChangelogEntry[] entries) => new(version, entries);

    private static ChangelogEntry Entry(string text) => new(text, false);

    private static ChangelogEntry Highlight(string text) => new(text, true);
}
