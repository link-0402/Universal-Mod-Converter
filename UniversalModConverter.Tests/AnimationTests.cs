using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using UniversalModConverter.Core;

/// <summary>PAP editing, idle slots, retarget math and the animation planner on synthetic files.</summary>
internal static partial class AnimationTests
{
    public static (string Name, Action Run)[] All =>
    [
        ("PAP header, entries and Havok replacement", PapRoundTrip),
        ("PAP entry and timeline motion renames", PapRenames),
        ("Timelines are rebuilt in the game's layout, with faces added", TimelineEditing),
        ("A face played by a C009 counts, and a face pack may sit in a folder", TimelineFaceNames),
        ("Animation game paths and idle slots", PathsAndSlots),
        ("Dances are known by their main timeline's key, and the emote list's filter keeps its kind", EmoteKinds),
        ("Retarget keeps rest poses and scales translation", RetargetRestAndScale),
        ("Retarget transfers rotation and folds dropped bones", RetargetRotationAndDroppedBones),
        ("Retarget folds a dropped bone with uneven scale as Havok composes it, without shear", RetargetUnevenScaleFold),
        ("A race rebuild converts the clip as the game does", RetargetRaceConversion),
        ("A race rebuild plants standing feet and keeps raised, tipped and untracked legs", RetargetRaceFeet),
        ("A race rebuild adds no leg motion to a clip that tracks no leg", RetargetUntrackedLegs),
        ("A race rebuild of an additive clip adds no turn of its own", RetargetAdditiveKeepsRest),
        ("Deprecated-additive tracks encode as the game applies them", RetargetDeprecatedAdditive),
        ("Idle swap in place renames and moves the file", IdleSwapInPlace),
        ("An idle goes to several slots at once, moved or kept where it is", IdleSeveralSlots),
        ("A new mod holds the idle in every slot it plays in", IdleSeveralSlotsNewMod),
        ("An animation inside an option goes to its new slots in that option", IdleSlotsInOption),
        ("Adding slots to the mod keeps the original, and each option its own version", IdleSlotsKeepOriginal),
        ("A swap retargets on the way: the target races get it in every slot", IdleSlotsRetargeted),
        ("An expression where the idle is gets a group that switches it for every race", IdleExpressionAtSource),
        ("Several slots become the options of a group per race, in slot order, starting on \"-\"", IdleSlotGroups),
        ("Slot groups give every race written its own options, only where the game has its file", IdleSlotGroupsRetargeted),
        ("Slot groups added to this mod take the original out of its option too", IdleSlotGroupsAdded),
        ("Slot groups hold the version of the idle chosen among several options", IdleSlotGroupsVersions),
        ("An option chosen for one race stands for its group for the other races", IdleSlotGroupsVersionsPerRace),
        ("Slot groups count the idle's own slot while it stays there, as adding to the mod does", IdleSlotGroupsCountTheOwnSlot),
        ("Swapped files follow game-path layouts and reuse unchanged files", SwapLocalNames),
        ("A swap writes nothing for a race without the destination of its own", SwapSkipsRaceWithoutFile),
        ("A swap that would write nothing is refused instead of removing the mod's animation", SwapWritingNothingIsRefused),
        ("Swap pairs the animation the action timeline plays", SwapFromDefaultIdle),
        ("An animation with no counterpart is explained in plain words", UnpairedIsExplained),
        ("Emote swaps pair every position an animation plays in", EmotePositions),
        ("Idles and looped emotes pair by role: loop to loop, start to start", LoopRolesPair),
        ("An idle goes to a looped emote, its start left out where the emote has none", IdleToLoopedEmote),
        ("A looped emote goes into slot groups and keeps its own place as the output mode says", LoopedEmoteToSlotGroups),
        ("Swaps of one animation to several emotes become one choice", SwapsToSeveralEmotesBecomeAChoice),
        ("Every version of an emote becomes an option of each emote's group", EveryVersionBecomesAnOptionPerEmote),
        ("An emote choice holds every race's files in each option", EmoteChoiceHoldsEveryRace),
        ("Every version's group holds every race's files, beside the group they came from", VersionGroupsHoldEveryRace),
        ("A borrowing race leaves the lender's file to the lender only where the lender placed it", VersionGroupsBorrowPerOption),
        ("Collection settings fit a changed mod by position only while its groups and options stay in place", GroupLayoutsKeepPositions),
        ("Every version of an emote gets a group, the emotes its options, every race in each", EveryVersionGetsAGroupOfEmotes),
        ("A standing idle goes into chair sitting slots and keeps its own place as the output mode says", IdleToOtherFamily),
        ("A facial expression swaps to another, with its timeline in every option", FaceSwap),
        ("Attaching an expression names the face in the body's timeline", ExpressionAttach),
        ("Game expressions: one pose, read from the race's own face animations", GameExpressionDonor),
        ("An expression added for a new mod stays in every option that plays the file", ExpressionNewModKeepsEveryOption),
        ("An expression added to this mod goes into an option group beside the original", ExpressionAddedAsGroup),
        ("A new mod of an animation leaves the mod's IMC groups behind", AnimationNewModDropsImcGroups),
        ("A new mod of an animation keeps the sounds its timeline plays from the mod", AnimationNewModKeepsTimelineFiles),
        ("A key written in any case moves", SwapKeyCase),
        ("Every animation conversion of a run removes its own unused files", RunRemovesEveryOrphan),
        ("A face from another mod is checked for every race it plays on", ModFacePerRace),
        ("Retarget adds target races, moves them in place and reports inheritance", RetargetPlan),
        ("A file of the mod's own that a retarget replaces is removed, adding to the mod or not", RetargetRemovesReplacedFile),
        ("A retarget that would write nothing is refused instead of removing the source race's animation", RetargetWritingNothingIsRefused),
        ("Retarget hands the mod's skeletons over and names the source once", RetargetHandsOverSkeletons),
        ("The load table finds whose file a race loads", LoadTableResolves),
        ("A broken load table is refused, and the plan says so", LoadTableUnreadable),
        ("A race that borrows gets its copy in the file it loads, built for that file's race", RetargetGoesWhereTheRaceLoads),
        ("Races sharing a file get one copy, and the note names who else plays it", RetargetSharedFile),
        ("A race borrowing the source's file needs no copy, and that file stays", RetargetBorrowsTheSource),
        ("The mod's own file at a borrowed path stays unless that race was chosen", RetargetKeepsTheModsLenderFile),
        ("A swap retargeted on the way goes where each race loads the destination", SwapRetargetGoesWhereTheRaceLoads),
        ("A borrowing race follows the lender's slot group, or holds the file itself", SlotGroupsFollowTheLender),
        ("An expression group holds a borrowing race's copy once, at the file it loads", ExpressionGroupGoesWhereTheRaceLoads),
        ("A plain swap goes where the race loads the destination, as it is", SwapGoesWhereTheRaceLoads),
        ("A race's own file at a destination wins over one that borrows it, in any order", SwapLenderWins),
        ("A plain swap into slot groups goes where each race loads the slot", SwapSlotGroupsGoWhereTheRaceLoads),
        ("Races that played the file at the source get it where they play the destination", SwapFollowersGoAlong),
        ("Every version's group takes the races that played it along, leaving other races their own", VersionGroupsTakeFollowersAlong),
        ("A group per version takes the races that played it along in the same option", GroupPerVersionTakesFollowersAlong),
        ("A mod laid out a group per version gets the emotes as options of its own groups", GroupPerVersionExtendsItsGroups),
        ("Versions in several groups become options, laid out either way, for one emote as for several", VersionsInSeveralGroups),
        ("A group per version takes every part of a version for the source emote, so its group goes", GroupPerVersionTakesEveryPart),
        ("A version's options keep what its timeline plays from its own option", GroupPerVersionKeepsCompanions),
        ("Every version is offered for two options, a group per version first where the mod is laid out so", EveryVersionDefaults),
        .. PerMode("A group per emote brings each version's effects along", VersionGroupsBringCompanions),
        .. PerMode("An emote choice brings the chosen version's effects along", EmoteChoiceBringsCompanions),
        .. PerMode("A group per version brings its version's effects along", GroupPerVersionBringsCompanions),
        .. PerMode("Slot groups bring each race's sounds along", SlotGroupsBringCompanions),
        .. PerMode("A group that switches a version's sound off still does", CompanionsLeaveASwitchAlone),
        .. PerMode("Another dance with its own sound at the same path is no switch", ADanceBesideIsNoSwitch),
        ("A sound an animation that stays still plays is not taken from it", SoundsStayForWhatElsePlaysThem),
        ("A race that plays another option's sound keeps it", ASoundStaysForTheOtherRace),
        .. PerMode("An option of the dance's own group still mutes it", AnOptionBesideMutesTheDance),
        ("A sound reached through another container's effect stays", ASoundBehindAnEffectStays),
        ("A sound reached through a swap to a game effect stays", ASoundBehindASwapStays),
        .. PerMode("An option that mutes the dance and its effect still does", AnEffectBesideTheMuteIsNoDance),
        .. PerMode("A choice of songs for one animation stays a choice", CompanionsOfASharedAnimationStay),
        ("A new mod keeps the group whose sound another version plays", NewModKeepsAGroupStillNeeded),
        ("An expression attached in place leaves other animations of the same file alone", ExpressionLeavesASharedFileAlone),
        ("A version only followers got stays in its option, and followers alone write nothing", FollowersDoNotTakeAVersionAway),
        ("Followers leave a file the mod has in any container alone", FollowersKeepTheModsOwnFiles),
        ("A version without a race's own file lets the followers keep that file", FollowersKeepAFileOtherVersionsHold),
        ("Followers in an option leave another race's own animation of Default alone", FollowersLeaveOtherContainersAlone),
        ("A race chosen without a file for the slot groups plays Default's, not another option's", ChosenVersionFallsBackToDefault),
        ("A group that also chooses other emotes keeps its name", MixedGroupKeepsItsName),
        ("One file for several races is written and copied once", SharedSourceIsWrittenOnce),
        .. PerMode("A version keeps Default's sound where another version has its own", DefaultSoundBesideAnotherVersions),
        ("An expression group brings the chosen version's sound along", ExpressionGroupBringsCompanions),
        ("A new mod numbers a group only while another keeps its name", NewModNumbersOnlyTakenNames),
        ("A race's slot group holds a borrowed file the lender's group does not", SlotGroupsHoldWhatTheLenderLacks),
        ("A file that cannot be saved while it is rebuilt fails alone", RetargetSaveFailureStaysWithItsFile),
        .. Branches,
    ];

    private const string Loop3 = "chara/human/c0101/animation/a0001/bt_common/emote/pose03_loop.pap";
    private const string Start3 = "chara/human/c0101/animation/a0001/bt_common/emote/pose03_start.pap";
    private const string Loop5 = "chara/human/c0101/animation/a0001/bt_common/emote/pose05_loop.pap";
    private const string Start5 = "chara/human/c0101/animation/a0001/bt_common/emote/pose05_start.pap";
    private const string Idle0 = "chara/human/c0101/animation/a0001/bt_common/resident/idle.pap";

    // ── Files ───────────────────────────────────────────────────────────────

    private static void PapRoundTrip()
    {
        var bytes = BuildPap([("cbem_pose03_1lp", 0)], model: 101, havokSize: 21);
        var pap = new PapFile(bytes);
        Assert.Equal((ushort)101, pap.ModelId);
        Assert.Equal(1, pap.Entries.Length);
        Assert.Equal("cbem_pose03_1lp", pap.Entries[0].Name);
        Assert.True(pap.Entries[0].IsBody);

        var replaced = new PapFile(pap.ReplaceHavok(new byte[50]));
        Assert.True(replaced.Havok.Length - 50 is >= 0 and < 4, "The Havok section keeps only alignment padding.");
        Assert.Equal(pap.TimelineOffset % 4, replaced.TimelineOffset % 4);
        Assert.Equal(["cbem_pose03_1lp"], PapTimeline.ReadStrings(replaced.ToArray()).Select(s => s.Value));

        var retargeted = new PapFile(pap.WithModel(1101, 0));
        Assert.Equal((ushort)1101, retargeted.ModelId);
        Assert.Throws<InvalidDataException>(() => _ = new PapFile(bytes[..30]));
    }

    private static void PapRenames()
    {
        var bytes = BuildPap([("cbem_pose03_1lp", 0), ("cfxf_smile", 1)]);
        var pap = new PapFile(bytes);
        Assert.Equal(1, pap.BodyEntries.Count());
        // The flag the game sets on facial entries is set on some body animations too.
        var dogeza = BuildPap([("cbem_dogeza", 0)]);
        // The face flag, set on a body animation as the game sometimes does.
        BinaryPrimitives.WriteInt32LittleEndian(dogeza.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(dogeza.AsSpan(14)) + 36), 1);
        Assert.True(new PapFile(dogeza).Entries[0].IsBody, "the face flag alone does not make a facial animation");

        // Shorter: the timeline shrinks, keeping nothing of the old name.
        var shorter = PapTimeline.RenameMotions(new PapFile(bytes).WithEntryNames(new Dictionary<int, string> { [0] = "jmn" }),
            new Dictionary<string, string> { ["cbem_pose03_1lp"] = "jmn" });
        Assert.Equal("jmn", new PapFile(shorter).Entries[0].Name);
        Assert.Equal(["jmn", "cfxf_smile"], PapTimeline.ReadStrings(shorter).Select(s => s.Value));
        Assert.True(!Encoding.ASCII.GetString(new PapFile(shorter).Timeline(0)).Contains("pose03"), "no trace of the old name");
        Assert.Equal(new PapFile(bytes).Timeline(1), new PapFile(shorter).Timeline(1));

        // Longer: its timeline grows, the following timeline stays readable.
        var name = "cbem_pose03_much_longer_name";
        var longer = PapTimeline.RenameMotions(new PapFile(bytes).WithEntryNames(new Dictionary<int, string> { [0] = name }),
            new Dictionary<string, string> { ["cbem_pose03_1lp"] = name });
        Assert.Equal([name, "cfxf_smile"], PapTimeline.ReadStrings(longer).Select(s => s.Value));
        Assert.True(longer.Length > bytes.Length, "The longer name must grow the timeline.");
        foreach (var i in new[] { 0, 1 })
        {
            var timeline = new PapFile(longer).Timeline(i);
            Assert.Equal(timeline, TmbTimeline.Parse(timeline).ToArray());
        }

        // A timeline with an entry of unknown layout is patched in place instead.
        var unknown = Timeline("cbem_pose03_1lp");
        "C999"u8.CopyTo(unknown.AsSpan(12)); // over the TMDH header, which holds no pointer
        Assert.Throws<InvalidDataException>(() => TmbTimeline.Parse(unknown));
        var patched = PapTimeline.RenameMotions(pap.WithTimelines([unknown, pap.Timeline(1)]),
            new Dictionary<string, string> { ["cbem_pose03_1lp"] = "jmn" });
        Assert.Equal(["jmn", "cfxf_smile"], PapTimeline.ReadStrings(patched).Select(s => s.Value));

        Assert.Throws<InvalidDataException>(() => PapTimeline.RenameMotions(bytes, new Dictionary<string, string> { ["missing"] = "x" }));
        Assert.Throws<InvalidDataException>(() => new PapFile(bytes).WithEntryNames(new Dictionary<int, string> { [0] = "bad/name" }));
    }

    private static void PathsAndSlots()
    {
        Assert.True(PapPath.TryParse(Loop3, out var path));
        Assert.Equal((ushort)101, path.Race);
        Assert.Equal("a0001/bt_common/emote/pose03_loop", path.Location);
        Assert.Equal("chara/human/c1101/animation/a0001/bt_common/emote/pose03_loop.pap", path.WithRace(1101).GamePath);
        Assert.True(PapPath.TryParse("chara/human/c0101/animation/f0001/nonresident/smile.pap", out var smile) && smile.IsFacial,
            "A facial expression's pack parses, as facial.");
        Assert.True(!path.IsFacial, "Body animations are not facial.");
        Assert.Equal("resident/idle", AnimationKeys.PapKey("normal/idle"));

        Assert.True(IdleSlots.TryDescribe("emote/j_pose02_start", out var family, out var index, out var start));
        Assert.Equal("ground", family);
        Assert.Equal(2, index);
        Assert.True(start);
        Assert.True(IdleSlots.TryDescribe("resident/idle", out family, out index, out _));
        Assert.Equal(("standing", 0), (family, index));
        Assert.True(!IdleSlots.TryDescribe("emote/b_pose01_loop", out _, out _, out _), "Unknown families are not idles.");

        var existing = new HashSet<string> { "resident/idle", "emote/pose01_loop", "emote/pose01_start", "emote/pose02_loop" };
        var slots = IdleSlots.Discover(IdleSlots.GetFamily("standing")!, existing.Contains);
        Assert.Equal([0, 1, 2], slots.Select(s => s.Index));
        Assert.Equal("emote/pose01_start", slots[1].StartKey);
        Assert.Equal(null, slots[2].StartKey);

        // Lying in bed (game files of c0101, 2026-11-29): /Sleep's loop and start are the base slot.
        Assert.True(IdleSlots.TryDescribe("emote/l_pose01_loop", out family, out index, out start));
        Assert.Equal(("lying", 1, false), (family, index, start));
        Assert.True(IdleSlots.TryDescribe("emote/bed_liedown_start", out family, out index, out start));
        Assert.Equal(("lying", 0, true), (family, index, start));
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/emote/bed_liedown_loop"));
        var lying = new HashSet<string> { "emote/bed_liedown_loop", "emote/bed_liedown_start", "emote/l_pose01_loop",
            "emote/l_pose01_start", "emote/l_pose02_loop", "emote/l_pose02_start" };
        slots = IdleSlots.Discover(IdleSlots.GetFamily("lying")!, lying.Contains);
        Assert.Equal([0, 1, 2], slots.Select(s => s.Index));
        Assert.Equal("emote/bed_liedown_start", slots[0].StartKey);
        Assert.Equal("emote/l_pose02_start", slots[2].StartKey);
        Assert.Equal(null, IdleSlots.Discover(IdleSlots.GetFamily("chair")!, new HashSet<string> { "emote/sit" }.Contains)[0].StartKey);
    }

    private static void EmoteKinds()
    {
        Assert.True(EmoteGroups.IsDance("emote/dance01"), "A key under emote/dance is a dance.");
        Assert.True(EmoteGroups.IsDance("emote_sp/sp44"), "Little Ladies' Dance is listed by key.");
        Assert.True(EmoteGroups.IsDance("emote_sp/sp10_loop"), "A cheer is listed by key.");
        Assert.True(!EmoteGroups.IsDance("emote/sit"), "Sitting is no dance.");
        Assert.True(!EmoteGroups.IsDance("emote/pose01_loop"), "A Change Pose idle is no dance.");
        Assert.True(!EmoteGroups.IsDance(string.Empty), "No main timeline is no dance.");

        // A looping dance, a one-shot dance, a looping emote and a one-shot emote, in that order.
        (bool Dance, bool Loops)[] emotes = [(true, true), (true, false), (false, true), (false, false)];
        bool[] Kept(EmoteFilter filter) => [.. emotes.Select(e => EmoteGroups.Matches(filter, e.Dance, e.Loops))];
        Assert.Equal([true, true, true, true], Kept(EmoteFilter.All));
        Assert.Equal([true, true, false, false], Kept(EmoteFilter.Dances));
        Assert.Equal([false, false, true, true], Kept(EmoteFilter.Others));
        Assert.Equal([true, false, true, false], Kept(EmoteFilter.Looping));
        Assert.Equal([false, true, false, true], Kept(EmoteFilter.OneShot));
    }

    // ── Retarget math ───────────────────────────────────────────────────────

    private static SkeletonDescription Chain(string name, float length, params string[] bones)
    {
        var list = ImmutableArray.CreateBuilder<SkeletonBone>();
        for (var i = 0; i < bones.Length; i++)
            list.Add(new SkeletonBone(bones[i], (short)(i - 1),
                BoneTransform.Identity with { Position = i == 0 ? Vector3.Zero : new Vector3(0, length, 0) }));
        return new SkeletonDescription(name, list.ToImmutable(), [], [], []);
    }

    private static void RetargetRestAndScale()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_sebo");
        var target = Chain("tgt", 0.5f, "n_root", "j_kosi", "j_sebo");
        var retarget = new SkeletonRetarget(source, target, [], []);

        var rest = retarget.Map(source.Bones.Select(b => b.Reference).ToArray());
        for (var i = 0; i < rest.Length; i++) Assert.True(rest[i].Near(target.Bones[i].Reference, 1e-5f), $"Bone {i} left its rest pose.");

        // The waist moves up by 0.2 on a 1.0 bone: on a 0.5 bone that is 0.1.
        var pose = source.Bones.Select(b => b.Reference).ToArray();
        pose[1] = pose[1] with { Position = new Vector3(0, 1.2f, 0) };
        var mapped = retarget.Map(pose);
        Assert.True(Vector3.Distance(mapped[1].Position, new Vector3(0, 0.6f, 0)) < 1e-4f, $"Got {mapped[1].Position}.");
        Assert.Equal(0, retarget.DroppedBones.Count);
    }

    private static void RetargetRotationAndDroppedBones()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_extra", "j_sebo");
        var target = Chain("tgt", 1f, "n_root", "j_kosi", "j_sebo");
        var retarget = new SkeletonRetarget(source, target, [], []);
        Assert.Equal([0, 1, -1, 2], retarget.BoneMap);
        Assert.Equal([(short)0, (short)2], retarget.MapTracks([0, 2, 3]));

        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        var pose = source.Bones.Select(b => b.Reference).ToArray();
        pose[1] = pose[1] with { Rotation = turn };
        pose[2] = pose[2] with { Rotation = turn };
        var mapped = retarget.Map(pose);
        Assert.True(Math.Abs(Quaternion.Dot(mapped[1].Rotation, turn)) > 0.9999f, "The waist rotation must transfer.");
        // The dropped bone's rotation is carried by its child, measured from the shared ancestor.
        var expected = Quaternion.Normalize(turn);
        Assert.True(Math.Abs(Quaternion.Dot(mapped[2].Rotation, expected)) > 0.9999f, "The dropped bone's rotation must be folded in.");
        Assert.Equal(["j_extra"], retarget.DroppedBones);

        var encoded = SkeletonRetarget.Encode(mapped[1], target.Bones[1].Reference, 2);
        Assert.True(Vector3.Distance(encoded.Position, Vector3.Zero) < 1e-5f, "Additive translation is relative to the reference.");
        Assert.Throws<InvalidDataException>(() => SkeletonRetarget.Encode(mapped[1], target.Bones[1].Reference, 5));
    }

    private static float Degrees(Quaternion a, Quaternion b) =>
        2 * MathF.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / MathF.PI;

    /// <summary>
    /// A dropped bone stretched along one axis above a turned child: composed as 4x4 matrices that is a shear, which
    /// threw "Retargeting would need shear" (Booty Jiggle's loop, 2026-11-30). Havok composes it without shear; the
    /// child keeps its model-space turn and scale.
    /// </summary>
    private static void RetargetUnevenScaleFold()
    {
        var source = Chain("src", 1f, "n_root", "j_kosi", "j_extra", "j_sebo");
        var target = Chain("tgt", 1f, "n_root", "j_kosi", "j_sebo");
        var pose = source.Bones.Select(b => b.Reference).ToArray();
        pose[2] = pose[2] with { Scale = new Vector3(1, 2, 1) };
        pose[3] = pose[3] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f) };
        var sourceModel = PoseMath.ModelSpace(source, pose);
        foreach (var converts in new[] { false, true })
        {
            var mapped = new SkeletonRetarget(source, target, [], [], null, converts).Map(pose);
            var model = PoseMath.ModelSpace(target, mapped);
            Assert.True(Degrees(model[2].Rotation, sourceModel[3].Rotation) < .01f &&
                        Vector3.Distance(model[2].Scale, sourceModel[3].Scale) < 1e-5f,
                $"The folded child keeps its model turn and scale (convert {converts}: {model[2].Rotation} {model[2].Scale}).");
        }
    }

    // Instant Edit's RaceConversionFixture (f0de8cf7), tolerances unchanged.
    private static readonly Quaternion Tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 7 * MathF.PI / 180);
    private const float Ratio = .93f;

    private static void RetargetRaceConversion()
    {
        var turn = Quaternion.CreateFromYawPitchRoll(.4f, .2f, -.3f);
        var value = new BoneTransform(new(.3f, .5f, -.1f), turn, Vector3.One);
        var (sourceRest, targetRest) = (new BoneTransform(new(0, .4f, 0), Quaternion.Identity, Vector3.One), new BoneTransform(new(0, .3f, 0), Tilt, Vector3.One));
        var converted = SkeletonRetarget.Convert(value, sourceRest, targetRest);
        Assert.True(converted.Rotation == value.Rotation && Vector3.Distance(converted.Position, new(.225f, .375f, -.075f)) < 1e-6f,
            "A race conversion copies the rotation and maps the translation by the rests' lengths, as the game converts a borrowed clip.");
    }

    /// <summary>A leg rig built from model-space rests: the source's, or the other race's (shorter, its hips, thigh, ankle and toe tilted).</summary>
    private static SkeletonDescription Rig(bool other)
    {
        (string Name, int Parent, Vector3 Position, Quaternion Rotation)[] bones =
        [
            ("n_root", -1, Vector3.Zero, Quaternion.Identity),
            ("n_hara", 0, new(0, 1, 0), Quaternion.Identity),
            ("j_kosi", 1, new(0, 1, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_a_l", 2, new(.1f, .95f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_b_l", 3, new(.1f, .52f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_c_l", 4, new(.1f, .5f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_d_l", 5, new(.1f, .09f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_e_l", 6, new(.1f, .015f, .12f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)),
            ("j_asi_a_r", 2, new(-.1f, .95f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_b_r", 8, new(-.1f, .52f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_c_r", 9, new(-.1f, .5f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_d_r", 10, new(-.1f, .09f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2)),
            ("j_asi_e_r", 11, new(-.1f, .015f, .12f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)),
        ];
        var tilted = new HashSet<string> { "j_kosi", "j_asi_a_l", "j_asi_a_r", "j_asi_d_l", "j_asi_d_r", "j_asi_e_l", "j_asi_e_r" };
        var model = bones.Select(b => new BoneTransform(other ? b.Position * Ratio : b.Position,
            other && tilted.Contains(b.Name) ? Quaternion.Normalize(Tilt * b.Rotation) : b.Rotation, Vector3.One)).ToArray();
        var description = new SkeletonDescription(other ? "other" : "source",
            [.. bones.Select(b => new SkeletonBone(b.Name, (short)b.Parent, BoneTransform.Identity))], [], [], []);
        var local = model.Select((m, i) => bones[i].Parent < 0 ? m : PoseMath.Relative(model[bones[i].Parent], m)).ToArray();
        return description with { Bones = [.. description.Bones.Select((b, i) => b with { Reference = local[i] })] };
    }

    /// <summary>
    /// A pose on <paramref name="rig"/>: the hips <paramref name="drop"/> lower and turned <paramref name="yaw"/> degrees on n_hara, each
    /// foot brought back to its rest spot turned with the body and held flat, the left one lifted by <paramref name="lift"/>.
    /// </summary>
    private static BoneTransform[] Pose(SkeletonDescription rig, float drop, float yaw, float lift = 0, float tip = 0)
    {
        var index = PoseMath.Index(rig);
        var local = rig.Bones.Select(b => b.Reference).ToArray();
        var rest = PoseMath.ModelSpace(rig, local);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
        local[index["n_hara"]] = new(local[index["n_hara"]].Position - new Vector3(0, drop, 0), turn, Vector3.One);
        var model = PoseMath.ModelSpace(rig, local);
        foreach (var side in new[] { "l", "r" })
        {
            var foot = "j_asi_d_" + side;
            var chain = PinChains.Leg(rig, index, foot)!;
            var spot = Vector3.Transform(rest[index[foot]].Position, turn) + (side == "l" ? new Vector3(0, lift, 0) : Vector3.Zero);
            PinSolver.Reach(rig, local, model, chain, spot, PinSolver.Rest(rig, index, chain));
            var tipped = side == "l" ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, tip * MathF.PI / 180) : Quaternion.Identity;
            PinSolver.HoldTurn(rig, local, model, index[foot], Quaternion.Normalize(turn * tipped * rest[index[foot]].Rotation));
            PinSolver.HoldTurn(rig, local, model, index["j_asi_e_" + side], Quaternion.Normalize(turn * rest[index["j_asi_e_" + side]].Rotation));
        }
        return local;
    }

    private static void RetargetRaceFeet()
    {
        var (source, other) = (Rig(false), Rig(true));
        var convert = new SkeletonRetarget(source, other, [], [], null, convertsRace: true);
        var restModel = PoseMath.ModelSpace(other, other.Bones.Select(b => b.Reference).ToArray());
        var index = PoseMath.Index(other);
        var sourceIndex = PoseMath.Index(source);
        foreach (var yaw in new[] { 0f, 170f })
        {
            var pose = Pose(source, .04f, yaw);
            var model = PoseMath.ModelSpace(other, convert.Map(pose));
            var sourceModel = PoseMath.ModelSpace(source, pose);
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
            var worst = new[] { "l", "r" }.Max(side =>
            {
                var (toe, ankle) = (index["j_asi_e_" + side], index["j_asi_d_" + side]);
                return Math.Max(Math.Abs(model[toe].Position.Y - restModel[toe].Position.Y),
                    Vector2.Distance(new(model[ankle].Position.X, model[ankle].Position.Z),
                        new(sourceModel[ankle].Position.X * Ratio, sourceModel[ankle].Position.Z * Ratio)));
            });
            var flat = new[] { "l", "r" }.Max(side => Degrees(model[index["j_asi_d_" + side]].Rotation, turn * restModel[index["j_asi_d_" + side]].Rotation));
            Assert.True(worst < .001f && flat < .1f,
                $"A standing pose rebuilt for another race keeps its feet flat on the floor where the source's stand, the body turned {yaw:0} degrees " +
                $"(worst {worst * 1000:0.00} mm, {flat:0.00} degrees).");
        }
        var raised = Pose(source, .04f, 0, lift: .3f);
        var mapped = convert.Map(raised);
        var copied = new[] { "j_asi_a_l", "j_asi_b_l", "j_asi_d_l", "j_asi_e_l" }.Max(bone =>
            Degrees(mapped[index[bone]].Rotation, raised[sourceIndex[bone]].Rotation));
        var right = PoseMath.ModelSpace(other, mapped)[index["j_asi_e_r"]].Position.Y - restModel[index["j_asi_e_r"]].Position.Y;
        Assert.True(copied < .01f && Math.Abs(right) < .001f, "A foot lifted off the floor keeps the copied rotations while the other stays planted.");
        var still = new SkeletonRetarget(source, other, [], [], [2], convertsRace: true).Map([.. source.Bones.Select(b => b.Reference)]);
        // The calf link (5): untracked, and the feet's planting doesn't turn it.
        Assert.True(Degrees(still[2].Rotation, source.Bones[2].Reference.Rotation) < .01f && Degrees(still[5].Rotation, other.Bones[5].Reference.Rotation) < .01f &&
                    Degrees(source.Bones[2].Reference.Rotation, other.Bones[2].Reference.Rotation) > 6,
            "A tracked bone at the source's rest keeps that rotation, as the game copies it; an untracked one sits at the target's rest.");
        var kneeling = Pose(source, .04f, 0, tip: 60);
        var kept = convert.Map(kneeling);
        Assert.True(new[] { "j_asi_a_l", "j_asi_b_l", "j_asi_d_l" }.Max(bone => Degrees(kept[index[bone]].Rotation, kneeling[sourceIndex[bone]].Rotation)) < .01f,
            "A foot tipped well off flat on the floor (kneeling, sitting on the heels) keeps the copied rotations.");
    }

    /// <summary>
    /// An upper-body emote tracks no leg bone. One off the target's rest becomes a track of the rebuilt file, which would hold
    /// a standing leg pose over whatever the legs are doing.
    /// </summary>
    private static void RetargetUntrackedLegs()
    {
        var (source, other) = (Rig(false), Rig(true));
        var rest = source.Bones.Select(b => b.Reference).ToArray();
        void AtRest(BoneTransform[] pose, IEnumerable<int> bones, string what)
        {
            foreach (var i in bones)
                Assert.True(pose[i].Near(other.Bones[i].Reference, 1e-6f),
                    $"{what}: {other.Bones[i].Name} is {Degrees(pose[i].Rotation, other.Bones[i].Reference.Rotation):0.00} degrees off the target's rest.");
        }

        AtRest(new SkeletonRetarget(source, other, [], [], [2], convertsRace: true).Map(rest), Enumerable.Range(3, 10), "No leg tracked");
        // The left thigh, shin, foot and toe tracked: that foot is planted, its calf link and the right leg stay at rest.
        var pose = Pose(source, .04f, 0);
        for (var i = 8; i < pose.Length; i++) pose[i] = rest[i];
        var left = new SkeletonRetarget(source, other, [], [], [1, 2, 3, 4, 6, 7], convertsRace: true).Map(pose);
        AtRest(left, [5, 8, 9, 10, 11, 12], "Only the left leg tracked");
        var (toe, restToe) = (PoseMath.ModelSpace(other, left)[7], PoseMath.ModelSpace(other, other.Bones.Select(b => b.Reference).ToArray())[7]);
        Assert.True(Math.Abs(toe.Position.Y - restToe.Position.Y) < .001f, "The tracked leg's foot is still planted.");
    }

    /// <summary>
    /// An additive clip (the idle's hit reaction) stores moves off the reference, not poses: with the source's rotations copied,
    /// a frame without motion turned the neck, hips and thighs by what the two races' rests differ.
    /// </summary>
    private static void RetargetAdditiveKeepsRest()
    {
        var (source, other) = (Rig(false), Rig(true));
        var turn = new BoneTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(.2f, .1f, 0), Vector3.One);
        foreach (sbyte hint in new sbyte[] { 1, 2 })
        {
            var retarget = new SkeletonRetarget(source, other, [], [], null, convertsRace: true, hint);
            var pose = source.Bones.Select(b => b.Reference).ToArray();
            var still = retarget.Map(pose);
            for (var i = 0; i < still.Length; i++)
            {
                var delta = SkeletonRetarget.Encode(still[i], other.Bones[i].Reference, hint);
                Assert.True(delta.Near(BoneTransform.Identity, 1e-4f),
                    $"Hint {hint}: {other.Bones[i].Name} without motion turns {Degrees(delta.Rotation, Quaternion.Identity):0.00} degrees.");
            }
            pose[2] = hint == 1 ? PoseMath.Compose(turn, pose[2]) : PoseMath.Compose(pose[2], turn);
            var moved = SkeletonRetarget.Encode(retarget.Map(pose)[2], other.Bones[2].Reference, hint);
            Assert.True(Math.Abs(Degrees(moved.Rotation, Quaternion.Identity) - Degrees(turn.Rotation, Quaternion.Identity)) < .05f,
                $"Hint {hint}: the clip's own turn keeps its size.");
        }
    }

    /// <summary>The game plays a deprecated-additive track (1) as delta * reference, a QS product; the encoded delta gives the pose back.</summary>
    private static void RetargetDeprecatedAdditive()
    {
        var reference = new BoneTransform(new(.1f, .5f, -.2f), Quaternion.CreateFromYawPitchRoll(.3f, -.2f, .1f), new Vector3(1, 1.1f, .9f));
        var pose = new BoneTransform(new(.3f, .4f, .1f), Quaternion.CreateFromYawPitchRoll(-.5f, .4f, .2f), new Vector3(1.2f, 1, .8f));
        var played = PoseMath.Compose(SkeletonRetarget.Encode(pose, reference, 1), reference);
        Assert.True(played.Near(pose, 1e-5f), $"Got {played}.");
    }

    // ── Planner ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Timelines taken apart and written back come out byte for byte, whether built here or
    /// taken from real animations: j_pose02 (a face and its pack) and a dance with a sound.
    /// Adding a face gives the body's track a C010 lasting as long as the body, and a pack
    /// header placed where the game keeps it.
    /// </summary>
    private static void TimelineFaceNames()
    {
        // The game plays a face from a C010; some timelines play it from a C009, and it is a face all the same.
        Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(Timeline("cfxf_smile")).Faces);
        Assert.True(!TmbTimeline.Parse(Timeline("cbem_joy")).Faces.Any(), "a body animation plays no face");

        // The game's packs sit in folders too (f0002/nonresident/emot/upset.pap).
        var timeline = TmbTimeline.Parse(Timeline("cbem_joy"));
        timeline.FacePack = "emot/upset";
        Assert.Equal("emot/upset", TmbTimeline.Parse(timeline.ToArray()).FacePack);
        foreach (var bad in new[] { "", "/upset", "emot/", "emot//upset", "../upset", "emot/../upset", "a b" })
            Assert.Throws<InvalidDataException>(() => timeline.FacePack = bad);
    }

    private static void TimelineEditing()
    {
        const string jpose02 =
            "544d4c42d700000007000000544d4448100000000100000046000300544d50500c00000090000000544d414c100000007c00000001000000" +
            "544d41431c0000000200000000000000000000006e00000001000000544d54521800000003000000540000000200000000000000" +
            "433030391800000004000000a0000000000000004600000043303130280000000500" +
            "00000a000000000000000000000000000000000000004000000000000000" +
            "0200030004000500736d696c65006362656d5f6a5f706f736530325f326c7000636678665f736d696c6500";
        const string dance =
            "544d4c422901000009000000544d44481000000001000000b4000300544d414c10000000cc00000001000000" +
            "544d41431c000000020000000000000000000000be00000003000000544d54521800000003000000a80000000100000000000000" +
            "544d54521800000004000000920000000100000000000000544d545218000000050000007c0000000100000000000000" +
            "433030391800000006000000e80100000000000066000000" +
            "433031302800000007000000e80100000000000001000000000000000000803f5f00000000000000" +
            "433036332000000008000000ffffffff0000000042000000000000000300000002000300040005000600070008006362656d5f" +
            "64616e636531395f326c7000636678665f736d696c6500736f756e642f6c6f6c6f2e73636400";
        foreach (var hex in new[] { jpose02, dance })
        {
            var real = Convert.FromHexString(hex);
            Assert.Equal(real, TmbTimeline.Parse(real).ToArray());
            Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(real).Faces);
        }
        Assert.Equal("smile", TmbTimeline.Parse(Convert.FromHexString(jpose02)).FacePack);

        var built = Timeline("cbem_joy", duration: 57);
        var timeline = TmbTimeline.Parse(built);
        Assert.Equal(built, timeline.ToArray());
        Assert.True(timeline.FacePack == null && !timeline.Faces.Any(), "a plain body animation");

        timeline.AddFace("cbem_joy", "cfxf_smile");
        timeline.FacePack = "smile";
        var edited = timeline.ToArray();
        var again = TmbTimeline.Parse(edited);
        Assert.Equal(edited, again.ToArray());
        Assert.Equal(["cbem_joy", "cfxf_smile"], again.Motions);
        Assert.Equal("smile", again.FacePack);
        // The pack header follows TMDH and its name comes first among the strings, as the game writes them.
        var text = Encoding.ASCII.GetString(edited);
        Assert.Equal("TMPP", text.Substring(28, 4));
        Assert.True(text.EndsWith("smile\0cbem_joy\0cfxf_smile\0", StringComparison.Ordinal), "strings in item order");

        // The C010: next id, on the body's track, as long as the body, time control from frame 0 to 1.
        var c010 = text.IndexOf("C010", StringComparison.Ordinal);
        Assert.Equal((short)5, BinaryPrimitives.ReadInt16LittleEndian(edited.AsSpan(c010 + 8)));
        Assert.Equal(57, BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(c010 + 12)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(c010 + 20)));
        Assert.Equal(1f, BinaryPrimitives.ReadSingleLittleEndian(edited.AsSpan(c010 + 28)));
        var track = text.IndexOf("TMTR", StringComparison.Ordinal);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(edited.AsSpan(track + 16)));

        Assert.Throws<InvalidDataException>(() => TmbTimeline.Parse(built).AddFace("cbem_other", "cfxf_smile"));

        // Entries that all point at one long id list would take many times the file's size.
        const int entries = 4, ids = 4096;
        var crafted = new byte[12 + entries * 16 + ids * 2];
        "TMLB"u8.CopyTo(crafted);
        BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(4), crafted.Length);
        BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(8), entries);
        for (var i = 0; i < entries; i++)
        {
            var at = 12 + i * 16;
            "TMAL"u8.CopyTo(crafted.AsSpan(at));
            BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(at + 4), 16);
            BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(at + 8), 12 + entries * 16 - (at + 8));
            BinaryPrimitives.WriteInt32LittleEndian(crafted.AsSpan(at + 12), ids);
        }
        Assert.Throws<InvalidDataException>(() => TmbTimeline.Parse(crafted));
    }

    /// <summary>
    /// Attaching a face only touches the timeline of the body animation the path plays: the
    /// entries and the Havok data stay exactly as they were, and nothing is added to the pack.
    /// </summary>
    private static void ExpressionAttach()
    {
        var target = BuildPap([("cbna_add_dmg_f", 0), ("cbnm_id0", 0)]);
        var notes = new List<string>();
        var smile = new FacialAnimation("cfxf_smile", "smile");

        var result = new PapFile(PapExpressions.Attach(target, smile, ["cbnm_id0"], notes));
        var before = new PapFile(target);
        Assert.Equal(before.Entries.ToArray(), result.Entries.ToArray());
        Assert.Equal(before.Havok, result.Havok);
        Assert.Equal(before.Timeline(0), result.Timeline(0));
        var face = TmbTimeline.Parse(result.Timeline(1));
        Assert.Equal(["cfxf_smile"], face.Faces);
        Assert.Equal("smile", face.FacePack);
        // Checking a pack reads every string an edit may touch, the face pack attaching names included.
        Assert.True(PapTimeline.ReadStrings(result.ToArray()).Any(s => s.Magic == "TMPP" && s.Value == "smile"),
            "reading a pack's strings includes the face pack it loads");

        // A face in the resident pack needs no pack loaded.
        var resident = new PapFile(PapExpressions.Attach(target, new FacialAnimation("cfxf_bow", null), ["cbnm_id0"], notes));
        Assert.True(TmbTimeline.Parse(resident.Timeline(1)).FacePack == null, "no pack for a resident face");

        // A moving face keeps its frames and pace, as its source plays it: here 600 frames against a
        // 40-frame body, which the notes say. A single-frame hold is stretched over the body instead.
        var panting = new FaceTiming(600, 0, 0x08000001, 0f, 600f, 0);
        notes.Clear();
        var moving = TmbTimeline.Parse(new PapFile(PapExpressions.Attach(target, new FacialAnimation("cfxf_comeon", "comeon", panting),
            ["cbnm_id0"], notes)).Timeline(1));
        Assert.Equal(panting, moving.TimingOf("cfxf_comeon"));
        Assert.True(notes.Any(n => n.Contains("starts over")), "a face longer than the body is explained");
        var held = TmbTimeline.Parse(new PapFile(PapExpressions.Attach(target,
            new FacialAnimation("cfxf_smile", "smile", new FaceTiming(3652, 0, 1, 0f, 1f, 0)), ["cbnm_id0"], notes)).Timeline(1));
        Assert.Equal(new FaceTiming(40, 0, 1, 0f, 1f, 0), held.TimingOf("cfxf_smile"));

        // An animation that already plays a face keeps it, and nothing to attach to is refused.
        Assert.Throws<InvalidDataException>(() => PapExpressions.Attach(result.ToArray(), smile, ["cbnm_id0"], notes));
        Assert.Throws<InvalidDataException>(() => PapExpressions.Attach(target, smile, ["cbem_missing"], notes));
    }

    /// <summary>
    /// A game expression is found in the race's standard face animations: the pose's own pack,
    /// which the timeline then has the game load, or the resident one. A race without face
    /// animations of its own plays its skeleton parent's.
    /// </summary>
    private static void GameExpressionDonor()
    {
        Assert.True(GameExpressions.TryPose("facial/pose/smile", out var pose) && pose == "smile", "an expression's timeline");
        Assert.True(!GameExpressions.TryPose("emote/joy", out _), "a body animation is no expression");

        var game = new FakeGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files["chara/human/c0101/animation/f0002/resident/face.pap"] =
            BuildPap([("cfxb_blink1", 1), ("cfxf_bow", 1), ("cfxf_base", 1), ("cfxl_lip_nor1", 1)]);
        Assert.Equal(new FacialAnimation("cfxf_smile", "smile"), GameExpressions.Find(101, "smile", game.ReadFile));
        Assert.Equal(new FacialAnimation("cfxf_bow", null), GameExpressions.Find(101, "bow", game.ReadFile));
        Assert.True(GameExpressions.Find(101, "wink", game.ReadFile) == null, "a pose the race does not have");
        Assert.True(GameExpressions.Find(501, "smile", game.ReadFile) == null, "a race without face animations");

        // Elezen males have no face animations of their own, so they get their skeleton parent's.
        using var mod = new TempDir();
        const string joy = "chara/human/c0501/animation/a0001/bt_common/emote/joy.pap";
        Definition(mod, $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""");
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)], model: 501));
        var request = new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
            AnimationOperation.Expression, ConversionOutputMode.InPlace, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        ushort? Parent(ushort race) => race == 501 ? 101 : null;
        var plan = new AnimationConversionPlanner(game, Parent, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var output = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write).Content!);
        Assert.Equal(new[] { "cbem_joy" }, output.Entries.Select(e => e.Name).ToArray());
        var timeline = TmbTimeline.Parse(output.Timeline(0));
        Assert.Equal(["cfxf_smile"], timeline.Faces);
        Assert.Equal("smile", timeline.FacePack);
        Assert.Equal(new FaceTiming(40, 0, 1, 0f, 1f, 0), timeline.TimingOf("cfxf_smile"));

        // An expression whose emote moves the face is played at the emote's pace.
        var emote = TmbTimeline.Parse(Timeline("cfxf_base"));
        var pace = new FaceTiming(90, 0, 1, 0f, 90f, 0);
        emote.AddFace("cfxf_base", "cfxf_smile", pace);
        game.Files["chara/action/facial/pose/smile.tmb"] = emote.ToArray();
        plan = new AnimationConversionPlanner(game, Parent, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        output = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write).Content!);
        Assert.Equal(pace, TmbTimeline.Parse(output.Timeline(0)).TimingOf("cfxf_smile"));
    }

    /// <summary>
    /// Attaching an expression for a new mod edits the file once and keeps it in every option
    /// that plays it: a new mod's options start out empty, so each has to be given it again.
    /// </summary>
    private static void ExpressionNewModKeepsEveryOption()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, """{"Files":{}}""", $$$"""
            [{"Type":"Single","Name":"Mouth","DefaultSettings":0,"Options":[
              {"Name":"Open","Files":{"{{{joy}}}":"joy.pap"}},
              {"Name":"Closed","Files":{"{{{joy}}}":"joy.pap"}}]}]
            """);
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)]));
        var game = new FakeGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);

        var request = new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
            AnimationOperation.Expression, ConversionOutputMode.NewMod, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(1, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));

        var group = plan.Result.Groups.Single(g => g.Name == "Mouth");
        foreach (var container in group.Containers)
            Assert.True(container.FileEntries().Any(e => GamePath.Normalize(e.Key) == joy),
                $"'{container.Label}' plays the edited file too");
        Assert.Equal(1, group.Containers.SelectMany(c => c.FileEntries()).Select(e => GamePath.NormalizeLocal(e.Local)).Distinct().Count());
        Assert.Equal(2, plan.Outputs.Count);
    }

    /// <summary>
    /// Adding an expression to this mod keeps the animation as it was and adds the edited one as
    /// an option group that outranks the mod's own groups: "-" plays the original, the other option
    /// the one with the face. The group holds one file per game path, so where options have their
    /// own versions, the chosen one is used.
    /// </summary>
    private static void ExpressionAddedAsGroup()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""", $$$"""
            [{"Type":"Single","Name":"Style","Priority":4,"DefaultSettings":0,"Options":[
              {"Name":"Calm","Files":{}},
              {"Name":"Wild","Files":{"{{{joy}}}":"wild.pap"}}]}]
            """);
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)]));
        mod.File("wild.pap", BuildPap([("cbem_joy", 0)], havokSize: 40));
        var game = new FakeGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);

        var request = new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
            AnimationOperation.Expression, ConversionOutputMode.AddToMod, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var planner = new AnimationConversionPlanner(game, _ => null, null);
        var plan = planner.Plan(mod.Path, request);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "several_sources" && d.IsBlocker),
            "Default and 'Wild' have their own version, and one option can hold only one");

        plan = planner.Plan(mod.Path, request with { SourceContainer = ContainerAddress.Default });
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal("joy.pap", plan.Result.Default.FileEntries().Single().Local);
        Assert.Equal("wild.pap", plan.Result.Groups[0].Containers[1].FileEntries().Single().Local);

        var group = plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName);
        Assert.Equal("Single", group.Type);
        Assert.Equal(new[] { "-", "/Smile" }, group.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal(1, Json.GetInt(group.Node["DefaultSettings"], -1));
        Assert.Equal(5, Json.GetInt(group.Node["Priority"], 0));
        Assert.Equal(0, group.Containers[0].FileEntries().Count());

        var edited = group.Containers[1].FileEntries().Single();
        Assert.Equal(joy, GamePath.Normalize(edited.Key));
        var write = plan.Files.Single(f => f.Operation == LocalFileOperation.Write);
        Assert.True(string.Equals(write.Destination, edited.Local, StringComparison.OrdinalIgnoreCase) && edited.Local != "joy.pap",
            $"the face goes into a copy of its own, not the original: {edited.Local}");
        Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(new PapFile(write.Content!).Timeline(0)).Faces);

        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
        Assert.True(File.Exists(Path.Combine(mod.Path, "joy.pap")), "the original stays for \"-\"");
    }

    /// <summary>A mod that writes its keys in another case still has the moved one removed.</summary>
    private static void SwapKeyCase()
    {
        using var mod = new TempDir();
        var shouting = "Chara/Human" + Loop3["chara/human".Length..];
        Definition(mod, $$$"""{"Files":{"{{{shouting}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        var moved = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5)));
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Loop5, Start5 }, moved.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    /// <summary>
    /// Converting in place removes the files nothing plays any more, for every conversion of a
    /// run and not only the first.
    /// </summary>
    private static void RunRemovesEveryOrphan()
    {
        const string loop7 = "chara/human/c0101/animation/a0001/bt_common/emote/pose07_loop.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap","{{{Idle0}}}":"anim\\idle.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        mod.File("anim/idle.pap", BuildPap([("cbnm_id0", 0)]));
        var game = Game();
        game.Files["chara/action/emote/pose07_loop.tmb"] = ActionTimeline("cbem_pose07_1lp");
        game.Files[loop7] = BuildPap([("cbem_pose07_1lp", 0)]);

        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        var merger = new ModPlanMerger(context);
        var slot = merger.Add("pose 3 → 5", [Location(Loop3), Location(Start3)],
            ctx => Planner(game).Plan(ctx, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5))));
        var idle = merger.Add("idle → 7", [Location(Idle0)], ctx => Planner(game).Plan(ctx,
            new AnimationConversionRequest([Location(Idle0)], AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
            {
                Variants = [new AnimationSwapVariant("Standing idle 7", ImmutableDictionary<string, string>.Empty.Add(Location(Idle0), Location(loop7)))],
            }));
        Assert.True(!slot.Rejected && !idle.Rejected, string.Join(" ", slot.Diagnostics.Concat(idle.Diagnostics).Select(d => d.Message)));
        context.RunFinalizers();

        var deleted = merger.Build().Files.Where(f => f.Operation == LocalFileOperation.Delete)
            .Select(f => f.Destination.Replace('\\', '/')).Order().ToArray();
        Assert.Equal(new[] { "anim/idle.pap", "anim/loop.pap", "anim/start.pap" }, deleted);
    }

    /// <summary>
    /// A face from another mod is played by name from the character's own face pack, so a race
    /// neither that mod nor the game has one for shows no face, and the plan says so.
    /// </summary>
    private static void ModFacePerRace()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""");
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)]));
        var game = new FakeGame();

        AnimationConversionPlan Plan(params ushort[] races) => new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path,
            new AnimationConversionRequest([PapPath.TryParse(joy, out var path) ? path.Location : ""],
                AnimationOperation.Expression, ConversionOutputMode.InPlace, "test")
            {
                Expression = new ExpressionDonor("Other mod: grin", Face: new FacialAnimation("cfxf_grin", "grin")) { PackRaces = races },
            });

        var missing = Plan(801);
        Assert.True(!missing.HasBlockers, string.Join(" ", missing.Diagnostics.Select(d => d.Message)));
        Assert.True(missing.Diagnostics.Any(d => d.Code == "expression_race_missing" && d.Message.Contains("c0101")),
            string.Join(" ", missing.Diagnostics.Select(d => d.Message)));
        Assert.True(Plan(101).Diagnostics.All(d => d.Code != "expression_race_missing"), "the mod ships the pack for the race");

        game.Files["chara/human/c0101/animation/f0002/nonresident/grin.pap"] = BuildPap([("cfxf_grin", 1)]);
        Assert.True(Plan(801).Diagnostics.All(d => d.Code != "expression_race_missing"), "the game has a face of that name");
    }

    /// <summary>
    /// A new mod made from an animation carries none of the mod's IMC groups: one changes an
    /// item's metadata even without files, and none of them is about the animation.
    /// </summary>
    private static void AnimationNewModDropsImcGroups()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""", """
            [{"Type":"Imc","Id":"33333333-3333-3333-3333-333333333333","Name":"Hood",
              "Identifier":{"PrimaryId":6001,"SecondaryId":0,"Variant":1,"ObjectType":"Equipment","EquipSlot":"Head","BodySlot":"Unknown"},
              "DefaultEntry":{"MaterialId":2,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":0,"SoundId":0},
              "Options":[{"Id":"a3333333-3333-3333-3333-333333333333","Name":"Up","AttributeMask":1}]}]
            """);
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Idle 5");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(0, result.Groups.Count);
        Assert.Equal(new[] { Loop5, Start5 }, result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    /// <summary>
    /// A facial expression mod (the pose's packs per face animation set, and the expression's
    /// timeline in each speed option) swapped to another expression: every pack moves to the
    /// new pose with its face renamed, and each option's timeline follows with its pack and face
    /// renamed, keeping its pace. Faces only swap; a pose in the shared resident pack is refused.
    /// </summary>
    private static void FaceSwap()
    {
        const string smile2 = "chara/human/c0801/animation/f0002/nonresident/smile.pap";
        const string smile3 = "chara/human/c0801/animation/f0003/nonresident/smile.pap";
        const string grin2 = "chara/human/c0801/animation/f0002/nonresident/grin.pap";
        const string grin3 = "chara/human/c0801/animation/f0003/nonresident/grin.pap";
        const string smileTmb = "chara/action/facial/pose/smile.tmb";
        const string grinTmb = "chara/action/facial/pose/grin.tmb";
        Assert.True(PapPath.TryParse(smile2, out var face) && face.IsFacial && face.Key == "smile" && face.Location == "f0002/nonresident/smile",
            "a face pack parses as facial");
        Assert.True(!PapPath.TryParse("chara/human/c0801/animation/f0002/resident/face.pap", out _), "the shared pack holds every face");

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{smile2}}}":"face\\{{{smile2.Replace("/", "\\\\")}}}","{{{smile3}}}":"face\\{{{smile3.Replace("/", "\\\\")}}}"}}""",
            $$$"""[{"Name":"Speed","Type":"Single","Options":[{"Name":"Full","Files":{"{{{smileTmb}}}":"full\\smile.tmb"}},{"Name":"Half","Files":{"{{{smileTmb}}}":"half\\smile.tmb"}},{"Name":"None"}]}]""");
        mod.File("face/" + smile2, BuildPap([("cfxf_smile", 1)], model: 801));
        mod.File("face/" + smile3, BuildPap([("cfxf_smile", 1)], model: 801));
        byte[] Speed(int duration)
        {
            var timeline = TmbTimeline.Parse(Timeline("cfxf_base"));
            timeline.AddFace("cfxf_base", "cfxf_smile", new FaceTiming(duration, 0, 0x08000001, 0f, 600f, 0));
            timeline.FacePack = "smile";
            return timeline.ToArray();
        }
        mod.File("full/smile.tmb", Speed(600));
        mod.File("half/smile.tmb", Speed(1200));

        var game = new FakeGame();
        game.Files[grin2] = BuildPap([("cfxf_grin", 1)], model: 801);
        game.Files["chara/human/c0801/animation/f0002/resident/face.pap"] = BuildPap([("cfxf_bow", 1)], model: 801);
        AnimationConversionRequest Request(ConversionOutputMode mode, string pose, string label) =>
            new([face.Location, "f0003/nonresident/smile"], AnimationOperation.Swap, mode, "test")
            {
                Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty
                    .Add(face.Location, $"f0002/nonresident/{pose}").Add("f0003/nonresident/smile", $"f0003/nonresident/{pose}"))],
            };

        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, Request(ConversionOutputMode.InPlace, "grin", "/Grin"));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        // The game has no f0003 grin of its own for this race: said, not refused.
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_game_face"), "a destination the game lacks is explained");

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal(new[] { grin2, grin3 }, files.Keys.Order().ToArray());
        foreach (var local in files.Values)
        {
            var pap = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write && GamePath.NormalizeLocal(f.Destination) == local).Content!);
            Assert.Equal(new[] { "cfxf_grin" }, pap.Entries.Select(e => e.Name).ToArray());
            Assert.Equal(["cfxf_grin"], PapTimeline.ReadStrings(pap.ToArray()).Select(s => s.Value));
        }

        var speed = plan.Result.Groups.Single();
        foreach (var (option, duration) in new[] { (0, 600), (1, 1200) })
        {
            var entry = speed.Containers[option].FileEntries().Single();
            Assert.Equal(grinTmb, GamePath.Normalize(entry.Key));
            var tmb = TmbTimeline.Parse(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                                                                GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(entry.Local)).Content!);
            Assert.Equal("grin", tmb.FacePack);
            Assert.Equal(new FaceTiming(duration, 0, 0x08000001, 0f, 600f, 0), tmb.TimingOf("cfxf_grin"));
        }
        Assert.True(!speed.Containers[2].FileEntries().Any(), "the empty option stays empty");
        // In place, the files left behind are removed.
        Assert.Equal(4, plan.Files.Count(f => f.Operation == LocalFileOperation.Delete));

        // Added to the mod, the smile stays too.
        var added = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path,
            Request(ConversionOutputMode.AddToMod, "grin", "/Grin") with { KeepOriginal = true });
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { grin2, smile2, grin3, smile3 },
            added.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        Assert.Equal(new[] { grinTmb, smileTmb },
            added.Result.Groups.Single().Containers[0].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());

        // The shared resident pack holds /Bow with every other face: it cannot be replaced alone.
        var bow = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, Request(ConversionOutputMode.InPlace, "bow", "/Bow"));
        Assert.True(bow.Diagnostics.Any(d => d.IsBlocker && d.Message.Contains("shared face pack")), "a resident pose is refused");

        // Faces are only swapped.
        var retarget = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path,
            new AnimationConversionRequest([face.Location], AnimationOperation.Retarget, ConversionOutputMode.NewMod, "test")
                { SourceRace = 801, TargetRaces = [101] });
        Assert.True(retarget.Diagnostics.Any(d => d.Code == "facial_swap_only" && d.IsBlocker), "a face is not retargeted");
    }

    /// <summary>
    /// A destination with no start animation leaves the mod's start animation nowhere to go.
    /// The warning has to say that in those terms, not in terms of pap keys and "counterparts".
    /// </summary>
    /// <summary>
    /// /Doze plays its own animation for ground sitting, chair sitting and the upper body; /Cheer
    /// plays u_cheer for all three. Doze to Cheer gives u_cheer the upper body one (and leaves the
    /// other two out); Cheer to Doze gives all three of Doze's u_cheer. One animation each pair
    /// whatever their positions.
    /// </summary>
    private static void EmotePositions()
    {
        const string root = "a0001/bt_common/emote/";
        EmotePairing.Timeline T(string key, params int[] positions) => new(root + key, [.. positions]);
        var doze = new[] { T("doze", 0), T("j_doze", 2), T("s_doze", 3), T("u_doze", 4) };
        var cheer = new[] { T("cheer", 0), T("u_cheer", 2, 3, 4) };

        var (toCheer, toCheerMore) = EmotePairing.Pair(doze, cheer);
        Assert.Equal(new[] { "doze>cheer", "u_doze>u_cheer" },
            toCheer.Select(p => $"{p.Key[root.Length..]}>{p.Value[root.Length..]}").Order(StringComparer.Ordinal).ToArray());
        Assert.True(toCheerMore.IsEmpty);

        var (toDoze, toDozeMore) = EmotePairing.Pair(cheer, doze);
        Assert.Equal(root + "j_doze", toDoze[root + "u_cheer"]);
        Assert.Equal(new[] { root + "s_doze", root + "u_doze" }, toDozeMore[root + "u_cheer"].ToArray());
        var variant = new AnimationSwapVariant("/Doze", toDoze) { AlsoTo = toDozeMore };
        Assert.Equal(new[] { "j_doze", "s_doze", "u_doze" },
            variant.Destinations(root + "u_cheer").Select(d => d[root.Length..]).ToArray());

        var (single, _) = EmotePairing.Pair([T("a", 0)], [T("b", 2)]);
        Assert.Equal(root + "b", single[root + "a"]);

        // The planner writes the animation at every destination.
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var request = new AnimationConversionRequest([Location(Loop3)], AnimationOperation.Swap, ConversionOutputMode.NewMod, "test")
        {
            Variants = [new AnimationSwapVariant("Both", ImmutableDictionary<string, string>.Empty.Add(Location(Loop3), Location(Loop5)))
                { AlsoTo = ImmutableDictionary<string, ImmutableArray<string>>.Empty.Add(Location(Loop3), [Location(Start5)]) }],
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Loop5, Start5 }, plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    private const string BoxLoop = "chara/human/c0101/animation/a0001/bt_common/emote/loop_emot14_loop.pap";
    private const string BoxStart = "chara/human/c0101/animation/a0001/bt_common/emote/loop_emot14_start.pap";

    private static string BodyLocation(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);

    private static void LoopRolesPair()
    {
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/resident/idle"));
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/emote/s_pose02_loop"));
        Assert.Equal(true, LoopRoles.IsStart("a0001/bt_common/emote/pose03_start"));
        Assert.Equal(false, LoopRoles.IsStart("a0001/bt_common/emote/swim_on_emot01_loop"));
        Assert.Equal(true, LoopRoles.IsStart("a0001/bt_common/emote_sp/sp10_start"));
        Assert.Equal(null, LoopRoles.IsStart("a0001/bt_common/emote/cheer"));
        Assert.Equal(null, LoopRoles.IsStart("f0002/nonresident/smile"));

        var idle = new[] { BodyLocation(Loop3), BodyLocation(Start3) };
        var toBox = LoopRoles.Variant("/Box", idle, BodyLocation(BoxLoop), null);
        Assert.Equal(new[] { BodyLocation(Loop3) }, toBox.Locations.Keys.ToArray());
        Assert.Equal(BodyLocation(BoxLoop), toBox.Locations[BodyLocation(Loop3)]);
        Assert.Equal("start", toBox.SourceRoles[BodyLocation(Start3)]);

        var toSlot = LoopRoles.Variant("Standing idle 5", [BodyLocation(BoxStart), BodyLocation(BoxLoop)], BodyLocation(Loop5), BodyLocation(Start5));
        Assert.Equal(BodyLocation(Loop5), toSlot.Locations[BodyLocation(BoxLoop)]);
        Assert.Equal(BodyLocation(Start5), toSlot.Locations[BodyLocation(BoxStart)]);
    }

    /// <summary>A game with /Box's loop and its timeline but, like most looped emotes, no start file.</summary>
    private static FakeGame BoxGame()
    {
        var game = Game();
        game.Files[BoxLoop] = BuildPap([("cbem_loop_emot14_1lp", 0)]);
        game.Files["chara/action/emote/loop_emot14_loop.tmb"] = ActionTimeline("cbem_loop_emot14_1lp");
        return game;
    }

    /// <summary>
    /// An idle moved to a looped emote plays as the emote's loop, renamed for it; the emote has no
    /// start, so the idle's start has nowhere to go and leaves with the rest, which is explained.
    /// </summary>
    private static void IdleToLoopedEmote()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var request = new AnimationConversionRequest([BodyLocation(Loop3), BodyLocation(Start3)], AnimationOperation.Swap,
            ConversionOutputMode.InPlace, "test")
        {
            Variants = [LoopRoles.Variant("/Box", [BodyLocation(Loop3), BodyLocation(Start3)], BodyLocation(BoxLoop), null)],
        };

        var plan = Planner(BoxGame()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { BoxLoop }, Keys(plan));
        var written = WrittenAt(plan, BoxLoop);
        Assert.Equal("cbem_loop_emot14_1lp", written.Entries.Single().Name);
        Assert.Equal(["cbem_loop_emot14_1lp"], PapTimeline.ReadStrings(written.ToArray()).Select(s => s.Value));
        var unpaired = plan.Diagnostics.Single(d => d.Code == "unpaired");
        Assert.True(unpaired.Message.Contains("/Box has no start animation of its own"), unpaired.Message);

        // Added to the mod, the idle stays in its slot and plays as /Box too.
        var added = Planner(BoxGame()).Plan(mod.Path, request.ForMode(ConversionOutputMode.AddToMod));
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { BoxLoop, Loop3, Start3 }.Order(StringComparer.Ordinal).ToArray(), Keys(added));
    }

    private const string ChairLoop1 = "chara/human/c0101/animation/a0001/bt_common/emote/s_pose01_loop.pap";
    private const string ChairStart1 = "chara/human/c0101/animation/a0001/bt_common/emote/s_pose01_start.pap";
    private const string ChairLoop2 = "chara/human/c0101/animation/a0001/bt_common/emote/s_pose02_loop.pap";

    /// <summary>A game with two chair sitting slots, the second without a start.</summary>
    private static FakeGame ChairGame()
    {
        var game = Game();
        game.Files[ChairLoop1] = BuildPap([("cbem_s_pose01_1lp", 0)]);
        game.Files[ChairStart1] = BuildPap([("cbem_s_pose01_1st", 0)]);
        game.Files[ChairLoop2] = BuildPap([("cbem_s_pose02_1lp", 0)]);
        game.Files["chara/action/emote/s_pose01_loop.tmb"] = ActionTimeline("cbem_s_pose01_1lp");
        game.Files["chara/action/emote/s_pose02_loop.tmb"] = ActionTimeline("cbem_s_pose02_1lp");
        return game;
    }

    /// <summary>
    /// A standing idle going to another family's slots pairs by role like a looped emote: its loop
    /// to each slot's loop, its start to a slot's start where there is one. Its own slot is no
    /// option there, so it stays or goes as the output mode says, alone or in slot groups.
    /// </summary>
    private static void IdleToOtherFamily()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        ImmutableArray<string> sources = [BodyLocation(Loop3), BodyLocation(Start3)];
        var toOne = new AnimationConversionRequest(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants = [LoopRoles.Variant("Chair sitting idle 1", sources, BodyLocation(ChairLoop1), BodyLocation(ChairStart1))],
            SlotGroupName = "Chair sitting idle",
        };
        Assert.True(!toOne.InSlotGroups, "one slot of another family is a move");
        Assert.True(!toOne.ForMode(ConversionOutputMode.AddToMod).InSlotGroups, "its own slot is no option, even added to the mod");

        var moved = Planner(ChairGame()).Plan(mod.Path, toOne);
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { ChairLoop1, ChairStart1 }.Order(StringComparer.Ordinal).ToArray(), Keys(moved));
        Assert.Equal("cbem_s_pose01_1lp", WrittenAt(moved, ChairLoop1).Entries.Single().Name);
        Assert.Equal("cbem_s_pose01_1st", WrittenAt(moved, ChairStart1).Entries.Single().Name);

        var added = Planner(ChairGame()).Plan(mod.Path, toOne.ForMode(ConversionOutputMode.AddToMod));
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { ChairLoop1, ChairStart1, Loop3, Start3 }.Order(StringComparer.Ordinal).ToArray(), Keys(added));

        var toTwo = toOne with
        {
            Variants = [.. toOne.Variants, LoopRoles.Variant("Chair sitting idle 2", sources, BodyLocation(ChairLoop2), null)],
        };
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = Planner(ChairGame()).Plan(mod.Path, toTwo.ForMode(mode));
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            var options = SlotOptions(plan.Result.Groups.Single());
            Assert.Equal(new[] { "-", "Chair sitting idle 1", "Chair sitting idle 2" }, options.Keys.ToArray());
            Assert.Equal(new[] { ChairLoop2 }, options["Chair sitting idle 2"].Keys.ToArray());
            Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { Loop3, Start3 } : [], Keys(plan));
        }
    }

    /// <summary>
    /// A looped emote ticked in two slots gets a group per race with an option per slot, its loop
    /// and start each going to the slot's. It has no own slot among the options, so its own files
    /// are not taken into the groups: adding to the mod keeps them where they are, converting in
    /// place moves them, and a new mod holds only the groups.
    /// </summary>
    private static void LoopedEmoteToSlotGroups()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{BoxLoop}}}":"anim\\loop.pap","{{{BoxStart}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        var request = new AnimationConversionRequest(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants =
            [
                LoopRoles.Variant("Standing idle 3", sources, BodyLocation(Loop3), BodyLocation(Start3)),
                LoopRoles.Variant("Standing idle 5", sources, BodyLocation(Loop5), BodyLocation(Start5)),
            ],
            SlotGroupName = "Standing idle",
        };
        Assert.True(request.InSlotGroups, "two slots make slot groups");

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var plan = Planner(BoxGame()).Plan(mod.Path, request.ForMode(mode));
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            var options = SlotOptions(plan.Result.Groups.Single());
            Assert.Equal(new[] { "-", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
            Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(), options["Standing idle 5"].Keys.Order().ToArray());
            string Played(string local) => new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                GamePath.NormalizeLocal(f.Destination) == local).Content!).Entries.Single().Name;
            Assert.Equal("cbem_pose05_1lp", Played(options["Standing idle 5"][Loop5]));
            Assert.Equal("cbem_pose03_1st", Played(options["Standing idle 3"][Start3]));
            Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { BoxLoop, BoxStart } : [], Keys(plan));
        }
    }

    /// <summary>
    /// Plain swaps of one animation to different emotes, planned together, become one swap whose
    /// destinations are the options of one group; anything else about them that differs,
    /// another kind of conversion, slot groups or a face keeps them apart.
    /// </summary>
    private static void SwapsToSeveralEmotesBecomeAChoice()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
            };
        var toThree = Swap("/Three", Loop3, Start3);
        var toFive = Swap("/Five", Loop5, Start5);
        var face = new AnimationConversionRequest(["f0002/nonresident/smile"], AnimationOperation.Swap, ConversionOutputMode.InPlace, "face")
        {
            Variants = [new AnimationSwapVariant("/Grin", ImmutableDictionary<string, string>.Empty.Add("f0002/nonresident/smile", "f0002/nonresident/grin"))],
        };
        var retarget = new AnimationConversionRequest(sources, AnimationOperation.Retarget, ConversionOutputMode.InPlace, "retarget");
        string Groups(params AnimationConversionRequest?[] requests)
            => string.Join(" ", AnimationSwapChoices.Group(requests, ConversionOutputMode.InPlace).Select(g => string.Join(",", g)));

        Assert.Equal("0,2 1", Groups(toThree, null, toFive));
        Assert.Equal("0,2 1", Groups(toThree, toThree with { Description = "again" }, toFive));
        Assert.Equal("0 1", Groups(toThree, toFive with { Expression = new ExpressionDonor("/Smile", "smile") }));
        Assert.Equal("0 1", Groups(toThree, toFive with { TargetRaces = [201] }));
        Assert.Equal("0 1", Groups(toThree, toFive with { SlotGroupName = "Standing idle" }));
        Assert.Equal("0 1", Groups(toThree, retarget));
        Assert.Equal("0 1", Groups(face, face with { Description = "face 2" }));
        Assert.Equal("0,1", Groups(toThree, toFive with { SourceContainer = new ContainerAddress(0, 1) }));
        Assert.Equal("0 1", Groups(toThree with { SourceContainer = new ContainerAddress(0, 2) }, toFive with { SourceContainer = new ContainerAddress(0, 1) }));

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{BoxLoop}}}":"anim\\loop.pap","{{{BoxStart}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var request = AnimationSwapChoices.Combine([toThree, toFive], mode, "/Box");
            Assert.True(request.InSlotGroups, "two emotes make a choice");
            var plan = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            var group = plan.Result.Groups.Single();
            Assert.Equal("Single", Json.GetString(group.Node["Type"]));
            Assert.Equal("/Box", group.Name);
            Assert.Equal("Choose the emote this animation plays as. Created by Universal Mod Converter.", Json.GetString(group.Node["Description"]));
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Three", "/Five" }, options.Keys.ToArray());
            Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(), options["/Five"].Keys.Order().ToArray());
            Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { BoxLoop, BoxStart } : [], Keys(plan));
        }
    }

    /// <summary>
    /// A mod whose options each hold their own version of an emote, swapped to several emotes with
    /// every version: each emote gets a group of its own with "-" and an option per version, named
    /// after its option. A version that cannot be renamed is left out with a warning. Converting in
    /// place or adding to the mod, the versions stay in their group, named after its emote, which
    /// still plays each of them.
    /// </summary>
    private static void EveryVersionBecomesAnOptionPerEmote()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
            };
        var toThree = Swap("/Three", Loop3, Start3);
        var toFive = Swap("/Five", Loop5, Start5);
        string Groups(params AnimationConversionRequest?[] requests)
            => string.Join(" ", AnimationSwapChoices.Group(requests, ConversionOutputMode.InPlace).Select(g => string.Join(",", g)));
        Assert.Equal("0,1", Groups(toThree, toFive));
        Assert.Equal("0,1", Groups(toThree, toFive with { EveryVersion = false }));
        Assert.Equal("0 1", Groups(toThree, toFive with { EveryVersion = false, SourceContainer = new ContainerAddress(0, 1) }));

        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dances","Options":[
              {"Name":"Off"},
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Dances\\Sway\\loop.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Dances\\Spin\\loop.pap"}},
              {"Name":"Broken","Files":{"{{{BoxLoop}}}":"Dances\\Broken\\loop.pap"}}]}]
            """);
        mod.File("Dances/Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Dances/Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("Dances/Broken/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 1)]));

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var request = AnimationSwapChoices.Combine([toThree, toFive], mode, "/Box");
            Assert.True(request.EveryVersion, "every version carries over");
            var plan = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_skipped" && d.Message.Contains("Broken")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Code)));

            var dances = plan.Result.Groups.SingleOrDefault(g => g.Name == "/Box");
            var created = plan.Result.Groups.Where(g => g != dances).ToList();
            Assert.Equal(new[] { "/Three", "/Five" }, created.Select(g => g.Name).ToArray());
            // The group the versions came from sorts among the new ones.
            Assert.Equal(dances == null ? new[] { "/Three", "/Five" } : ["/Box", "/Three", "/Five"],
                plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in created)
            {
                Assert.Equal("Single", group.Type);
                Assert.Equal($"Choose the version played as {group.Name}. Created by Universal Mod Converter.", Json.GetString(group.Node["Description"]));
                var options = SlotOptions(group);
                Assert.Equal(new[] { "-", "Sway", "Spin" }, options.Keys.ToArray());
                var loop = group.Name.StartsWith("/Three") ? Loop3 : Loop5;
                Assert.Equal(new[] { loop }, options["Sway"].Keys.ToArray());
                Assert.True(options["Sway"][loop] != options["Spin"][loop], "each version keeps a file of its own");
                var written = plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                    GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(options["Spin"][loop]));
                Assert.Equal(loop == Loop3 ? "cbem_pose03_1lp" : "cbem_pose05_1lp", new PapFile(written.Content!).Entries.Single().Name);
            }

            // The group the versions came from, where it stays, is named after its emote and starts with "-".
            Assert.True(plan.Result.Groups.All(g => g.Name != "Dances"), "the source group is renamed or gone");
            var left = dances?.Containers.Where(c => !c.IsEmpty).Select(c => Json.GetString(c.Node["Name"])).ToArray() ?? [];
            if (mode == ConversionOutputMode.NewMod)
                Assert.True(dances == null, "a new mod holds only the new groups");
            else
                Assert.Equal(new[] { "Sway", "Spin", "Broken" }, left); // the source emote still plays every version
            if (mode == ConversionOutputMode.InPlace)
                Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no version's file goes");
            if (dances != null)
            {
                Assert.Equal(new[] { "-", "Off", "Sway", "Spin", "Broken" }, dances.Options.Select(o => Json.GetString(o["Name"])).ToArray());
                Assert.Equal(1, Json.GetInt(dances.Node["DefaultSettings"], 0));
                Assert.Equal("Choose the version played as /Box. Created by Universal Mod Converter.", Json.GetString(dances.Node["Description"]));
            }
        }

        // One emote alone gets its group too, and two emotes sharing a file leave it to the first.
        var alone = Planner(BoxGame()).Plan(mod.Path, toThree.ForMode(ConversionOutputMode.AddToMod));
        Assert.True(!alone.HasBlockers, string.Join(" ", alone.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "/Box", "/Three" }, alone.Result.Groups.Select(g => g.Name).ToArray());
        var alias = Swap("/Alias", Loop3, Start3);
        var shared = Planner(BoxGame()).Plan(mod.Path, AnimationSwapChoices.Combine([toThree, alias], ConversionOutputMode.AddToMod, "/Box"));
        Assert.True(!shared.HasBlockers, string.Join(" ", shared.Diagnostics.Select(d => d.Message)));
        Assert.True(shared.Result.Groups.All(g => !g.Name.StartsWith("/Alias")), "the second group would fight the first over the file");
        Assert.True(shared.Diagnostics.Any(d => d.Code == "shared_destination"), string.Join(" ", shared.Diagnostics.Select(d => d.Code)));
        Assert.True(shared.Diagnostics.Any(d => d.Code == "version_copies"), "the plan says how much it writes");
    }

    /// <summary><see cref="BoxGame"/> with Midlander females too: /Box, /Three and /Five for both races.</summary>
    private static FakeGame TwoRaceBoxGame()
    {
        var game = BoxGame();
        foreach (var path in new[] { BoxLoop, Loop3, Start3, Loop5, Start5 })
            game.Files[Female(path)] = game.Files[path];
        return game;
    }

    private static string Female(string path) => path.Replace("/c0101/", "/c0201/");

    /// <summary>
    /// Every version as an option, a group per version: each version gets one single-select group
    /// for every race, named after its option, with "-", an option for /Box that plays the version as
    /// it is, and an option per emote, all at one priority above the mod's others. Sway's Midlander
    /// female has no start, so Default's fills in; Spin has no Midlander female at all, so its group
    /// plays only the male's. Broken cannot be renamed, so its group plays it only as /Box.
    /// Converting in place, every version leaves the source group, which goes; adding to the mod
    /// keeps it as it is, unrenamed.
    /// </summary>
    private static void EveryVersionGetsAGroupOfEmotes()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        var toThree = Swap("/Three", Loop3, Start3);
        var toFive = Swap("/Five", Loop5, Start5);
        string Groups(params AnimationConversionRequest?[] requests)
            => string.Join(" ", AnimationSwapChoices.Group(requests, ConversionOutputMode.InPlace).Select(g => string.Join(",", g)));
        Assert.Equal("0,1", Groups(toThree, toFive));
        Assert.Equal("0 1", Groups(toThree, toFive with { GroupPerVersion = false }));
        Assert.Equal("0,1", Groups(toThree, toFive with { EveryVersion = false, GroupPerVersion = false }));
        Assert.True(AnimationSwapChoices.Combine([toFive with { EveryVersion = false, GroupPerVersion = false }, toThree],
            ConversionOutputMode.InPlace, "/Box").GroupPerVersion, "the layout carries over");
        Assert.True(!AnimationSwapChoices.Combine([toThree with { EveryVersion = false }], ConversionOutputMode.InPlace, "/Box").GroupPerVersion,
            "only every version has a layout");

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Female(BoxStart)}}}":"Default\\start.pap"}}""", $$$"""
            [{"Type":"Single","Name":"Dances","Priority":3,"Options":[
              {"Name":"Off"},
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Dances\\Sway\\loop.pap","{{{Female(BoxLoop)}}}":"Dances\\Sway\\female.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Dances\\Spin\\loop.pap"}},
              {"Name":"Broken","Files":{"{{{BoxLoop}}}":"Dances\\Broken\\loop.pap"}}]}]
            """);
        mod.File("Default/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        mod.File("Dances/Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Dances/Sway/female.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 20));
        mod.File("Dances/Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("Dances/Broken/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 1)]));

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            var request = AnimationSwapChoices.Combine([toThree, toFive], mode, "/Box");
            Assert.True(request is { EveryVersion: true, GroupPerVersion: true }, "the layout carries over");
            var plan = Planner(TwoRaceBoxGame()).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_skipped" && d.Message.Contains("Broken")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Code)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_groups" && d.Message.Contains("lower in the list")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Code)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_copies"), "the plan says how much it writes");

            var created = plan.Result.Groups.Where(g => g.Name is "Sway" or "Spin" or "Broken").ToList();
            Assert.Equal(new[] { "Sway", "Spin", "Broken" }, created.Select(g => g.Name).ToArray());
            var priority = Json.GetInt(created[0].Node["Priority"], 0);
            Assert.True(created.All(g => Json.GetInt(g.Node["Priority"], 0) == priority), "the version groups share one priority");
            Assert.True(plan.Result.Groups.Except(created).All(g => Json.GetInt(g.Node["Priority"], 0) < priority),
                $"{mode}: the version groups outrank the mod's others");
            foreach (var group in created)
            {
                Assert.Equal("Single", group.Type);
                Assert.Equal(0, Json.GetInt(group.Node["DefaultSettings"], -1));
                Assert.True(Json.GetString(group.Node["Description"])!.StartsWith("Choose the emote "), Json.GetString(group.Node["Description"]) ?? "");
                Assert.Equal(group.Name == "Broken" ? new[] { "-", "/Box" } : ["-", "/Box", "/Three", "/Five"], SlotOptions(group).Keys.ToArray());
            }
            var sway = SlotOptions(created[0]);
            var spin = SlotOptions(created[1]);
            // The option for /Box plays each version as it is, at its own game paths, Default's start filling in.
            string Kept(string local) => mode == ConversionOutputMode.NewMod
                ? GamePath.NormalizeLocal(plan.Files.Single(f => f.Operation == LocalFileOperation.Copy &&
                                                                 GamePath.NormalizeLocal(f.Destination) == local).Source!)
                : local;
            Assert.Equal(new[] { BoxLoop, Female(BoxLoop), Female(BoxStart) }.Order().ToArray(), sway["/Box"].Keys.Order().ToArray());
            Assert.Equal(@"dances\sway\loop.pap", Kept(sway["/Box"][BoxLoop]));
            Assert.Equal(@"dances\sway\female.pap", Kept(sway["/Box"][Female(BoxLoop)]));
            Assert.Equal(@"default\start.pap", Kept(sway["/Box"][Female(BoxStart)]));
            Assert.Equal(new[] { BoxLoop }, spin["/Box"].Keys.ToArray());
            Assert.Equal(@"dances\broken\loop.pap", Kept(SlotOptions(created[2])["/Box"][BoxLoop]));
            // One option spans every race the version has, Default filling in the Midlander female's start.
            Assert.Equal(new[] { Loop3, Female(Loop3), Female(Start3) }.Order().ToArray(), sway["/Three"].Keys.Order().ToArray());
            Assert.Equal(new[] { Loop5, Female(Loop5), Female(Start5) }.Order().ToArray(), sway["/Five"].Keys.Order().ToArray());
            Assert.True(sway["/Three"][Loop3] != sway["/Three"][Female(Loop3)], "each race keeps a file of its own");
            var start = plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                GamePath.NormalizeLocal(f.Destination) == sway["/Five"][Female(Start5)]);
            Assert.Equal("cbem_pose05_1st", new PapFile(start.Content!).Entries.Single().Name);
            // Spin has no Midlander female: its group plays the male's alone.
            Assert.Equal(new[] { Loop3 }, spin["/Three"].Keys.ToArray());
            Assert.Equal(new[] { Loop5 }, spin["/Five"].Keys.ToArray());
            Assert.True(sway["/Three"][Loop3] != spin["/Three"][Loop3], "each version keeps a file of its own");

            // The group the versions came from: kept as it is added to the mod, gone in place, nothing lost.
            Assert.True(plan.Result.Groups.All(g => g.Name != "/Box"), "the source group is never named as a choice");
            var dances = plan.Result.Groups.SingleOrDefault(g => g.Name == "Dances");
            if (mode == ConversionOutputMode.AddToMod)
            {
                Assert.Equal(new[] { "Sway", "Spin", "Broken" },
                    dances!.Containers.Where(c => !c.IsEmpty).Select(c => Json.GetString(c.Node["Name"])).ToArray());
                Assert.Equal(new[] { "Off", "Sway", "Spin", "Broken" }, dances.Options.Select(o => Json.GetString(o["Name"])).ToArray());
                Assert.Equal(new[] { Female(BoxStart) }, Keys(plan));
            }
            else
            {
                Assert.True(dances == null, $"{mode}: every version left the source group");
                Assert.Equal(Array.Empty<string>(), Keys(plan)); // Default's start went into Sway's group
            }
            if (mode == ConversionOutputMode.NewMod)
                Assert.Equal(0, AnimationConversionVerifierIssues(mod, plan)); // the kept files are carried over
            if (mode == ConversionOutputMode.InPlace)
            {
                Assert.True(plan.Changes.Any(c => c.Category == "Group" && c.Scope == "Dances" && c.To.StartsWith("removed")),
                    "the plan says the group goes");
                Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "every version's file is still played");
            }
        }

        // Every version placed, converting in place: the source group goes.
        using var whole = new TempDir();
        Definition(whole, "{}", $$$"""
            [{"Type":"Single","Name":"Dances","Options":[
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Sway\\loop.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Spin\\loop.pap"}}]}]
            """);
        whole.File("Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        whole.File("Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        var moved = Planner(TwoRaceBoxGame()).Plan(whole.Path, AnimationSwapChoices.Combine([toThree, toFive], ConversionOutputMode.InPlace, "/Box"));
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Sway", "Spin" }, moved.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(moved.Changes.Any(c => c.Category == "Group" && c.To.StartsWith("removed")), "the plan says the group goes");

        // One emote alone gets a group per version too.
        var alone = Planner(TwoRaceBoxGame()).Plan(mod.Path, toThree.ForMode(ConversionOutputMode.AddToMod));
        Assert.True(!alone.HasBlockers, string.Join(" ", alone.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "-", "/Box", "/Three" }, SlotOptions(alone.Result.Groups.Single(g => g.Name == "Sway")).Keys.ToArray());

        // Two emotes that load the same file are two options of one group: both keep it.
        var alias = Swap("/Alias", Loop3, Start3);
        var shared = Planner(TwoRaceBoxGame()).Plan(mod.Path, AnimationSwapChoices.Combine([toThree, alias], ConversionOutputMode.AddToMod, "/Box"));
        Assert.True(!shared.HasBlockers, string.Join(" ", shared.Diagnostics.Select(d => d.Message)));
        Assert.True(!shared.Diagnostics.Any(d => d.Code == "shared_destination"), string.Join(" ", shared.Diagnostics.Select(d => d.Code)));
        var both = SlotOptions(shared.Result.Groups.Single(g => g.Name == "Sway"));
        Assert.Equal(new[] { "-", "/Box", "/Three", "/Alias" }, both.Keys.ToArray());
        Assert.Equal(both["/Three"][Loop3], both["/Alias"][Loop3]);
    }

    /// <summary>
    /// A group per version takes the races that played the cheer along, in the same option. Green
    /// has a Midlander female cheer of its own, whose dance request plays the Miqo'te female's file:
    /// in Green that file is the Midlander female's; Blue has none, so the followers get it there.
    /// </summary>
    private static void GroupPerVersionTakesFollowersAlong()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer201 = Pap(201, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, "{}", CheersGroup(cheer, second: cheer201));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Green/second.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with
        {
            EveryVersion = true,
            GroupPerVersion = true,
        };
        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var green = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Green"));
        var blue = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Blue"));
        Assert.Equal(new[] { "-", "test", "Bee's Knees" }, green.Keys.ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), green["Bee's Knees"].Keys.Order().ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), blue["Bee's Knees"].Keys.Order().ToArray());
        PapFile At(string local) => new(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == local).Content!);
        Assert.Equal((ushort)201, At(green["Bee's Knees"][miqote]).ModelId);
        Assert.Equal(blue["Bee's Knees"][midlander], blue["Bee's Knees"][miqote]);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file"), "told");
        Assert.True(!plan.Diagnostics.Any(d => d.Message.Contains(" group there")), "no race group to follow in this layout");
    }

    /// <summary>
    /// Each dance in a single-select group of its own, as a group per version leaves a mod: "-", the
    /// dance as /Box and as /Seven, 80s choosing /Seven, Arcadia /Box. Swapped to /Three and /Five
    /// with a group per version, adding to the mod or in place, no group is added: each takes /Three
    /// and /Five as options in name order among its own, which keep their order, as it keeps its
    /// priority and default option; /Box is an option there already. Collections' choices in it
    /// then no longer fit by position, so they are put back by name. An emote that is already an
    /// option there is left out, which is said. A new mod gets new groups, named apart from the
    /// dances' own; a multi-select group is not extended.
    /// </summary>
    private static void GroupPerVersionExtendsItsGroups()
    {
        const string seven = "chara/human/c0101/animation/a0001/bt_common/emote/pose07_loop.pap";
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        AnimationConversionRequest Both(ConversionOutputMode mode)
            => AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3), Swap("/Five", Loop5, Start5)], mode, "/Box");
        string Dance(string name, string type = "Single", bool three = false, int selected = 1)
            => $$$"""{"Type":"{{{type}}}","Name":"{{{name}}}","Priority":2,"DefaultSettings":{{{selected}}},"Options":[{"Name":"-"},""" +
               $$$"""{"Name":"/Box","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap"}},""" +
               $$$"""{"Name":"/Seven","Files":{"{{{seven}}}":"{{{name}}}\\seven.pap"}}""" +
               (three ? $$$""",{"Name":"/Three","Files":{"{{{seven}}}":"{{{name}}}\\three.pap"}}""" : "") + "]}";
        void Files(TempDir dir)
        {
            dir.File("80s/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
            dir.File("Arcadia/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
            foreach (var name in new[] { "80s", "Arcadia" })
            {
                dir.File($"{name}/seven.pap", BuildPap([("cbem_pose07_1lp", 0)]));
                dir.File($"{name}/three.pap", BuildPap([("cbem_pose07_1lp", 0)], havokSize: 20));
            }
        }
        string Messages(AnimationConversionPlan plan) => string.Join(" ", plan.Diagnostics.Select(d => d.Message));

        using var mod = new TempDir();
        Definition(mod, "{}", $"[{Dance("80s", selected: 2)},{Dance("Arcadia")}]");
        Files(mod);
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = Planner(BoxGame()).Plan(mod.Path, Both(mode));
            Assert.True(!plan.HasBlockers, $"{mode}: " + Messages(plan));
            Assert.Equal(new[] { "80s", "Arcadia" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in plan.Result.Groups)
            {
                Assert.Equal(2, Json.GetInt(group.Node["Priority"], 0));
                // /Five goes before 80s's choice, /Seven, which stays its default; Arcadia's /Box is before both.
                Assert.Equal(group.Name == "80s" ? 3 : 1, Json.GetInt(group.Node["DefaultSettings"], -1));
                var options = SlotOptions(group);
                Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, options.Keys.ToArray());
                Assert.Equal($@"{group.Name.ToLowerInvariant()}\box.pap", options["/Box"][BoxLoop]);
                Assert.Equal($@"{group.Name.ToLowerInvariant()}\seven.pap", options["/Seven"][seven]);
                Assert.Equal(new[] { Loop3 }, options["/Three"].Keys.ToArray());
                Assert.Equal(new[] { Loop5 }, options["/Five"].Keys.ToArray());
                Assert.Equal("cbem_pose05_1lp", new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                    GamePath.NormalizeLocal(f.Destination) == options["/Five"][Loop5]).Content!).Entries.Single().Name);
            }
            Assert.True(SlotOptions(plan.Result.Groups[0])["/Three"][Loop3] != SlotOptions(plan.Result.Groups[1])["/Three"][Loop3],
                "each dance keeps a file of its own");
            Assert.True(plan.Changes.Any(c => c is { Category: "Group", Scope: "80s" } && c.To == "2 option(s) added: /Three, /Five"),
                string.Join("; ", plan.Changes.Select(c => $"{c.Scope}: {c.To}")));
            Assert.True(!plan.Changes.Any(c => c.To.StartsWith("removed")), "no group goes");
            Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no file goes");
            Assert.True(plan.Diagnostics.Any(d => d.Code == "version_groups" && d.Message.Contains("keep their own priority")), Messages(plan));

            // A collection's choice of /Seven in 80s, kept by index, would land on /Five: it is put back by name.
            var before = ModGroupLayout.Of(PenumbraMod.Load(mod.Path));
            var after = ModGroupLayout.Of(plan.Result);
            Assert.True(!ModGroupLayout.KeepsPositions(before, after), "options inserted among the others");
            Assert.Equal("80s", ModGroupLayout.NameNow("80s", before, after));
            Assert.Equal(2, before[0].Options.ToList().IndexOf("/Seven"));
            Assert.Equal(3, after[0].Options.ToList().IndexOf("/Seven"));
        }

        // An emote that shares its animations is labelled with what it shares them with; its option takes its own name,
        // as a swap to it names one, so the /Box options are found.
        const string sharedLabel = "/Box (shared with /Boxing)";
        var sharing = Planner(BoxGame()).Plan(mod.Path, AnimationSwapChoices.Combine(
            [
                Swap("/Three", Loop3, Start3) with { Description = $"{sharedLabel} → /Three", SourceEmoteLabel = "/Box" },
                Swap("/Five", Loop5, Start5) with { Description = $"{sharedLabel} → /Five", SourceEmoteLabel = "/Box" },
            ], ConversionOutputMode.InPlace, sharedLabel));
        Assert.True(!sharing.HasBlockers, Messages(sharing));
        Assert.Equal("/Box", sharing.Request.SourceEmoteLabel);
        foreach (var group in sharing.Result.Groups)
            Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, SlotOptions(group).Keys.ToArray());

        // A new mod gets a group per dance, which takes the name of the dance's own group, as that is left out.
        var copied = Planner(BoxGame()).Plan(mod.Path, Both(ConversionOutputMode.NewMod));
        Assert.True(!copied.HasBlockers, Messages(copied));
        Assert.Equal(new[] { "80s", "Arcadia" }, copied.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var group in copied.Result.Groups)
        {
            Assert.Equal(3, Json.GetInt(group.Node["Priority"], 0));
            Assert.Equal(0, Json.GetInt(group.Node["DefaultSettings"], -1));
            Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, SlotOptions(group).Keys.ToArray());
        }

        // An emote that is already an option is left as it is.
        using var three = new TempDir();
        Definition(three, "{}", $"[{Dance("80s", three: true)},{Dance("Arcadia", three: true)}]");
        Files(three);
        var kept = Planner(BoxGame()).Plan(three.Path, Both(ConversionOutputMode.InPlace));
        Assert.True(!kept.HasBlockers, Messages(kept));
        foreach (var group in kept.Result.Groups)
        {
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, options.Keys.ToArray());
            Assert.Equal($@"{group.Name.ToLowerInvariant()}\three.pap", options["/Three"][seven]);
            Assert.Equal(new[] { Loop5 }, options["/Five"].Keys.ToArray());
        }
        Assert.True(kept.Diagnostics.Any(d => d is { Code: "options_kept", Message: "'/Three' is already an option in 2 groups; left as it is." }),
            Messages(kept));

        // A multi-select group gets a group per version instead; in place the version leaves it, the rest stays.
        using var multi = new TempDir();
        Definition(multi, "{}", $"[{Dance("80s")},{Dance("Arcadia", type: "Multi")}]");
        Files(multi);
        var mixed = Planner(BoxGame()).Plan(multi.Path, Both(ConversionOutputMode.InPlace));
        Assert.True(!mixed.HasBlockers, Messages(mixed));
        Assert.Equal(new[] { "80s", "Arcadia", "Arcadia (2)" }, mixed.Result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { "-", "/Box", "/Five", "/Seven", "/Three" }, SlotOptions(mixed.Result.Groups[0]).Keys.ToArray());
        var arcadia = SlotOptions(mixed.Result.Groups[1]);
        Assert.Equal(new[] { "-", "/Box", "/Seven" }, arcadia.Keys.ToArray());
        Assert.Equal(0, arcadia["/Box"].Count);
        var moved = SlotOptions(mixed.Result.Groups[2]);
        Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, moved.Keys.ToArray());
        Assert.Equal(@"arcadia\box.pap", moved["/Box"][BoxLoop]);
        Assert.True(mixed.Changes.Any(c => c is { Category: "Group", Scope: "Arcadia" } && c.To.StartsWith("stays as it is")),
            string.Join("; ", mixed.Changes.Select(c => $"{c.Scope}: {c.To}")));
        Assert.True(mixed.Diagnostics.Any(d => d.Code == "version_groups" &&
                                               d.Message.StartsWith("The 1 new version group has a priority above the mod's other groups, so it wins") &&
                                               d.Message.Contains("The 1 group that took the emotes as options keeps its own priority")),
            Messages(mixed));
    }

    /// <summary>
    /// Versions of /Box in two groups: "80s" holds one, "Dances" two. A group per emote names each
    /// version after its group, or after group and option where the group holds several, and the
    /// source groups stay as they are, every version in its option. A swap to one emote needs no
    /// version chosen in either layout; a group per version gives every version a new group, "80s"
    /// too, since its option is not named after /Box, and in place the source groups go.
    /// </summary>
    private static void VersionsInSeveralGroups()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start, bool perVersion)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = perVersion,
            };
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"80s","Options":[{"Name":"-"},{"Name":"Dance","Files":{"{{{BoxLoop}}}":"80s\\box.pap"}}]},
             {"Type":"Single","Name":"Dances","Options":[
               {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Sway\\box.pap"}},
               {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Spin\\box.pap"}}]}]
            """);
        mod.File("80s/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Sway/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 20));
        mod.File("Spin/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        string Messages(AnimationConversionPlan plan) => string.Join(" ", plan.Diagnostics.Select(d => d.Message));

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var request = AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3, false), Swap("/Five", Loop5, Start5, false)], mode, "/Box");
            var plan = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, $"{mode}: " + Messages(plan));
            Assert.Equal(new[] { "80s", "Dances", "/Three", "/Five" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in plan.Result.Groups.Skip(2))
                Assert.Equal(new[] { "-", "80s", "Dances: Sway", "Dances: Spin" }, SlotOptions(group).Keys.ToArray());
            Assert.Equal(@"80s\box.pap", SlotOptions(plan.Result.Groups[0])["Dance"][BoxLoop]);
            Assert.Equal(@"spin\box.pap", SlotOptions(plan.Result.Groups[1])["Spin"][BoxLoop]);
            Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no version's file goes");
        }

        // One emote alone, in either layout, without a version chosen.
        foreach (var perVersion in new[] { false, true })
        {
            var request = Swap("/Three", Loop3, Start3, perVersion).ForMode(ConversionOutputMode.InPlace);
            Assert.True(request.SourceContainer == null, "no version chosen");
            var alone = Planner(BoxGame()).Plan(mod.Path, request);
            Assert.True(!alone.HasBlockers, $"{perVersion}: " + Messages(alone));
            if (!perVersion)
            {
                Assert.Equal(new[] { "80s", "Dances", "/Three" }, alone.Result.Groups.Select(g => g.Name).ToArray());
                Assert.Equal(new[] { "-", "80s", "Dances: Sway", "Dances: Spin" }, SlotOptions(alone.Result.Groups[2]).Keys.ToArray());
                continue;
            }
            // "80s" holds its version alone, but in an option named otherwise: it is no group per version, so it is not extended.
            Assert.Equal(new[] { "80s (2)", "Dances: Sway", "Dances: Spin" }, alone.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in alone.Result.Groups)
                Assert.Equal(new[] { "-", "/Box", "/Three" }, SlotOptions(group).Keys.ToArray());
            Assert.Equal(@"80s\box.pap", SlotOptions(alone.Result.Groups[0])["/Box"][BoxLoop]);
            Assert.Equal(@"sway\box.pap", SlotOptions(alone.Result.Groups[1])["/Box"][BoxLoop]);
        }
    }

    /// <summary>
    /// Sway and Spin each hold /Box's loop and start; /Three and /Five take only the loop. A group
    /// per version takes the start too, into its option for /Box, so converting in place nothing is
    /// left in the group they came from, which goes, and no file is deleted.
    /// </summary>
    private static void GroupPerVersionTakesEveryPart()
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop), BodyLocation(BoxStart)];
        AnimationConversionRequest Swap(string label, string loop)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), null)],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dances","Options":[
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"Sway\\loop.pap","{{{BoxStart}}}":"Sway\\start.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"Spin\\loop.pap","{{{BoxStart}}}":"Spin\\start.pap"}}]}]
            """);
        mod.File("Sway/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("Sway/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)]));
        mod.File("Spin/loop.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("Spin/start.pap", BuildPap([("cbem_loop_emot14_1st", 0)], havokSize: 24));
        var plan = Planner(BoxGame()).Plan(mod.Path,
            AnimationSwapChoices.Combine([Swap("/Three", Loop3), Swap("/Five", Loop5)], ConversionOutputMode.InPlace, "/Box"));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "unpaired"), "the start has nowhere to go");
        Assert.Equal(new[] { "Sway", "Spin" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var group in plan.Result.Groups)
        {
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, options.Keys.ToArray());
            Assert.Equal(new[] { BoxLoop, BoxStart }.Order().ToArray(), options["/Box"].Keys.Order().ToArray());
            Assert.Equal($@"{group.Name.ToLowerInvariant()}\start.pap", options["/Box"][BoxStart]);
            Assert.Equal(new[] { Loop3 }, options["/Three"].Keys.ToArray());
        }
        Assert.True(plan.Changes.Any(c => c is { Category: "Group", Scope: "Dances" } && c.To.StartsWith("removed")),
            string.Join("; ", plan.Changes.Select(c => $"{c.Scope}: {c.To}")));
        Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "every file is still played");
    }

    /// <summary>
    /// Each dance's /Box timeline plays a sound its option holds. Choosing a new option of a group
    /// per version must not switch it off: every option a version gets holds the sound too, at the
    /// same file. A group of its own taking the emotes keeps it in its /Box option as well; versions
    /// moving to new groups in place take it along, so their source group goes. A new mod holds the new
    /// groups alone: the dances' own would only repeat the sound.
    /// </summary>
    private static void GroupPerVersionKeepsCompanions()
    {
        const string hum = "sound/custom/dance_hum.scd";
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = true,
                GroupPerVersion = true,
            };
        AnimationConversionRequest Both(ConversionOutputMode mode)
            => AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3), Swap("/Five", Loop5, Start5)], mode, "/Box");
        string Messages(AnimationConversionPlan plan) => string.Join(" ", plan.Diagnostics.Select(d => d.Message));
        string Option(string name, string folder)
            => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{folder}}}\\box.pap","{{{hum}}}":"{{{folder}}}\\hum.scd"}}""";
        void Files(TempDir dir, params string[] folders)
        {
            foreach (var (folder, i) in folders.Select((f, i) => (f, i)))
            {
                dir.File($"{folder}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: name => Timeline(name, sound: hum)));
                dir.File($"{folder}/hum.scd", [(byte)i]);
            }
        }

        // Groups of their own, laid out a group per version.
        using var own = new TempDir();
        Definition(own, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"80s\",\"Options\":[{{\"Name\":\"-\"}},{Option("/Box", "80s")}]}}," +
                              $"{{\"Type\":\"Single\",\"Name\":\"Arcadia\",\"Options\":[{{\"Name\":\"-\"}},{Option("/Box", "Arcadia")}]}}]");
        Files(own, "80s", "Arcadia");
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = Planner(BoxGame()).Plan(own.Path, Both(mode));
            Assert.True(!plan.HasBlockers, $"{mode}: " + Messages(plan));
            Assert.Equal(new[] { "80s", "Arcadia" }, plan.Result.Groups.Select(g => g.Name).ToArray());
            foreach (var group in plan.Result.Groups)
            {
                var options = SlotOptions(group);
                Assert.Equal(new[] { "-", "/Box", "/Five", "/Three" }, options.Keys.ToArray());
                foreach (var name in new[] { "/Box", "/Three", "/Five" })
                    Assert.Equal($@"{group.Name.ToLowerInvariant()}\hum.scd", options[name][hum]);
            }
        }

        // One group of versions: in place they take the sound along to their new groups, and their group goes.
        using var shared = new TempDir();
        Definition(shared, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway", "Sway")},{Option("Spin", "Spin")}]}}]");
        Files(shared, "Sway", "Spin");
        var moved = Planner(BoxGame()).Plan(shared.Path, Both(ConversionOutputMode.InPlace));
        Assert.True(!moved.HasBlockers, Messages(moved));
        Assert.Equal(new[] { "Sway", "Spin" }, moved.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var group in moved.Result.Groups)
        {
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "/Box", "/Three", "/Five" }, options.Keys.ToArray());
            foreach (var name in new[] { "/Box", "/Three", "/Five" })
                Assert.Equal($@"{group.Name.ToLowerInvariant()}\hum.scd", options[name][hum]);
        }
        Assert.True(moved.Changes.Any(c => c is { Category: "Group", Scope: "Dances" } && c.To.StartsWith("removed")),
            string.Join("; ", moved.Changes.Select(c => $"{c.Scope}: {c.To}")));
        Assert.True(!moved.Files.Any(f => f.Operation == LocalFileOperation.Delete), "every file is still played");

        // A new mod gets the sound in the new groups, so nothing keeps the dances' own.
        var copied = Planner(BoxGame()).Plan(own.Path, Both(ConversionOutputMode.NewMod));
        Assert.True(!copied.HasBlockers, Messages(copied));
        foreach (var name in new[] { "80s", "Arcadia" })
        foreach (var (emote, option) in SourceOptions(copied, name).Where(o => o.Key != "-"))
            Assert.Equal($@"{name.ToLowerInvariant()}\hum.scd", option.GetValueOrDefault(hum) ?? $"no sound in {name} / {emote}");
        Assert.Equal(new[] { "80s", "Arcadia" }, copied.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(copied.Changes.All(c => !c.Scope.Contains("(2)")) && copied.Outputs.All(o => !o.Scope.Contains("(2)")),
            "the preview names the groups as they are");
    }

    /// <summary>One run of <paramref name="run"/> per output mode, each a test of its own.</summary>
    private static IEnumerable<(string Name, Action Run)> PerMode(string name, Action<ConversionOutputMode> run)
        => new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod }
            .Select(mode => ($"{name} ({mode})", (Action)(() => run(mode))));

    private const string Glow = "vfx/custom/dance.avfx";
    private const string GlowTexture = "vfx/custom/dance.atex";
    private const string SharedTexture = "vfx/custom/base.atex";
    private const string Tone = "sound/custom/tone.scd";

    /// <summary>
    /// "Dances" holds Sway and Spin, each with /Box and an effect of its own that its timeline plays,
    /// at the same game paths. The effect also loads a texture of Default's and a sound the unrelated
    /// group "Sound" switches.
    /// </summary>
    private static TempDir DancesWithEffects()
    {
        var mod = new TempDir();
        string Option(string name)
            => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap","{{{Glow}}}":"{{{name}}}\\dance.avfx","{{{GlowTexture}}}":"{{{name}}}\\dance.atex"}}""";
        Definition(mod, $$$"""{"Files":{"{{{SharedTexture}}}":"base.atex"}}""",
            $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}," +
            $"{{\"Type\":\"Single\",\"Name\":\"Sound\",\"Options\":[{{\"Name\":\"Off\"}},{{\"Name\":\"On\",\"Files\":{{\"{Tone}\":\"tone.scd\"}}}}]}}]");
        foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
        {
            mod.File($"{name}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: Glow)));
            mod.File($"{name}/dance.avfx", Encoding.ASCII.GetBytes($"{GlowTexture}\0{SharedTexture}\0{Tone}\0{name}"));
            mod.File($"{name}/dance.atex", [(byte)i]);
        }
        mod.File("base.atex", [3]);
        mod.File("tone.scd", [4]);
        return mod;
    }

    /// <summary>/Box to /Three and /Five, planned together.</summary>
    private static AnimationConversionRequest BoxToThreeAndFive(ConversionOutputMode mode, bool everyVersion, bool perVersion = false,
        ContainerAddress? from = null)
    {
        ImmutableArray<string> sources = [BodyLocation(BoxLoop)];
        AnimationConversionRequest Swap(string label, string loop, string start)
            => new(sources, AnimationOperation.Swap, ConversionOutputMode.InPlace, $"/Box → {label}")
            {
                Variants = [LoopRoles.Variant(label, sources, BodyLocation(loop), BodyLocation(start))],
                EveryVersion = everyVersion,
                GroupPerVersion = perVersion,
                SourceContainer = from,
            };
        return AnimationSwapChoices.Combine([Swap("/Three", Loop3, Start3), Swap("/Five", Loop5, Start5)], mode, "/Box");
    }

    /// <summary>A group's options as <see cref="SlotOptions"/> lists them, a new mod's copies as the files they are copies of.</summary>
    private static Dictionary<string, Dictionary<string, string>> SourceOptions(AnimationConversionPlan plan, string group)
        => SlotOptions(plan.Result.Groups.Single(g => g.Name == group)).ToDictionary(o => o.Key, o => o.Value.ToDictionary(e => e.Key,
            e => plan.Files.FirstOrDefault(f => f.Operation == LocalFileOperation.Copy && GamePath.NormalizeLocal(f.Destination) == e.Value)
                is { Source: { } source } ? GamePath.NormalizeLocal(source) : e.Value));

    /// <summary>The option holds the dance's own effect with its texture, and nothing of Default's or of the group "Sound".</summary>
    private static void HoldsEffects(Dictionary<string, string> option, string dance, string where)
    {
        Assert.Equal($@"{dance.ToLowerInvariant()}\dance.avfx", option.GetValueOrDefault(Glow) ?? $"no effect in {where}");
        Assert.Equal($@"{dance.ToLowerInvariant()}\dance.atex", option.GetValueOrDefault(GlowTexture) ?? $"no texture in {where}");
        Assert.True(!option.ContainsKey(SharedTexture) && !option.ContainsKey(Tone), $"{where}: what Default and \"Sound\" hold stays there");
    }

    /// <summary>
    /// What every plan of <see cref="DancesWithEffects"/> keeps: Default's texture and the group
    /// "Sound" where they were, one copy of each file, no line of the preview twice, and a mod whose
    /// every redirect leads to a file once written.
    /// </summary>
    private static void KeepsTheRest(TempDir mod, AnimationConversionPlan plan)
    {
        Assert.Equal(new[] { SharedTexture }, Keys(plan));
        Assert.Equal("tone.scd", SourceOptions(plan, "Sound")["On"][Tone]);
        WritesWhole(mod, plan);
    }

    private static void WritesWhole(TempDir mod, AnimationConversionPlan plan)
    {
        var copies = plan.Files.Where(f => f.Operation == LocalFileOperation.Copy && !f.Destination.EndsWith(".pap")).ToList();
        Assert.Equal(copies.Count, copies.Select(f => GamePath.NormalizeLocal(f.Source!)).Distinct().Count());
        Assert.Equal(plan.Changes.Count, plan.Changes.Distinct().Count());
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete || f.Destination.EndsWith(".pap")), "no sound or effect goes");

        using var output = new TempDir(create: false);
        var written = mod.Path;
        if (plan.Mode == ConversionOutputMode.NewMod) GearConversionExecutor.WriteNewMod(plan, mod.Path, written = output.Path, "Written");
        else GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(written, plan).Count);
        foreach (var container in PenumbraMod.Load(written).Containers)
        foreach (var (key, local) in container.FileEntries())
            Assert.True(File.Exists(Path.Combine(written, GamePath.ToLocal(local))), $"{container.Label}: {key} leads to {local}, which is there");
    }

    /// <summary>
    /// A group per emote: choosing Spin as /Three must play Spin's effect whatever "Dances" is on, so
    /// each version's option holds its own. "Dances" keeps its versions whole; a new mod has no such group.
    /// </summary>
    private static void VersionGroupsBringCompanions(ConversionOutputMode mode)
    {
        using var mod = DancesWithEffects();
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: true));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        foreach (var emote in new[] { "/Three", "/Five" })
        foreach (var dance in new[] { "Sway", "Spin" })
            HoldsEffects(SourceOptions(plan, emote)[dance], dance, $"{emote} / {dance}");
        Assert.Equal(mode == ConversionOutputMode.NewMod ? new[] { "/Five", "/Three", "Sound" } : ["/Box", "/Five", "/Three", "Sound"],
            plan.Result.Groups.Select(g => g.Name).Order(StringComparer.Ordinal).ToArray());
        if (mode != ConversionOutputMode.NewMod)
            foreach (var dance in new[] { "Sway", "Spin" })
            {
                HoldsEffects(SourceOptions(plan, "/Box")[dance], dance, $"/Box / {dance}");
                Assert.True(SourceOptions(plan, "/Box")[dance].ContainsKey(BoxLoop), "the source emote still plays it");
            }
        KeepsTheRest(mod, plan);
    }

    /// <summary>
    /// An emote choice made from Spin holds Spin's effect in every option. In place it leaves Spin's
    /// option with the dance; Sway's, which is left out, stays in its own. A new mod has no "Dances",
    /// which would play Sway's effect by default.
    /// </summary>
    private static void EmoteChoiceBringsCompanions(ConversionOutputMode mode)
    {
        using var mod = DancesWithEffects();
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false, from: new ContainerAddress(0, 1)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        foreach (var emote in new[] { "/Three", "/Five" }) HoldsEffects(SourceOptions(plan, "/Box")[emote], "Spin", $"/Box / {emote}");
        Assert.Equal(mode == ConversionOutputMode.NewMod ? new[] { "Sound", "/Box" } : ["Dances", "Sound", "/Box"],
            plan.Result.Groups.Select(g => g.Name).ToArray());
        if (mode != ConversionOutputMode.NewMod)
        {
            var dances = SourceOptions(plan, "Dances");
            HoldsEffects(dances["Sway"], "Sway", "Dances / Sway");
            if (mode == ConversionOutputMode.InPlace) Assert.Equal(0, dances["Spin"].Count);
            else HoldsEffects(dances["Spin"], "Spin", "Dances / Spin");
        }
        KeepsTheRest(mod, plan);
    }

    /// <summary>
    /// A group per version holds the version's effect in every option, for /Box too. Only adding to
    /// the mod leaves "Dances", with everything it had.
    /// </summary>
    private static void GroupPerVersionBringsCompanions(ConversionOutputMode mode)
    {
        using var mod = DancesWithEffects();
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: true, perVersion: true));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        foreach (var dance in new[] { "Sway", "Spin" })
        foreach (var emote in new[] { "/Box", "/Three", "/Five" })
            HoldsEffects(SourceOptions(plan, dance)[emote], dance, $"{dance} / {emote}");
        Assert.Equal(mode == ConversionOutputMode.AddToMod ? new[] { "Dances", "Sound", "Sway", "Spin" } : ["Sound", "Sway", "Spin"],
            plan.Result.Groups.Select(g => g.Name).ToArray());
        if (mode == ConversionOutputMode.AddToMod)
            foreach (var dance in new[] { "Sway", "Spin" }) HoldsEffects(SourceOptions(plan, "Dances")[dance], dance, $"Dances / {dance}");
        KeepsTheRest(mod, plan);
    }

    /// <summary>
    /// An idle into slot groups, an option per race: the Midlander male's loop and start each play a
    /// sound, the Lalafell's loop another file at the same path. Each race's options hold all of its
    /// own. The sounds leave with the idle, but for the one another animation of the option plays.
    /// </summary>
    private static void SlotGroupsBringCompanions(ConversionOutputMode mode)
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        const string loopHum = "sound/custom/idle_loop.scd";
        const string startHum = "sound/custom/idle_start.scd";
        var lala3 = Loop3.Replace("c0101", "c1101");
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Races","Options":[
              {"Name":"Hyur","Files":{"{{{Loop3}}}":"hyur\\loop.pap","{{{Start3}}}":"hyur\\start.pap","{{{joy}}}":"hyur\\joy.pap",
                                      "{{{loopHum}}}":"hyur\\loop.scd","{{{startHum}}}":"hyur\\start.scd"}},
              {"Name":"Lalafell","Files":{"{{{lala3}}}":"lala\\loop.pap","{{{loopHum}}}":"lala\\loop.scd"}}]}]
            """);
        mod.File("hyur/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: loopHum)));
        mod.File("hyur/start.pap", BuildPap([("cbem_pose03_1st", 0)], timeline: name => Timeline(name, sound: startHum)));
        mod.File("hyur/joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: startHum)));
        mod.File("lala/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101, timeline: name => Timeline(name, sound: loopHum)));
        foreach (var (file, i) in new[] { ("hyur/loop", 1), ("hyur/start", 2), ("lala/loop", 3) }) mod.File(file + ".scd", [(byte)i]);
        var game = Game();
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop5.Replace("c0101", "c1101")] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);

        var plan = Planner(game).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace).ForMode(mode));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        string[] slotGroups = ["Standing idle (Midlander Male)", "Standing idle (Lalafell Male)"];
        Assert.Equal(mode == ConversionOutputMode.NewMod ? slotGroups : ["Races", .. slotGroups], plan.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var (slot, option) in SourceOptions(plan, slotGroups[0]).Where(o => o.Key != "-"))
        {
            Assert.Equal(@"hyur\loop.scd", option.GetValueOrDefault(loopHum) ?? $"no loop sound in {slot}");
            Assert.Equal(@"hyur\start.scd", option.GetValueOrDefault(startHum) ?? $"no start sound in {slot}");
        }
        foreach (var (slot, option) in SourceOptions(plan, slotGroups[1]).Where(o => o.Key != "-"))
        {
            Assert.Equal(@"lala\loop.scd", option.GetValueOrDefault(loopHum) ?? $"no loop sound in {slot}");
            Assert.True(!option.ContainsKey(startHum), "the Lalafell's idle has no start");
        }
        if (mode != ConversionOutputMode.NewMod)
        {
            var races = SourceOptions(plan, "Races");
            Assert.Equal(new[] { joy, startHum }, races["Hyur"].Keys.Order().ToArray());
            Assert.Equal(0, races["Lalafell"].Count);
        }
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Sound" silences the dances' own hum with a file that wins over theirs. The new groups outrank
    /// it, so their options leave the hum to it, which is said, and each dance's hum stays in its
    /// option for "Sound" to silence.
    /// </summary>
    private static void CompanionsLeaveASwitchAlone(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        foreach (var (everyVersion, perVersion) in new[] { (true, false), (false, false), (true, true) })
        {
            using var mod = new TempDir();
            string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap","{{{hum}}}":"{{{name}}}\\hum.scd"}}""";
            Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}," +
                                  $"{{\"Type\":\"Single\",\"Name\":\"Sound\",\"Options\":[{{\"Name\":\"On\"}},{{\"Name\":\"Off\",\"Files\":{{\"{hum}\":\"silent.scd\"}}}}]}}]");
            foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
            {
                mod.File($"{name}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: hum)));
                mod.File($"{name}/hum.scd", [(byte)i]);
            }
            mod.File("silent.scd", [0]);

            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion, perVersion, everyVersion ? null : new ContainerAddress(0, 1)));
            var layout = $"every version {everyVersion}, per version {perVersion}";
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.Equal("silent.scd", SourceOptions(plan, "Sound")["Off"][hum]);
            var top = ModGroupBuilder.TopPriority(plan.Result);
            foreach (var group in plan.Result.Groups.Where(g => Json.GetInt(g.Node["Priority"], 0) == top))
                Assert.True(SlotOptions(group).Values.All(o => !o.ContainsKey(hum)), $"{layout}: '{group.Name}' would keep \"Sound\" from silencing it");
            var held = plan.Result.Groups.Single(g => g.Containers.Any(c => Json.GetString(c.Node["Name"]) == "Spin") && Json.GetInt(g.Node["Priority"], 0) < top);
            Assert.Equal(@"spin\hum.scd", SourceOptions(plan, held.Name)["Spin"][hum]);
            Assert.True(plan.Diagnostics.Any(d => d.Code == "companion_switched" && d.Message.Contains("'Sound / Off'")), $"{layout}: the plan says so");
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// "Waltz", another dance of the mod, has a song of its own at the path the converted ones use.
    /// It chooses what it plays itself, not what they do, so each new option gets its dance's song.
    /// </summary>
    private static void ADanceBesideIsNoSwitch(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        foreach (var (everyVersion, perVersion) in new[] { (true, false), (false, false), (true, true) })
        {
            using var mod = new TempDir();
            string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}\\box.pap","{{{hum}}}":"{{{name}}}\\hum.scd"}}""";
            Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}," +
                                  $"{{\"Type\":\"Single\",\"Name\":\"Waltz\",\"Options\":[{{\"Name\":\"-\"}},{{\"Name\":\"On\",\"Files\":{{\"{joy}\":\"joy.pap\",\"{hum}\":\"waltz.scd\"}}}}]}}]");
            foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
            {
                mod.File($"{name}/box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: hum)));
                mod.File($"{name}/hum.scd", [(byte)i]);
            }
            mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: motion => Timeline(motion, sound: hum)));
            mod.File("waltz.scd", [3]);

            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion, perVersion, everyVersion ? null : new ContainerAddress(0, 1)));
            var layout = $"every version {everyVersion}, per version {perVersion}";
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.True(plan.Diagnostics.All(d => d.Code != "companion_switched"), $"{layout}: nothing switches the song");
            var top = ModGroupBuilder.TopPriority(plan.Result);
            var made = plan.Result.Groups.Where(g => g.Name is not ("Dances" or "Waltz") && Json.GetInt(g.Node["Priority"], 0) == top).ToList();
            Assert.True(made.Count > 0, $"{layout}: no new group");
            foreach (var group in made)
            foreach (var (name, option) in SourceOptions(plan, group.Name).Where(o => o.Key != "-"))
            {
                var dance = name is "Sway" or "Spin" ? name : group.Name is "Sway" or "Spin" ? group.Name : "Spin";
                Assert.Equal($@"{dance.ToLowerInvariant()}\hum.scd", option.GetValueOrDefault(hum) ?? $"{layout}: no song in {group.Name} / {name}");
            }
            if (mode != ConversionOutputMode.NewMod) Assert.Equal("waltz.scd", SourceOptions(plan, "Waltz")["On"][hum]);
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// An idle moves into slot groups and takes the sound it plays along. Another animation of the mod plays that sound too,
    /// and has no file for it: in Default, in another group or in an option that can be on beside it, it keeps the sound where
    /// it is; not in an option of the same single-select group, which never had it.
    /// </summary>
    private static void SoundsStayForWhatElsePlaysThem()
    {
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        const string hum = "sound/custom/idle_loop.scd";
        var joyFiles = $$$"""{"Files":{"{{{joy}}}":"joy.pap"}}""";
        var joyOption = $$$"""{"Name":"Joy","Files":{"{{{joy}}}":"joy.pap"}}""";
        var idle = $$$"""{"Name":"Idle","Files":{"{{{Loop3}}}":"loop.pap","{{{hum}}}":"hum.scd"}}""";
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        foreach (var (where, defaults, groups, stays) in new[]
                 {
                     ("Default", joyFiles, $$"""[{"Type":"Single","Name":"Idles","Options":[{{idle}}]}]""", true),
                     ("another group", "{}", $$"""[{"Type":"Single","Name":"Idles","Options":[{{idle}}]},{"Type":"Multi","Name":"More","Options":[{{joyOption}}]}]""", true),
                     ("an option beside it", "{}", $$"""[{"Type":"Multi","Name":"Idles","Options":[{{idle}},{{joyOption}}]}]""", true),
                     ("the other choice", "{}", $$"""[{"Type":"Single","Name":"Idles","Options":[{{idle}},{{joyOption}}]}]""", false),
                 })
        {
            using var mod = new TempDir();
            Definition(mod, defaults, groups);
            mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("hum.scd", [1]);
            var plan = Planner(Game()).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace).ForMode(mode));
            Assert.True(!plan.HasBlockers, $"{mode}, {where}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            var made = plan.Result.Groups.Where(g => g.Name.StartsWith("Standing idle", StringComparison.Ordinal)).ToList();
            Assert.True(made.Count > 0 && made.All(g => SourceOptions(plan, g.Name).Where(o => o.Key != "-").All(o => o.Value.ContainsKey(hum))),
                $"{mode}, {where}: the idle's options play it");
            Assert.True(SourceOptions(plan, "Idles")["Idle"].ContainsKey(hum) == stays, $"{mode}, {where}: the sound {(stays ? "stays" : "goes")}");
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// The Lalafell's idle plays the sound the Midlander's option holds. Each race's idle goes into a group of its own, and
    /// the Lalafell's has to play it with the Midlander's group off, so it stays in the option.
    /// </summary>
    private static void ASoundStaysForTheOtherRace()
    {
        const string hum = "sound/custom/idle_loop.scd";
        var lala3 = Loop3.Replace("c0101", "c1101");
        var game = Game();
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop5.Replace("c0101", "c1101")] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            using var mod = new TempDir();
            Definition(mod, "{}", $$$"""
                [{"Type":"Multi","Name":"Races","Options":[
                  {"Name":"Hyur","Files":{"{{{Loop3}}}":"hyur.pap","{{{hum}}}":"hum.scd"}},
                  {"Name":"Lalafell","Files":{"{{{lala3}}}":"lala.pap"}}]}]
                """);
            mod.File("hyur.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("lala.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101, timeline: name => Timeline(name, sound: hum)));
            mod.File("hum.scd", [1]);
            var plan = Planner(game).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace).ForMode(mode));
            Assert.True(!plan.HasBlockers, $"{mode}: " + string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.Equal("hum.scd", SourceOptions(plan, "Races")["Hyur"].GetValueOrDefault(hum) ?? $"{mode}: the sound is gone");
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// "Mute" is an option of the group the dance is in, above it. The new options leave the hum to the two, as they do to a
    /// group that switches it.
    /// </summary>
    private static void AnOptionBesideMutesTheDance(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Options","Options":[
              {"Name":"Dance","Priority":0,"Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}},
              {"Name":"Mute","Priority":1,"Files":{"{{{hum}}}":"mute.scd"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("hum.scd", [1]);
        mod.File("mute.scd", [2]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "companion_switched" && d.Message.Contains("'Options / Mute'")), "the plan says so");
        Assert.True(SourceOptions(plan, "/Box").Values.All(o => !o.ContainsKey(hum)), "the new options would play over \"Mute\"");
        Assert.Equal("hum.scd", SourceOptions(plan, "Options")["Dance"][hum]);
        Assert.Equal("mute.scd", SourceOptions(plan, "Options")["Mute"][hum]);
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// Another animation of the option stays in it and plays the option's hum through an effect that Default holds, so the hum
    /// stays too.
    /// </summary>
    private static void ASoundBehindAnEffectStays()
    {
        const string hum = "sound/custom/dance_hum.scd";
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Glow}}}":"glow.avfx"}}""", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{joy}}}":"joy.pap","{{{hum}}}":"hum.scd"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: Glow)));
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: Glow)));
        mod.File("glow.avfx", Encoding.ASCII.GetBytes($"{hum}\0"));
        mod.File("hum.scd", [1]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.InPlace, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal("hum.scd", SourceOptions(plan, "Dance")["On"].GetValueOrDefault(hum) ?? "the hum is gone");
        WritesWhole(mod, plan);
    }

    /// <summary>Joy plays an effect that its option swaps for one of the game's, and that one plays the hum of the dance beside it.</summary>
    private static void ASoundBehindASwapStays()
    {
        const string hum = "sound/custom/dance_hum.scd";
        const string joy = "chara/human/c0101/animation/a0001/bt_common/emote/joy.pap";
        const string swapped = "vfx/game/other_glow.avfx";
        var game = BoxGame();
        game.Files[swapped] = Encoding.ASCII.GetBytes($"{hum}\0");
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Multi","Name":"Dances","Options":[
              {"Name":"Box","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}},
              {"Name":"Joy","Files":{"{{{joy}}}":"joy.pap"},"FileSwaps":{"{{{Glow}}}":"{{{swapped}}}"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("joy.pap", BuildPap([("cbem_joy", 0)], timeline: name => Timeline(name, sound: Glow)));
        mod.File("hum.scd", [1]);
        var plan = Planner(game).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.InPlace, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal("hum.scd", SourceOptions(plan, "Dances")["Box"].GetValueOrDefault(hum) ?? "the hum is gone");
        WritesWhole(mod, plan);
    }

    /// <summary>"Quiet" replaces the hum and an effect that names it too, but no animation: it is a switch, not a second dance to the hum.</summary>
    private static void AnEffectBesideTheMuteIsNoDance(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}}]},
             {"Type":"Multi","Name":"Sound","Options":[{"Name":"Quiet","Files":{"{{{hum}}}":"quiet.scd","{{{Glow}}}":"dim.avfx"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("dim.avfx", Encoding.ASCII.GetBytes($"{hum}\0"));
        mod.File("hum.scd", [1]);
        mod.File("quiet.scd", [2]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false, from: new ContainerAddress(0, 0)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "companion_switched" && d.Message.Contains("'Sound / Quiet'")), "the plan says so");
        Assert.True(SourceOptions(plan, "/Box").Values.All(o => !o.ContainsKey(hum)), "the new options would play over \"Quiet\"");
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Speed" replaces only the dance and plays the hum "Dance" holds, so a new mod keeps "Dance" for
    /// it, though the option made from "Dance" holds the hum itself.
    /// </summary>
    private static void NewModKeepsAGroupStillNeeded()
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}}]},
             {"Type":"Single","Name":"Speed","Options":[{"Name":"-"},{"Name":"Fast","Files":{"{{{BoxLoop}}}":"fast.pap"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("fast.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24, timeline: name => Timeline(name, sound: hum)));
        mod.File("hum.scd", [1]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.NewMod, everyVersion: true));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Dance", "/Three", "/Five" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal("hum.scd", SourceOptions(plan, "/Three")["Dance"].GetValueOrDefault(hum) ?? "no hum");
        Assert.Equal("hum.scd", SourceOptions(plan, "Dance")["On"][hum]);
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Music" plays one dance to two songs: the options hold the same animation, so none of them is
    /// the version the emote choice was made from, and "Music" goes on choosing the song.
    /// </summary>
    private static void CompanionsOfASharedAnimationStay(ConversionOutputMode mode)
    {
        const string song = "sound/custom/song.scd";
        using var mod = new TempDir();
        string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"box.pap","{{{song}}}":"{{{name}}}.scd"}}""";
        Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Music\",\"Options\":[{Option("A")},{Option("B")}]}}]");
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: song)));
        mod.File("A.scd", [1]);
        mod.File("B.scd", [2]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: false));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(SourceOptions(plan, "/Box").Values.All(o => !o.ContainsKey(song)), "the choice would silence \"Music\"");
        Assert.Equal("a.scd", SourceOptions(plan, "Music")["A"][song]);
        Assert.Equal("b.scd", SourceOptions(plan, "Music")["B"][song]);
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// A walk mapped at two locations, and in an option: attaching a face to one of them in place must
    /// not give it to the others, so the selected keys get a copy. With every key of the file selected
    /// it is edited where it is.
    /// </summary>
    private static void ExpressionLeavesASharedFileAlone()
    {
        const string plain = "chara/human/c0101/animation/a0001/bt_common/resident/move_a.pap";
        const string sword = "chara/human/c0101/animation/a0001/bt_swd_sld/resident/move_a.pap";
        const string axe = "chara/human/c0101/animation/a0001/bt_2ax_emp/resident/move_a.pap";
        var game = Game();
        foreach (var path in new[] { plain, sword, axe }) game.Files[path] = BuildPap([("cbnm_move_a", 0)]);
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        AnimationConversionRequest Smile(params string[] paths)
            => new([.. paths.Select(BodyLocation)], AnimationOperation.Expression, ConversionOutputMode.InPlace, "test")
            {
                Expression = new ExpressionDonor("/Smile", Pose: "smile"),
            };
        void Mod(TempDir dir, string sharedAs)
        {
            Definition(dir, $$$"""{"Files":{"{{{plain}}}":"walk.pap","{{{sword}}}":"{{{sharedAs}}}"}}""",
                $$$"""[{"Type":"Single","Name":"Axe","Options":[{"Name":"On","Files":{"{{{plain}}}":"walk.pap","{{{axe}}}":"{{{sharedAs}}}"}}]}]""");
            dir.File("walk.pap", BuildPap([("cbnm_move_a", 0)]));
        }
        string At(PenumbraMod result, ContainerAddress address, string path)
            => GamePath.NormalizeLocal(result.GetContainer(address).FileEntries().Single(e => GamePath.Normalize(e.Key) == path).Local);
        string[] Faces(TempDir dir, string local) => [.. TmbTimeline.Parse(new PapFile(File.ReadAllBytes(Path.Combine(dir.Path, local))).Timeline(0)).Faces];

        using var mod = new TempDir();
        Mod(mod, sharedAs: "WALK.pap");
        var original = File.ReadAllBytes(Path.Combine(mod.Path, "walk.pap"));
        var plan = Planner(game).Plan(mod.Path, Smile(plain));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
        Assert.True(original.SequenceEqual(File.ReadAllBytes(Path.Combine(mod.Path, "walk.pap"))), "the file the other keys play stays byte for byte");
        var result = PenumbraMod.Load(mod.Path);
        var option = new ContainerAddress(0, 0);
        Assert.Equal("walk.pap", At(result, ContainerAddress.Default, sword));
        Assert.Equal("walk.pap", At(result, option, axe));
        var copy = At(result, ContainerAddress.Default, plain);
        Assert.True(copy != "walk.pap", "the selected key gets a file of its own");
        Assert.Equal(copy, At(result, option, plain));
        Assert.Equal(["cfxf_smile"], Faces(mod, copy));

        using var all = new TempDir();
        Mod(all, sharedAs: "walk.pap");
        var whole = Planner(game).Plan(all.Path, Smile(plain, sword, axe));
        Assert.True(!whole.HasBlockers, string.Join(" ", whole.Diagnostics.Select(d => d.Message)));
        Assert.Equal("walk.pap", GamePath.NormalizeLocal(whole.Files.Single().Destination));
        GearConversionExecutor.ApplyInPlace(whole, all.Path);
        Assert.Equal(["cfxf_smile"], Faces(all, "walk.pap"));
    }
    /// <summary>
    /// Every version is offered where two options of the mod at least hold the animation, of one
    /// group or several: one option beside Default (a speed choice) stays a plain swap. A group per
    /// version is the layout chosen first only where every version sits alone in a group of its own,
    /// in an option named after the emote.
    /// </summary>
    private static void EveryVersionDefaults()
    {
        Assert.True(!AnimationSwapChoices.HasVersions([ContainerAddress.Default, new ContainerAddress(0, 1)]), "one option beside Default");
        Assert.True(AnimationSwapChoices.HasVersions([new ContainerAddress(0, 1), new ContainerAddress(1, 0)]), "two options");
        Assert.True(AnimationSwapChoices.InGroupsPerVersion(
            [(ContainerAddress.Default, "Default"), (new ContainerAddress(0, 1), "80s / Ball Dance"), (new ContainerAddress(1, 1), "Arcadia / ball dance")],
            "Ball Dance"), "laid out a group per version");
        Assert.True(!AnimationSwapChoices.InGroupsPerVersion(
            [(new ContainerAddress(0, 1), "Speed / Fast"), (new ContainerAddress(1, 1), "Arcadia / Ball Dance")], "Ball Dance"),
            "an option named otherwise");
        Assert.True(!AnimationSwapChoices.InGroupsPerVersion(
            [(new ContainerAddress(0, 1), "Dances / Ball Dance"), (new ContainerAddress(0, 2), "Dances / Ball Dance 2")], "Ball Dance"),
            "versions sharing a group");
    }

    private static void UnpairedIsExplained()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap","{{{Start3}}}":"start.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("start.pap", BuildPap([("cbem_pose03_1st", 0)]));

        // Standing idle 5 as a destination with a loop but no start of its own.
        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, null)));

        var unpaired = plan.Diagnostics.SingleOrDefault(d => d.Code == "unpaired");
        Assert.True(unpaired != null, "The unmatched start animation must be reported.");
        Assert.True(unpaired!.Message.Contains("Standing idle 5 has no start animation of its own"), unpaired.Message);
        Assert.True(unpaired.Message.Contains("removed from the mod"), unpaired.Message);
        Assert.True(!unpaired.Message.Contains("counterpart"), unpaired.Message);
    }

    /// <summary>Writes a Penumbra 1.7+ meta.json holding the given DefaultData and groups.</summary>
    /// <summary>
    /// The idle's own timeline plays a sound the mod ships in an option. No game path of the
    /// conversion names it, but the moved idle still plays it, so the new mod keeps it, in its
    /// option. A sound nothing plays stays behind.
    /// </summary>
    private static void AnimationNewModKeepsTimelineFiles()
    {
        const string hum = "sound/custom/idle_hum.scd";
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap","sound/custom/other.scd":"snd\\other.scd"}}""",
            $$$"""[{"Type":"Single","Name":"Sound","Options":[{"Name":"Off"},{"Name":"On","Files":{"{{{hum}}}":"snd\\hum.scd"}}]}]""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        mod.File("snd/hum.scd", [1]);
        mod.File("snd/other.scd", [2]);

        var plan = Planner(Game()).Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Idle 5");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(new[] { Loop5, Start5 }, result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        var on = result.Groups.Single(g => g.Name == "Sound").Containers.Single(c => c.Label.EndsWith("On", StringComparison.Ordinal));
        var local = on.FileEntries().Single(e => GamePath.Normalize(e.Key) == hum).Local;
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(local))));
        var moved = result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == Loop5).Local;
        Assert.True(PapTimeline.ReadStrings(File.ReadAllBytes(Path.Combine(output.Path, GamePath.ToLocal(moved)))).Any(s => s.Value == hum),
            "the moved idle still plays the sound");
    }

    private static void Definition(TempDir mod, string defaultData, string? groups = null)
        => mod.Json("meta.json", "{\"FileVersion\":4,\"Name\":\"Idle\",\"DefaultData\":" + defaultData +
                                 (groups == null ? "" : ",\"Groups\":" + groups) + "}");

    private static void IdleSwapInPlace()
    {
        using var mod = new TempDir();
        Definition(mod,
            $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"},"FileSwaps":{},"Manipulations":[]}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var game = Game();

        var request = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5));
        var plan = Planner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);

        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Loop5, Start5 }, files.Keys.Order().ToArray());
        var loop = new PapFile(File.ReadAllBytes(Path.Combine(mod.Path, files[Loop5])));
        Assert.Equal("cbem_pose05_1lp", loop.Entries[0].Name);
        Assert.Equal(["cbem_pose05_1lp"], PapTimeline.ReadStrings(loop.ToArray()).Select(s => s.Value));
        Assert.True(!File.Exists(Path.Combine(mod.Path, "anim", "loop.pap")), "The moved source file must be removed.");
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);

        // The default idle has no start: the start leaves with the loop instead of staying behind in slot 5.
        var toIdle = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle (default)", Idle0, null));
        toIdle = toIdle with { SourceLocations = [.. toIdle.SourceLocations.Select(l => l.Replace("pose03", "pose05"))],
            Variants = [new AnimationSwapVariant("Standing idle (default)", ImmutableDictionary<string, string>.Empty
                .Add(toIdle.SourceLocations[0].Replace("pose03", "pose05"), toIdle.Variants[0].Locations.Values.Single()))] };
        plan = Planner(game).Plan(mod.Path, toIdle);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(new[] { Idle0 }, PenumbraMod.Load(mod.Path).Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
    }

    /// <summary>
    /// Converting in place, an idle goes to every slot it is given and leaves its own, unless it
    /// stays there too. A part one slot has no counterpart for still goes where there is one.
    /// </summary>
    private static void IdleSeveralSlots()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        var request = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, Start5));

        var moved = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        var files = moved.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal(new[] { Idle0, Loop5, Start5 }.Order().ToArray(), files.Keys.Order().ToArray());
        string Played(string gamePath) => new PapFile(moved.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == files[gamePath]).Content!).Entries.Single().Name;
        Assert.Equal("cbnm_id0", Played(Idle0));
        Assert.Equal("cbem_pose05_1lp", Played(Loop5));
        Assert.Equal("cbem_pose05_1st", Played(Start5));
        var unpaired = moved.Diagnostics.Single(d => d.Code == "unpaired");
        Assert.True(unpaired.Message.Contains("Standing idle (default) has no start animation of its own") &&
                    unpaired.Message.Contains("left out there"), unpaired.Message);
        Assert.Equal(new[] { "anim/loop.pap", "anim/start.pap" }, moved.Files.Where(f => f.Operation == LocalFileOperation.Delete)
            .Select(f => f.Destination.Replace('\\', '/')).Order().ToArray());

        var kept = Planner(Game()).Plan(mod.Path, request with { StaysAtSource = true });
        Assert.True(!kept.HasBlockers, string.Join(" ", kept.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Idle0, Loop3, Start3, Loop5, Start5 }.Order().ToArray(),
            kept.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        Assert.True(kept.Files.All(f => f.Operation != LocalFileOperation.Delete), "the idle stays in its own slot");
        Assert.Equal(3, kept.Files.Count(f => f.Operation == LocalFileOperation.Write));
    }

    /// <summary>
    /// A new mod holds the idle in every slot it plays in: renamed for each, and a copy where it
    /// is when it stays there too. Nothing else of the mod comes along.
    /// </summary>
    private static void IdleSeveralSlotsNewMod()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{Guid.NewGuid()}}}","Name":"Idle",
             "DefaultData":{"Files":{"{{{Loop3}}}":"anim\\loop.pap","chara/other.tex":"x.tex"} } }
            """);
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));

        var request = SlotRequest(ConversionOutputMode.NewMod, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, Start5)) with
        {
            StaysAtSource = true,
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Idle (slots)");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(0, result.Groups.Count);
        var files = result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Idle0, Loop3, Loop5 }.Order().ToArray(), files.Keys.Order().ToArray());
        string Played(string gamePath) => new PapFile(File.ReadAllBytes(Path.Combine(output.Path, files[gamePath]))).Entries.Single().Name;
        Assert.Equal("cbnm_id0", Played(Idle0));
        Assert.Equal("cbem_pose03_1lp", Played(Loop3));
        Assert.Equal("cbem_pose05_1lp", Played(Loop5));
        Assert.True(plan.Diagnostics.All(d => !d.Message.Contains("cbna_add_dmg_f")),
            "The hit reaction the game keeps beside its default idle is not worth a warning.");
        Assert.Equal(0, AnimationConversionVerifier.Verify(output.Path, plan).Count);
    }

    /// <summary>A local path laid out like the game path, as many mods do.</summary>
    private static string Mirrored(string gamePath) => GamePath.ToLocal("files/" + gamePath);

    private static void SwapLocalNames()
    {
        using var mod = new TempDir();
        var loop = Mirrored(Loop3);
        var start = Mirrored(Start3);
        Definition(mod, System.Text.Json.JsonSerializer.Serialize(new { Files = new Dictionary<string, string> { [Loop3] = loop, [Start3] = start } }));
        mod.File(loop, BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File(start, BuildPap([("cbem_pose03_1st", 0)]));

        var request = SlotRequest(ConversionOutputMode.AddToMod,
            ("Standing idle (default)", Idle0, null), ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            KeepOriginal = true,
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var written = plan.Files.Where(f => f.Operation == LocalFileOperation.Write).Select(f => f.Destination).Order().ToArray();
        Assert.Equal(new[]
        {
            Mirrored(Start5),
            Mirrored(Loop5),
            Mirrored(Idle0),
        }.Order().ToArray(), written);
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete), "The unchanged slot keeps using the source files.");
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);

        // A file named with a suffix is not laid out like its game path, but its emote\ folder
        // still becomes resident\ for the default idle.
        using var suffixed = new TempDir();
        Definition(suffixed, $$$"""{"Files":{"{{{Loop3}}}":"anim\\emote\\pose03_loop.ie72c8e8c5.pap"} }""");
        suffixed.File("anim/emote/pose03_loop.ie72c8e8c5.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        var idle = Planner(Game()).Plan(suffixed.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle (default)", Idle0, null)));
        Assert.True(!idle.HasBlockers, string.Join(" ", idle.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Path.Combine("anim", "resident", "idle.pap") },
            idle.Files.Where(f => f.Operation == LocalFileOperation.Write).Select(f => f.Destination).ToArray());
    }

    /// <summary>
    /// An idle inside an option goes to its new slots in that option, beside everything else the
    /// option holds; the group keeps its shape and IDs. Converting in place moves it there.
    /// </summary>
    private static void IdleSlotsInOption()
    {
        using var mod = new TempDir();
        Definition(mod, """{"Files":{}}""",
            $$$"""[{"Name":"Style","Type":"Single","Priority":3,"DefaultSettings":1,"Options":[{"Name":"Off"},{"Id":"keep-me","Name":"A","Files":{"{{{Loop3}}}":"a.pap","chara/other.tex":"other.tex"} } ] } ]""");
        mod.File("a.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("other.tex", [1]);
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, null)) with
        {
            KeepOriginal = true,
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));

        var style = plan.Result.Groups.Single();
        Assert.Equal(new[] { "Off", "A" }, style.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal("keep-me", Json.GetString(style.Options.ElementAt(1)["Id"]));
        Assert.Equal(0, style.Containers[0].FileEntries().Count());
        Assert.Equal(new[] { Idle0, Loop3, Loop5, "chara/other.tex" }.Order().ToArray(),
            style.Containers[1].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());

        plan = Planner(Game()).Plan(mod.Path, request with { Mode = ConversionOutputMode.InPlace, KeepOriginal = false });
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(2, plan.Result.Groups.Single().Containers.Count);
        Assert.Equal(new[] { Idle0, Loop5, "chara/other.tex" }.Order().ToArray(),
            plan.Result.Groups.Single().Containers[1].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    /// <summary>
    /// Added to the mod, the idle plays in its new slot and keeps its own, in Default or in its
    /// options; options with a version of their own each place theirs, so they still choose.
    /// </summary>
    private static void IdleSlotsKeepOriginal()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"a.pap"}}""");
        mod.File("a.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle 5", Loop5, null)) with { KeepOriginal = true };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Loop3, Loop5 }.Order().ToArray(),
            plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.True(File.Exists(Path.Combine(mod.Path, "a.pap")), "the original file stays");

        Definition(mod, """{"Files":{}}""",
            $$$"""[{"Name":"Style","Type":"Single","Options":[{"Name":"A","Files":{"{{{Loop3}}}":"a.pap"} },{"Name":"B","Files":{"{{{Loop3}}}":"b.pap"} } ] } ]""");
        mod.File("b.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24)); // told apart from a.pap by its size
        plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var style = plan.Result.Groups.Single();
        foreach (var (option, source) in new[] { (0, "a.pap"), (1, "b.pap") })
        {
            var files = style.Containers[option].FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
            Assert.Equal(source, files[Loop3]);
            var placed = plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                                                GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(files[Loop5]));
            Assert.Equal(source, placed.Source);
        }
    }

    /// <summary>
    /// Retargeting on the way, the target races get the source race's idle, rebuilt once for
    /// each, in every slot it goes to and where it stays; a race the game has no file of its own
    /// for in one of them gets none there. A new mod holds the source race's idle too unless told
    /// not to, and converting in place moves it from the source race to the target races.
    /// </summary>
    private static void IdleSlotsRetargeted()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(301)] = [3];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        static string Race(string path, ushort race) => path.Replace("c0101", $"c{race:D4}");
        // Lalafell males have both slots of their own; Highlander males only slot 5.
        game.Files[Race(Loop3, 1101)] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Race(Loop5, 1101)] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        game.Files[Race(Loop5, 301)] = BuildPap([("cbem_pose05_1lp", 0)], model: 301);
        var retargeter = new FakeRetargeter();
        ushort? Parent(ushort race) => race switch { 1201 => 1101, 1101 => 101, 101 => null, _ => 101 };
        var request = SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)) with
        {
            StaysAtSource = true,
            SourceRace = 101,
            TargetRaces = [1101, 301],
        };
        var plan = new AnimationConversionPlanner(game, Parent, retargeter).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(2, retargeter.Calls);

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal(new[] { Loop3, Loop5, Race(Loop3, 1101), Race(Loop5, 1101), Race(Loop5, 301) }.Order().ToArray(),
            files.Keys.Order().ToArray());
        Assert.Equal(@"c1101\loop.pap", files[Race(Loop3, 1101)]);
        PapFile Written(string gamePath) => new(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == files[gamePath]).Content!);
        Assert.Equal((ushort)1101, Written(Race(Loop3, 1101)).ModelId);
        Assert.Equal((ushort)1101, Written(Race(Loop5, 1101)).ModelId);
        Assert.Equal("cbem_pose05_1lp", Written(Race(Loop5, 1101)).Entries.Single().Name);
        Assert.Equal((ushort)301, Written(Race(Loop5, 301)).ModelId);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Highlander")),
            "a race without the source slot of its own gets none there, and is told");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "inherited_by" && d.Message.Contains("Lalafell Female")),
            "Lalafell female inherits the new Lalafell male files.");

        string[] Keys(AnimationConversionPlan result) => [.. result.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order()];
        var others = new[] { Race(Loop3, 1101), Race(Loop5, 1101), Race(Loop5, 301) }.Order().ToArray();
        // Left out of the new mod, the source race gets nothing, wherever the others go.
        var without = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { IncludeSourceRace = false });
        Assert.True(!without.HasBlockers, string.Join(" ", without.Diagnostics.Select(d => d.Message)));
        Assert.Equal(others, Keys(without));

        // Converting in place moves it to the target races, whatever the request says; the source file goes.
        var moved = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { Mode = ConversionOutputMode.InPlace });
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        Assert.Equal(others, Keys(moved));
        Assert.Equal(new[] { "c0101/loop.pap" },
            moved.Files.Where(f => f.Operation == LocalFileOperation.Delete).Select(f => f.Destination.Replace('\\', '/')).ToArray());

        // Added to this mod, it keeps its own and gets the new slot too, whatever the request says.
        var added = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path,
            request with { Mode = ConversionOutputMode.AddToMod, KeepOriginal = true, IncludeSourceRace = false });
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Loop3, Loop5 }.Concat(others).Order().ToArray(), Keys(added));
    }

    /// <summary>
    /// Added to this mod, an expression where the idle is goes into an option group, which holds
    /// the target races of a retarget too; they also get their rebuilt idle without the face
    /// beside the source race's, so "-" plays all of it without. Its new slots get the face.
    /// </summary>
    private static void IdleExpressionAtSource()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        var lala3 = Loop3.Replace("c0101", "c1101");
        var lala5 = Loop5.Replace("c0101", "c1101");
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[lala5] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle 5", Loop5, Start5)) with
        {
            StaysAtSource = true,
            KeepOriginal = true,
            SourceRace = 101,
            TargetRaces = [1101],
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var plan = new AnimationConversionPlanner(game, race => race == 1101 ? (ushort)101 : null, new FakeRetargeter())
            .Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        string[] Faces(string local) => [.. TmbTimeline.Parse(new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(local)).Content!).Timeline(0)).Faces];

        var files = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Loop3, Loop5, lala3, lala5 }.Order().ToArray(), files.Keys.Order().ToArray());
        Assert.Equal(@"c0101\loop.pap", files[Loop3]);
        Assert.Equal(0, Faces(files[lala3]).Length);
        Assert.Equal(["cfxf_smile"], Faces(files[Loop5]));
        Assert.Equal(["cfxf_smile"], Faces(files[lala5]));

        var group = plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName);
        Assert.Equal(0, group.Containers[0].FileEntries().Count());
        var faced = group.Containers[1].FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { Loop3, lala3 }.Order().ToArray(), faced.Keys.Order().ToArray());
        Assert.True(faced.Values.All(local => Faces(local).SequenceEqual(["cfxf_smile"])), "the group plays the face for both races");
        Assert.True(!string.Equals(GamePath.NormalizeLocal(faced[lala3]), GamePath.NormalizeLocal(files[lala3]), StringComparison.Ordinal),
            "the Lalafell idle with the face is a file of its own");
    }

    /// <summary>The slots of a slot-group request: the default idle, the idle's own slot 3 (ticked) and slot 5.</summary>
    private static AnimationConversionRequest SlotGroupRequest(ConversionOutputMode mode)
        => SlotRequest(mode, ("Standing idle (default)", Idle0, null), ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            SlotGroupName = "Standing idle",
            StaysAtSource = true,
        };

    /// <summary>
    /// Slot groups are made when the idle plays in more than one slot once converted. Its own
    /// slot counts while ticked, and always when adding to the mod, which keeps it there; one
    /// other slot alone is a plain move otherwise.
    /// </summary>
    private static void IdleSlotGroupsCountTheOwnSlot()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        // As the window asks for slot 5 alone: its own slot is among the variants, unticked.
        var toFive = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            SlotGroupName = "Standing idle",
        };
        Assert.True(!toFive.InSlotGroups, "one slot in place is a move");
        Assert.True(toFive.ForMode(ConversionOutputMode.AddToMod).InSlotGroups, "added to the mod, its own slot plays too");

        var moved = Planner(Game()).Plan(mod.Path, toFive);
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        Assert.Equal(0, moved.Result.Groups.Count);
        Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(),
            moved.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());

        var added = Planner(Game()).Plan(mod.Path, toFive.ForMode(ConversionOutputMode.AddToMod));
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        Assert.Equal(0, added.Result.Default.FileEntries().Count());
        var options = SlotOptions(added.Result.Groups.Single());
        Assert.Equal(new[] { "-", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
        Assert.Equal(@"anim\loop.pap", options["Standing idle 3"][Loop3]);

        // Two other slots in place: its own slot, unticked, is no option, and its files go.
        var elsewhere = SlotRequest(ConversionOutputMode.InPlace,
            ("Standing idle (default)", Idle0, null), ("Standing idle 3", Loop3, Start3), ("Standing idle 5", Loop5, Start5)) with
        {
            SlotGroupName = "Standing idle",
        };
        var away = Planner(Game()).Plan(mod.Path, elsewhere);
        Assert.True(!away.HasBlockers, string.Join(" ", away.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 5" }, SlotOptions(away.Result.Groups.Single()).Keys.ToArray());
        Assert.Equal(new[] { "anim/loop.pap", "anim/start.pap" }, away.Files.Where(f => f.Operation == LocalFileOperation.Delete)
            .Select(f => f.Destination.Replace('\\', '/')).Order().ToArray());
    }

    /// <summary>A slot group's options by name, each with the game paths it maps and their files.</summary>
    private static Dictionary<string, Dictionary<string, string>> SlotOptions(ModGroup group)
        => group.Containers.ToDictionary(c => Json.GetString(c.Node["Name"])!,
            c => c.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local)));

    /// <summary>
    /// Ticked in several slots, an idle moves into a single-select group with "-" and an option
    /// per slot in slot order, its own in its place, starting on "-"; its own slot reuses its
    /// unchanged files, and the mod's containers no longer play it. A part a slot has no
    /// counterpart for is left out of that option.
    /// </summary>
    private static void IdleSlotGroups()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"anim\\loop.pap","{{{Start3}}}":"anim\\start.pap","chara/other.tex":"x.tex"}}""");
        mod.File("anim/loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("anim/start.pap", BuildPap([("cbem_pose03_1st", 0)]));
        mod.File("x.tex", [1]);

        var plan = Planner(Game()).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "chara/other.tex" }, plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());

        var group = plan.Result.Groups.Single();
        Assert.Equal("Standing idle (Midlander Male)", group.Name);
        Assert.Equal("Single", group.Type);
        Assert.Equal(0, Json.GetInt(group.Node["DefaultSettings"], -1));
        var options = SlotOptions(group);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
        Assert.Equal(0, options["-"].Count);
        Assert.Equal(new[] { Idle0 }, options["Standing idle (default)"].Keys.ToArray());
        Assert.Equal(new[] { Loop3, Start3 }.Order().ToArray(), options["Standing idle 3"].Keys.Order().ToArray());
        Assert.Equal(@"anim\loop.pap", options["Standing idle 3"][Loop3]);
        Assert.Equal(new[] { Loop5, Start5 }.Order().ToArray(), options["Standing idle 5"].Keys.Order().ToArray());
        string Played(string local) => new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == local).Content!).Entries.Single().Name;
        Assert.Equal("cbnm_id0", Played(options["Standing idle (default)"][Idle0]));
        Assert.Equal("cbem_pose05_1st", Played(options["Standing idle 5"][Start5]));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "unpaired" && d.Message.Contains("left out there")),
            "the default idle has no start, so the start is left out of that option");
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete), "the idle's own files play in its own option");

        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
    }

    /// <summary>
    /// Retargeting into slot groups, every race written gets a group of its own, holding the
    /// slots the game has a file of its own for that race in; a new mod holds nothing else.
    /// </summary>
    private static void IdleSlotGroupsRetargeted()
    {
        using var mod = new TempDir();
        using var output = new TempDir(create: false);
        mod.Json("meta.json", $$$"""
            {"FileVersion":4,"Identifier":"{{{Guid.NewGuid()}}}","Name":"Idle",
             "DefaultData":{"Files":{"{{{Loop3}}}":"c0101\\loop.pap","chara/other.tex":"x.tex"} } }
            """);
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        var lala3 = Loop3.Replace("c0101", "c1101");
        var lala5 = Loop5.Replace("c0101", "c1101");
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[lala5] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        var request = SlotGroupRequest(ConversionOutputMode.NewMod) with { SourceRace = 101, TargetRaces = [1101] };

        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Idle (slots)");

        var result = PenumbraMod.Load(output.Path);
        Assert.Equal(0, result.Default.FileEntries().Count());
        Assert.Equal(new[] { "Standing idle (Midlander Male)", "Standing idle (Lalafell Male)" }, result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, SlotOptions(result.Groups[0]).Keys.ToArray());
        var lalafell = SlotOptions(result.Groups[1]);
        Assert.Equal(new[] { "-", "Standing idle 3", "Standing idle 5" }, lalafell.Keys.ToArray());
        Assert.Equal(new[] { lala3 }, lalafell["Standing idle 3"].Keys.ToArray());
        Assert.Equal(new[] { lala5 }, lalafell["Standing idle 5"].Keys.ToArray());
        Assert.True(result.Groups.All(g => Json.GetInt(g.Node["DefaultSettings"], -1) == 0), "every group starts on \"-\"");
        var rebuilt = new PapFile(File.ReadAllBytes(Path.Combine(output.Path, lalafell["Standing idle 5"][lala5])));
        Assert.Equal((ushort)1101, rebuilt.ModelId);
        Assert.Equal("cbem_pose05_1lp", rebuilt.Entries.Single().Name);
        Assert.Equal(0, AnimationConversionVerifier.Verify(output.Path, plan).Count);

        // Left out of the new mod, the source race gets no group.
        var without = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request with { IncludeSourceRace = false });
        Assert.True(!without.HasBlockers, string.Join(" ", without.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Standing idle (Lalafell Male)" }, without.Result.Groups.Select(g => g.Name).ToArray());

        // Converting in place, the source race keeps a group of its own, whatever the request says.
        var moved = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter())
            .Plan(mod.Path, request with { Mode = ConversionOutputMode.InPlace, IncludeSourceRace = false });
        Assert.True(!moved.HasBlockers, string.Join(" ", moved.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Standing idle (Midlander Male)", "Standing idle (Lalafell Male)" }, moved.Result.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(@"c0101\loop.pap", SlotOptions(moved.Result.Groups[0])["Standing idle 3"][Loop3]);
        Assert.Equal(new[] { "chara/other.tex" }, moved.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
    }

    /// <summary>
    /// Added to this mod, the idle leaves its own option for the groups all the same: its files
    /// become the option for its own slot, for its own races and the target races alike, and an
    /// expression goes into every option.
    /// </summary>
    private static void IdleSlotGroupsAdded()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        var lala3 = Loop3.Replace("c0101", "c1101");
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        var request = SlotGroupRequest(ConversionOutputMode.AddToMod) with { KeepOriginal = true, SourceRace = 101, TargetRaces = [1101] };

        var plan = new AnimationConversionPlanner(game, race => race == 1101 ? (ushort)101 : null, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(0, plan.Result.Default.FileEntries().Count());
        var midlander = plan.Result.Groups.Single(g => g.Name == "Standing idle (Midlander Male)");
        var options = SlotOptions(midlander);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, options.Keys.ToArray());
        Assert.Equal(@"c0101\loop.pap", options["Standing idle 3"][Loop3]);
        Assert.Equal(0, Json.GetInt(midlander.Node["DefaultSettings"], -1));
        var lalafell = plan.Result.Groups.Single(g => g.Name == "Standing idle (Lalafell Male)");
        Assert.Equal(new[] { "-", "Standing idle 3" }, SlotOptions(lalafell).Keys.ToArray());
        Assert.Equal(0, Json.GetInt(lalafell.Node["DefaultSettings"], -1));
        Assert.True(plan.Files.All(f => f.Operation != LocalFileOperation.Delete), "the original file plays in its own slot's option");
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        Assert.Equal(0, AnimationConversionVerifier.Verify(mod.Path, plan).Count);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");

        var faced = new AnimationConversionPlanner(game, race => race == 1101 ? (ushort)101 : null, new FakeRetargeter())
            .Plan(mod.Path, request with { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
        Assert.True(!faced.HasBlockers, string.Join(" ", faced.Diagnostics.Select(d => d.Message)));
        Assert.True(faced.Result.Groups.All(g => g.Name != AnimationConversionPlanner.ExpressionGroupName), "the options carry the face");
        var ownGroup = faced.Result.Groups.Single(g => g.Name == "Standing idle (Midlander Male)");
        var own = SlotOptions(ownGroup);
        Assert.Equal(new[] { "-", "Standing idle (default)", "Standing idle 3", "Standing idle 5" }, own.Keys.ToArray());
        Assert.Equal(0, Json.GetInt(ownGroup.Node["DefaultSettings"], -1));
        var file = faced.Files.Single(f => f.Operation == LocalFileOperation.Write &&
                                           GamePath.NormalizeLocal(f.Destination) == own["Standing idle 3"][Loop3]);
        Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(new PapFile(file.Content!).Timeline(0)).Faces);
    }

    /// <summary>
    /// One group holds one file per game path: where options of the mod each have their own
    /// version, the plan asks which one, then holds it, and says the others are left out.
    /// </summary>
    private static void IdleSlotGroupsVersions()
    {
        using var mod = new TempDir();
        Definition(mod, """{"Files":{}}""",
            $$$"""[{"Name":"Style","Type":"Single","Options":[{"Name":"A","Files":{"{{{Loop3}}}":"a.pap"} },{"Name":"B","Files":{"{{{Loop3}}}":"b.pap"} } ] } ]""");
        mod.File("a.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("b.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        var request = SlotGroupRequest(ConversionOutputMode.InPlace);

        var asks = Planner(Game()).Plan(mod.Path, request);
        Assert.True(asks.Diagnostics.Any(d => d.IsBlocker && d.Code == "several_sources"), "the plan asks which version to use");

        var b = PenumbraMod.Load(mod.Path).Groups.Single().Containers[1].Address;
        var plan = Planner(Game()).Plan(mod.Path, request with { SourceContainer = b });
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "versions_left_out" && d.Message.Contains("A'")), "the version left out is named");
        var style = plan.Result.Groups.Single(g => g.Name == "Style");
        Assert.True(style.Containers.All(c => c.FileEntries().All(e => GamePath.Normalize(e.Key) != Loop3)), "the options no longer play it");
        Assert.Equal("b.pap", SlotOptions(plan.Result.Groups.Single(g => g.Name == "Standing idle (Midlander Male)"))["Standing idle 3"][Loop3]);
        Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Delete && f.Destination == "a.pap"), "the unused version is removed");
    }

    /// <summary>
    /// A mod with an option per race in each of two groups has no option holding every race: the
    /// option chosen stands for its group, so the other races take that group's version too.
    /// </summary>
    private static void IdleSlotGroupsVersionsPerRace()
    {
        using var mod = new TempDir();
        var lala3 = Loop3.Replace("c0101", "c1101");
        string Group(string name, string folder)
            => $$$"""{"Name":"{{{name}}}","Type":"Multi","Options":[{"Name":"Hyur","Files":{"{{{Loop3}}}":"{{{folder}}}\\hyur.pap"} },{"Name":"Lalafell","Files":{"{{{lala3}}}":"{{{folder}}}\\lala.pap"} } ] }""";
        Definition(mod, """{"Files":{}}""", $"[{Group("Idle on", "on")},{Group("No IVCS", "plain")}]");
        mod.File("on/hyur.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("on/lala.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101));
        mod.File("plain/hyur.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        mod.File("plain/lala.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101, havokSize: 24));
        var game = Game();
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop5.Replace("c0101", "c1101")] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        var request = SlotGroupRequest(ConversionOutputMode.InPlace) with { SourceContainer = new ContainerAddress(0, 0) };

        var plan = Planner(game).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "versions_left_out" && d.Message.Contains("'No IVCS / Lalafell'")),
            "the other group's version is named as left out");
        var held = plan.Result.Groups.Where(g => g.Name.StartsWith("Standing idle (", StringComparison.Ordinal))
            .SelectMany(g => SlotOptions(g)["Standing idle 3"])
            .ToDictionary(e => e.Key, e => e.Value);
        Assert.Equal(@"on\hyur.pap", held[Loop3]);
        Assert.Equal(@"on\lala.pap", held[lala3]);
        Assert.True(plan.Diagnostics.Single(d => d.Code == "no_race_file").Message.EndsWith("pose03_loop for it is left out there."),
            "the Lalafell idle stays in the option for its own slot");
    }

    private static void SwapSkipsRaceWithoutFile()
    {
        using var mod = new TempDir();
        var loop = Loop3.Replace("c0101", "c0801");
        Definition(mod, $$$"""{"Files":{"{{{loop}}}":"loop.pap","{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        // c0801 has no pose05 of its own: the game plays c0101's and never asks for one, so only
        // c0101 gets the swapped file, and c0801's is removed with the rest.
        var plan = new AnimationConversionPlanner(Game(), race => race == 801 ? (ushort)101 : null, null)
            .Plan(mod.Path, SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5)));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Miqo'te") &&
                                              d.Message.Contains("removed")), "the skipped race is explained");
        Assert.Equal(new[] { Loop5 }, plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToArray());
        var write = plan.Files.Single(f => f.Operation == LocalFileOperation.Write);
        Assert.Equal("cbem_pose05_1lp", new PapFile(write.Content!).Entries[0].Name);

        // A new mod leaves the race out of every slot it has no file of its own in.
        var several = new AnimationConversionPlanner(Game(), _ => null, null).Plan(mod.Path,
            SlotRequest(ConversionOutputMode.NewMod, ("Standing idle (default)", Idle0, null), ("Standing idle 5", Loop5, Start5)));
        Assert.True(!several.HasBlockers, string.Join(" ", several.Diagnostics.Select(d => d.Message)));
        Assert.True(several.Diagnostics.Count(d => d.Code == "no_race_file" && d.Message.Contains("left out")) == 2,
            "explained for each slot");
        Assert.Equal(new[] { Idle0, Loop5 }.Order().ToArray(),
            several.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray());
    }

    private static void SwapWritingNothingIsRefused()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        // The game has no idle 5 files, so no race has anything to convert to.
        var game = Game();
        game.Files.Remove(Loop5);
        game.Files.Remove(Start5);
        var request = SlotRequest(ConversionOutputMode.InPlace, ("Standing idle 5", Loop5, Start5));

        // Converting in place would delete the mod's only idle and write none: refused.
        var plan = Planner(game).Plan(mod.Path, request);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "nothing_written" && d.IsBlocker), "the empty swap is a blocker");

        // Keeping the original loses nothing, so the plan stands (with its warning).
        var kept = Planner(game).Plan(mod.Path, request with { KeepOriginal = true });
        Assert.True(!kept.Diagnostics.Any(d => d.Code == "nothing_written"), "nothing is removed, so nothing is refused");
    }

    private static void SwapFromDefaultIdle()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Idle0}}}":"idle.pap"}}""");
        mod.File("idle.pap", BuildPap([("cbna_add_dmg_f", 0), ("cbnm_id0", 0)]));
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var request = new AnimationConversionRequest([Location(Idle0)], AnimationOperation.Swap, ConversionOutputMode.NewMod, "test")
        {
            Variants = [new AnimationSwapVariant("Standing idle 5", ImmutableDictionary<string, string>.Empty.Add(Location(Idle0), Location(Loop5)))],
        };
        var plan = Planner(Game()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var output = new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write).Content!);
        Assert.Equal(["cbna_add_dmg_f", "cbem_pose05_1lp"], output.Entries.Select(e => e.Name));
        Assert.Equal(["cbna_add_dmg_f", "cbem_pose05_1lp"], PapTimeline.ReadStrings(output.ToArray()).Select(s => s.Value));
    }

    private static void RetargetPlan()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(301)] = [3];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        // Lalafell males have the animation of their own; Highlander males play the Midlander one.
        game.Files[Loop3.Replace("c0101", "c1101")] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        var retargeter = new FakeRetargeter();
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test")
        {
            SourceRace = 101,
            TargetRaces = [1101, 301],
        };
        ushort? Parent(ushort race) => race switch { 1201 => 1101, 1101 => 101, 101 => null, _ => 101 };
        var plan = new AnimationConversionPlanner(game, Parent, retargeter).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(1, retargeter.Calls);
        // The game never asks for a file of the Highlander male's own, so none is written.
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Highlander")),
            "a race without a file of its own is skipped and told");
        // Named, not coded: the message is for someone reading the plan, not the file paths.
        Assert.True(plan.Diagnostics.Any(d => d.Code == "inherited_by" && d.Message.Contains("Lalafell Female")),
            "Lalafell female inherits the new Lalafell male file.");
        var unavailable = new AnimationConversionPlanner(game, Parent, new FakeRetargeter { Reason = "no" }).Plan(mod.Path, request);
        Assert.True(unavailable.Diagnostics.Any(d => d.IsBlocker && d.Code == "retarget_unavailable"));

        // A new mod holds the source race's animation too, unless told not to.
        var target = Loop3.Replace("c0101", "c1101");
        string[] Keys(AnimationConversionPlan result) => [.. result.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order()];
        var copied = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { Mode = ConversionOutputMode.NewMod });
        Assert.True(!copied.HasBlockers, string.Join(" ", copied.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Loop3, target }, Keys(copied));
        var alone = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path,
            request with { Mode = ConversionOutputMode.NewMod, IncludeSourceRace = false });
        Assert.Equal(new[] { target }, Keys(alone));

        // Added to this mod, the source race keeps its own whatever the request says.
        var added = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path,
            request with { Mode = ConversionOutputMode.AddToMod, IncludeSourceRace = false });
        Assert.Equal(new[] { Loop3, target }, Keys(added));

        // Converting in place moves the animation from the source race to the target races.
        GearConversionExecutor.ApplyInPlace(plan, mod.Path);
        var files = PenumbraMod.Load(mod.Path).Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => e.Local);
        Assert.Equal(new[] { target }, files.Keys.ToArray());
        Assert.Equal(@"c1101\loop.pap", files[target]);
        Assert.Equal((ushort)1101, new PapFile(File.ReadAllBytes(Path.Combine(mod.Path, files[target]))).ModelId);
        Assert.True(!File.Exists(Path.Combine(mod.Path, "c0101", "loop.pap")), "the source race's file goes with it");
    }

    private static void RetargetRemovesReplacedFile()
    {
        using var mod = new TempDir();
        var target = Loop3.Replace("c0101", "c1101");
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap","{{{target}}}":"c1101\\mine.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        mod.File("c1101/mine.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(1101)] = [2];
        game.Files[target] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        ushort? Parent(ushort race) => race switch { 1101 => 101, _ => null };
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test")
        {
            SourceRace = 101,
            TargetRaces = [1101],
        };

        // The rebuilt file takes the Lalafell key over, so the mod's own file for it is dead weight,
        // whether the Midlander original stays (adding) or goes (in place).
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod })
        {
            var plan = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request with { Mode = mode });
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "destination_replaced"), $"{mode}: the replacement is reported");
            Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Delete && f.Destination == @"c1101\mine.pap"),
                $"{mode}: the replaced file is removed");
            Assert.True(plan.Files.Any(f => f.Operation == LocalFileOperation.Delete && f.Destination == @"c0101\loop.pap") == (mode == ConversionOutputMode.InPlace),
                $"{mode}: the source race's file goes only when converting in place");
        }
    }

    private static void RetargetWritingNothingIsRefused()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        game.Files[PapPath.BaseSkeletonPath(101)] = [1];
        game.Files[PapPath.BaseSkeletonPath(301)] = [3];
        // Highlander males have no file of their own for this idle, so none is written for them.
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.InPlace, "test")
        {
            SourceRace = 101,
            TargetRaces = [301],
        };
        ushort? Parent(ushort race) => race == 101 ? null : 101;

        // Converting in place would remove the Midlander animation and write none: refused.
        var plan = new AnimationConversionPlanner(game, Parent, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Highlander")), "the race is left out");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "nothing_written" && d.IsBlocker), "the empty retarget is a blocker");

        // Added to the mod, the source race keeps its own, so the plan stands (with its warning).
        var added = new AnimationConversionPlanner(game, Parent, new FakeRetargeter())
            .Plan(mod.Path, request with { Mode = ConversionOutputMode.AddToMod });
        Assert.True(!added.Diagnostics.Any(d => d.Code == "nothing_written"), "nothing is removed, so nothing is refused");
    }

    /// <summary>
    /// Finding skeletons is the retargeter's job: the planner needs none of the game's, hands over
    /// every base skeleton the mod replaces, in any option (one whose file is missing left out),
    /// and names the skeleton a file was made for once, however many races it is rebuilt for.
    /// </summary>
    private static void RetargetHandsOverSkeletons()
    {
        using var mod = new TempDir();
        var midlander = PapPath.BaseSkeletonPath(101);
        var lalafell = PapPath.BaseSkeletonPath(1101);
        var highlander = PapPath.BaseSkeletonPath(301);
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap","{{{midlander}}}":"skl\\c0101.sklb"}}""",
            $$$"""[{"Name":"Skeleton","Type":"Single","Options":[{"Name":"Small","Files":{"{{{lalafell}}}":"skl\\c1101.sklb","{{{highlander}}}":"skl\\gone.sklb"}}]}]""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        mod.File("skl/c0101.sklb", [1]);
        mod.File("skl/c1101.sklb", [11]);
        var game = Game();
        game.Files[Loop3.Replace("c0101", "c1101")] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[Loop3.Replace("c0101", "c1201")] = BuildPap([("cbem_pose03_1lp", 0)], model: 1201);
        var retargeter = new FakeRetargeter { Source = "the Midlander Male skeleton from IVCS (168 bones)" };
        var request = new AnimationConversionRequest([PapPath.TryParse(Loop3, out var p) ? p.Location : ""],
            AnimationOperation.Retarget, ConversionOutputMode.NewMod, "test")
        {
            SourceRace = 101,
            TargetRaces = [1101, 1201],
        };
        ushort? Parent(ushort race) => race switch { 1201 => 1101, 1101 => 101, _ => null };
        var plan = new AnimationConversionPlanner(game, Parent, retargeter).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));

        Assert.Equal(new ushort[] { 1101, 1201 }, retargeter.Requests.Select(r => r.TargetRace).Order().ToArray());
        foreach (var sent in retargeter.Requests)
        {
            Assert.Equal((ushort)101, sent.SourceRace);
            Assert.Equal(new[] { ("Default", (ushort)101, (byte)1), ("Skeleton / Small", (ushort)1101, (byte)11) },
                sent.ModSkeletons.Select(s => (s.Label, s.Race, s.Bytes[0])).ToArray());
            Assert.Equal((ushort?)1101, sent.ParentRace(1201));
        }
        Assert.Equal(1, plan.Diagnostics.Count(d => d.Code == "retarget_source" && d.Message.Contains("from IVCS")));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static AnimationConversionPlanner Planner(IGameFileProvider game) => new(game, _ => null, null);

    private static AnimationConversionRequest SlotRequest(ConversionOutputMode mode, params (string Label, string Loop, string? Start)[] slots)
    {
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var variants = slots.Select(s =>
        {
            var map = ImmutableDictionary.CreateBuilder<string, string>();
            map[Location(Loop3)] = Location(s.Loop);
            if (s.Start != null) map[Location(Start3)] = Location(s.Start);
            var roles = ImmutableDictionary.CreateBuilder<string, string>();
            roles[Location(Loop3)] = "looping";
            roles[Location(Start3)] = "start";
            return new AnimationSwapVariant(s.Label, map.ToImmutable()) { SourceRoles = roles.ToImmutable() };
        }).ToImmutableArray();
        return new AnimationConversionRequest([Location(Loop3), Location(Start3)], AnimationOperation.Swap, mode, "test")
        {
            Variants = variants,
        };
    }

    // ── The load table ──────────────────────────────────────────────────────

    /// <summary>
    /// A load table as the game lays one out, over <paramref name="names"/> in bt_common, with the
    /// remaps given per race: (race, name) borrows (lender, set, folder).
    /// </summary>
    private static byte[] LoadTable(string[] names, params (ushort Race, string Name, ushort Lender)[] borrows)
        => LoadTable(names, ["bt_common", "bt_other"], borrows.Select(b => (b.Race, b.Name, b.Lender, (ushort)1, "bt_common")).ToArray());

    private static byte[] LoadTable(string[] names, string[] folders, (ushort Race, string Name, ushort Lender, ushort Set, string Folder)[] borrows)
    {
        const int groupSize = 4, recordSize = 168, bits = 8;
        var folderBlob = new MemoryStream();
        var folderAt = new Dictionary<string, int>();
        foreach (var folder in folders)
        {
            folderAt[folder] = (int)folderBlob.Position;
            folderBlob.Write(Encoding.ASCII.GetBytes(folder + "\0"));
        }
        var nameBlob = new MemoryStream();
        var nameAt = new int[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            nameAt[i] = (int)nameBlob.Position;
            nameBlob.Write(Encoding.ASCII.GetBytes(names[i] + "\0"));
        }

        // One record per borrowing race, for set a0001; the groups it remaps get all four slots.
        var races = borrows.Select(b => b.Race).Distinct().Order().ToList();
        var groupCount = (names.Length + groupSize - 1) / groupSize;
        var records = new MemoryStream();
        var remaps = new MemoryStream();
        var nextGroup = 0;
        foreach (var race in races)
        {
            var mine = borrows.Where(b => b.Race == race).ToDictionary(b => Array.IndexOf(names, b.Name));
            var record = new byte[recordSize];
            BinaryPrimitives.WriteUInt32LittleEndian(record, race);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), (ushort)nextGroup);
            for (var group = 0; group < groupCount; group++)
            {
                if (!mine.Keys.Any(entry => entry / groupSize == group)) continue;
                record[bits + group / 8] |= (byte)(1 << group % 8);
                for (var slot = 0; slot < groupSize; slot++)
                {
                    var remap = new byte[8];
                    if (mine.TryGetValue(group * groupSize + slot, out var borrow))
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(remap, borrow.Lender);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(4), borrow.Set);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(6), (ushort)folderAt[borrow.Folder]);
                    }
                    else
                    {
                        // The other slots of a remapped group load the race's own file.
                        BinaryPrimitives.WriteUInt32LittleEndian(remap, race);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(4), 1);
                        BinaryPrimitives.WriteUInt16LittleEndian(remap.AsSpan(6), (ushort)folderAt["bt_common"]);
                    }
                    remaps.Write(remap);
                }
                nextGroup++;
            }
            records.Write(record);
        }

        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        var entries = 16 + names.Length * 12;
        var foldersOffset = (int)(entries + records.Length + remaps.Length);
        writer.Write((ushort)names.Length);
        writer.Write((ushort)races.Count);
        writer.Write(0);
        writer.Write(foldersOffset);
        writer.Write(foldersOffset + (int)folderBlob.Length);
        for (var i = 0; i < names.Length; i++)
        {
            writer.Write(0);
            writer.Write(folderAt["bt_common"]);
            writer.Write(nameAt[i]);
        }
        writer.Write(records.ToArray());
        writer.Write(remaps.ToArray());
        writer.Write(folderBlob.ToArray());
        writer.Write(nameBlob.ToArray());
        return stream.ToArray();
    }

    private static PapPath Pap(ushort race, string key)
        => new(race, "a0001", "bt_common", key);

    private static string[] Keys(AnimationConversionPlan plan)
        => [.. plan.Result.Default.FileEntries().Select(e => GamePath.Normalize(e.Key)).Order()];

    /// <summary>The bytes a plan writes for <paramref name="gamePath"/> in the default container.</summary>
    private static PapFile WrittenAt(AnimationConversionPlan plan, string gamePath)
    {
        var local = plan.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == gamePath).Local;
        return new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == GamePath.NormalizeLocal(local)).Content!);
    }

    private const string Box = "emote/loop_emot14_loop";

    /// <summary>
    /// A game like the real one for /box: Midlander males hold the file and Au Ra males hold one the
    /// table sends nobody to; Miqo'te females, Highlander males, Roegadyn females and Au Ra males
    /// borrow the Midlander's, Lalafell females the Lalafell male's.
    /// </summary>
    private static FakeGame BorrowingGame()
    {
        var game = new FakeGame();
        game.Files["chara/action/emote/loop_emot14_loop.tmb"] = ActionTimeline("cbem_box");
        foreach (var race in new ushort[] { 101, 1101, 1301 })
            game.Files[Pap(race, Box).GamePath] = BuildPap([("cbem_box", 0)], model: race);
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/first", "emote/second", "emote/third", "emote/fourth", Box],
            (301, Box, 101), (801, Box, 101), (1001, Box, 101), (1301, Box, 101), (1201, Box, 1101));
        return game;
    }

    private static AnimationConversionRequest BoxRetarget(ConversionOutputMode mode, ushort source, params ushort[] targets)
        => new([Pap(source, Box).Location], AnimationOperation.Retarget, mode, "test") { SourceRace = source, TargetRaces = [.. targets] };

    private static void LoadTableResolves()
    {
        string[] names = ["emote/a", "emote/b", "emote/c", "emote/d", "emote/e", "emote/f", "emote/g", "emote/h", "emote/i"];
        var table = new PapLoadTable(LoadTable(names, ["bt_common", "bt_other"],
        [
            (801, "emote/b", 101, 1, "bt_common"),
            (801, "emote/i", 301, 7, "bt_other"),
            (201, "emote/f", 801, 1, "bt_common"),
        ]));

        // A borrowed entry, wherever it is in its group and however many groups come before it.
        Assert.Equal(Pap(101, "emote/b"), table.Resolve(Pap(801, "emote/b")));
        Assert.Equal(new PapPath(301, "a0007", "bt_other", "emote/i"), table.Resolve(Pap(801, "emote/i")));
        Assert.Equal(Pap(801, "emote/f"), table.Resolve(Pap(201, "emote/f")));
        // Not remapped: the race's own, in a group of its own, in a remapped group, in another race's record.
        Assert.Equal(Pap(801, "emote/e"), table.Resolve(Pap(801, "emote/e")));
        Assert.Equal(Pap(801, "emote/a"), table.Resolve(Pap(801, "emote/a")));
        Assert.Equal(Pap(201, "emote/b"), table.Resolve(Pap(201, "emote/b")));
        // Not in the table: a race without a record, another set, a name it does not list, a face.
        Assert.Equal(Pap(1401, "emote/b"), table.Resolve(Pap(1401, "emote/b")));
        var otherSet = new PapPath(801, "a0002", "bt_common", "emote/b");
        Assert.Equal(otherSet, table.Resolve(otherSet));
        Assert.Equal(Pap(801, "emote/unknown"), table.Resolve(Pap(801, "emote/unknown")));
        var face = new PapPath(801, "f0002", "nonresident", "emote/b");
        Assert.Equal(face, table.Resolve(face));
    }

    private static void LoadTableUnreadable()
    {
        var whole = LoadTable(["emote/a"], (801, "emote/a", 101));
        Assert.Throws<InvalidDataException>(() => _ = new PapLoadTable(whole[..15]));
        Assert.Throws<InvalidDataException>(() => _ = new PapLoadTable(whole[..(whole.Length - 4)]));
        var pastRemaps = (byte[])whole.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(pastRemaps.AsSpan(16 + 12 + 6), 500);
        Assert.Throws<InvalidDataException>(() => _ = new PapLoadTable(pastRemaps));
        Assert.True(PapLoadTable.TryRead(new FakeGame(), out var none) == null && none == null, "a game without a table is no problem");

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Pap(101, Box).GamePath}}}":"box.pap"}}""");
        mod.File("box.pap", BuildPap([("cbem_box", 0)], model: 101));
        var game = BorrowingGame();
        game.Files[PapLoadTable.FilePath] = whole[..15];
        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 101, 1301));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "load_table_unreadable" && !d.IsBlocker), "the plan says so");
        Assert.Equal(new[] { Pap(101, Box).GamePath, Pap(1301, Box).GamePath }.Order().ToArray(), Keys(plan));
    }

    /// <summary>
    /// The game never asks for a borrower's own path (measured in game 2026-11-05: a mod file at
    /// c0801's own /box or event_base_sorry path never played; one at c0101's did), so the copy
    /// goes to the lender's path, whether or not the game has a file at the race's own.
    /// </summary>
    private static void RetargetGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        var retargeter = new FakeRetargeter();
        // Au Ra male has a file of its own in the game, which it never loads.
        var plan = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 1301));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));

        var lender = Pap(101, Box).GamePath;
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(plan));
        Assert.Equal((ushort)101, WrittenAt(plan, lender).ModelId);
        Assert.Equal((ushort)101, retargeter.Requests.Single().TargetRace);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("Midlander")), "said where it went and why");
        Assert.Equal(@"c0101\box.pap", GamePath.NormalizeLocal(plan.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == lender).Local));

        // A race with no record keeps its own path, like Lalafell male's own at the source.
        var own = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 101));
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(own));
        Assert.True(!own.Diagnostics.Any(d => d.Code == "borrowed_file"), "nothing is borrowed");

        // Nothing at the path it loads: nothing is written, and the race is named.
        var missing = BorrowingGame();
        missing.Files.Remove(lender);
        var none = new AnimationConversionPlanner(missing, _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801));
        Assert.Equal(new[] { source }, Keys(none));
        Assert.True(none.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.Contains("Miqo'te")), "the race is named");

        // Loading a file of another folder or set: that file plays for other requests too, so it
        // is left alone. The game's file there is what the race plays, and the plan says so.
        foreach (var (set, folder) in new[] { ((ushort)1, "bt_other"), ((ushort)7, "bt_common") })
        {
            var moved = BorrowingGame();
            var elsewhere = new PapPath(101, $"a{set:D4}", folder, Box).GamePath;
            moved.Files[elsewhere] = BuildPap([("cbem_box", 0)], model: 101);
            moved.Files[PapLoadTable.FilePath] = LoadTable(["emote/first", Box], ["bt_common", "bt_other"], [(801, Box, 101, set, folder)]);
            var skipped = new AnimationConversionPlanner(moved, _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801));
            Assert.True(!skipped.HasBlockers, string.Join(" ", skipped.Diagnostics.Select(d => d.Message)));
            Assert.Equal(new[] { source }, Keys(skipped));
            Assert.True(skipped.Diagnostics.Any(d => d.Code == "moved_request" && d.Message.Contains(elsewhere)), "the file is named");
            Assert.True(!skipped.Diagnostics.Any(d => d.Code == "inherited_by"), "nothing was written for anyone to share");
        }
    }

    private static void RetargetSharedFile()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        var lender = Pap(101, Box).GamePath;
        var retargeter = new FakeRetargeter();
        // Any order: the lender ticked too, before or after the races that borrow from it.
        var plan = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 301, 101, 801));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(1, retargeter.Calls);
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(plan));
        Assert.Equal(1, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));
        Assert.Equal(1, plan.Outputs.Count(o => o.GamePath == lender));
        Assert.True(!plan.Diagnostics.Any(d => d.Code == "destination_replaced"), "its own copy replaces nothing");

        // The table, not the skeleton parents, says who else plays it: Roegadyn female plays the
        // Midlander file and Lalafell female the source's, whatever their parents are.
        var note = plan.Diagnostics.Single(d => d.Code == "inherited_by" && d.Message.Contains("Midlander"));
        Assert.True(note.Message.Contains("Roegadyn Female") && note.Message.Contains("Au Ra Male") && !note.Message.Contains("Lalafell"), note.Message);

        var fresh = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 1101, 301, 101, 801));
        Assert.Equal(0, AnimationConversionVerifierIssues(mod, fresh));
    }

    /// <summary>Writes a new mod's plan out and verifies it.</summary>
    private static int AnimationConversionVerifierIssues(TempDir mod, AnimationConversionPlan plan)
    {
        using var output = new TempDir(create: false);
        GearConversionExecutor.WriteNewMod(plan, mod.Path, output.Path, "Verified");
        return AnimationConversionVerifier.Verify(output.Path, plan).Count;
    }

    private static void RetargetBorrowsTheSource()
    {
        var source = Pap(101, Box).GamePath;
        TempDir Mod()
        {
            var mod = new TempDir();
            Definition(mod, $$$"""{"Files":{"{{{source}}}":"c0101\\box.pap"}}""");
            mod.File("c0101/box.pap", BuildPap([("cbem_box", 0)], model: 101));
            return mod;
        }

        // Added to this mod, Miqo'te just plays the source's file: nothing to rebuild.
        using (var mod = Mod())
        {
            var retargeter = new FakeRetargeter();
            var added = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 101, 801));
            Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
            Assert.Equal(0, retargeter.Calls);
            Assert.Equal(new[] { source }, Keys(added));
            Assert.Equal(0, added.Files.Count(f => f.Operation == LocalFileOperation.Write));
            Assert.True(added.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("no copy")), "told");

            // Converting in place "moves" the animation away from the source race, but the race
            // it goes to loads that very file, so it stays, and nothing is deleted.
            var moved = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.InPlace, 101, 801));
            Assert.Equal(new[] { source }, Keys(moved));
            Assert.True(!moved.Files.Any(f => f.Operation == LocalFileOperation.Delete), "the file stays");

            // Moved to a race with its own file as well: the file stays for the borrower.
            var both = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.InPlace, 101, 801, 1101));
            Assert.Equal(new[] { source, Pap(1101, Box).GamePath }.Order().ToArray(), Keys(both));

            // A new mod with the source race: the source's file is there once, as it is.
            var copied = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 101, 801));
            Assert.Equal(new[] { source }, Keys(copied));
            Assert.Equal(0, AnimationConversionVerifierIssues(mod, copied));

            // A new mod without it must still hold the file the race loads.
            var alone = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 101, 801) with { IncludeSourceRace = false });
            Assert.Equal(new[] { source }, Keys(alone));
            Assert.Equal((ushort)101, WrittenAt(alone, source).ModelId);
            Assert.Equal(0, AnimationConversionVerifierIssues(mod, alone));
        }

        // Header and path disagree: the copy for the path's race is rebuilt, with no double conversion.
        using (var mod = new TempDir())
        {
            Definition(mod, $$$"""{"Files":{"{{{source}}}":"c0101\\box.pap"}}""");
            mod.File("c0101/box.pap", BuildPap([("cbem_box", 0)], model: 801));
            var retargeter = new FakeRetargeter();
            var alone = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 101, 1301) with { IncludeSourceRace = false });
            Assert.Equal((ushort)101, retargeter.Requests.Single().TargetRace);
            Assert.Equal((ushort)101, WrittenAt(alone, source).ModelId);
        }

        // Converting in place with a face: the file has to change, so it is written and takes the key over.
        using (var mod = Mod())
        {
            var game = BorrowingGame();
            game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
            var faced = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter())
                .Plan(mod.Path, BoxRetarget(ConversionOutputMode.InPlace, 101, 801) with { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
            Assert.True(!faced.HasBlockers, string.Join(" ", faced.Diagnostics.Select(d => d.Message)));
            Assert.Equal(new[] { source }, Keys(faced));
            Assert.Equal(["cfxf_smile"], TmbTimeline.Parse(WrittenAt(faced, source).Timeline(0)).Faces);
            Assert.True(!faced.Diagnostics.Any(d => d.Code == "destination_replaced"), "the source's own key gives way without a word");
        }
    }

    private static void RetargetKeepsTheModsLenderFile()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        var lender = Pap(101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap","{{{lender}}}":"c0101\\mine.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        mod.File("c0101/mine.pap", BuildPap([("cbem_box", 0)], model: 101));

        var retargeter = new FakeRetargeter();
        var kept = new AnimationConversionPlanner(BorrowingGame(), _ => null, retargeter)
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801));
        Assert.Equal(0, retargeter.Calls);
        Assert.Equal(@"c0101\mine.pap", GamePath.NormalizeLocal(kept.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == lender).Local));
        Assert.True(kept.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("stays")), "told");

        // Ticked, the lender's own is replaced as any target race's is, however the races are ordered.
        var replaced = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.AddToMod, 1101, 801, 101));
        Assert.Equal(1, replaced.Diagnostics.Count(d => d.Code == "destination_replaced"));
        Assert.Equal((ushort)101, WrittenAt(replaced, lender).ModelId);
        Assert.Equal(@"c0101\box.pap", GamePath.NormalizeLocal(replaced.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == lender).Local));

        // A new mod holds neither of the mod's other files, so the copy goes there.
        var fresh = new AnimationConversionPlanner(BorrowingGame(), _ => null, new FakeRetargeter())
            .Plan(mod.Path, BoxRetarget(ConversionOutputMode.NewMod, 1101, 801));
        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(fresh));
        Assert.Equal((ushort)101, WrittenAt(fresh, lender).ModelId);
    }

    private static void SwapRetargetGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        var pose5 = Pap(1101, "emote/pose05_loop");
        game.Files[pose5.GamePath] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        game.Files[Loop3.Replace("c0101", "c0301")] = BuildPap([("cbem_pose03_1lp", 0)], model: 301);
        // Highlander male has its own pose 3 but borrows Lalafell male's pose 5; Roegadyn female
        // borrows Midlander's pose 5, which the source race writes itself, and has its own pose 3.
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop"],
            (301, "emote/pose05_loop", 1101), (1001, "emote/pose05_loop", 101));
        var retargeter = new FakeRetargeter();
        var request = SlotRequest(ConversionOutputMode.AddToMod, ("Standing idle 5", Loop5, Start5)) with
        {
            KeepOriginal = true,
            SourceRace = 101,
            TargetRaces = [301, 1001],
        };
        var plan = new AnimationConversionPlanner(game, _ => null, retargeter).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));

        Assert.Equal(new[] { Loop3, Loop5, pose5.GamePath }.Order().ToArray(), Keys(plan));
        var copy = WrittenAt(plan, pose5.GamePath);
        Assert.Equal((ushort)1101, copy.ModelId);
        Assert.Equal("cbem_pose05_1lp", copy.Entries.Single().Name);
        Assert.Equal((ushort)1101, retargeter.Requests.Single().TargetRace);
        Assert.Equal((ushort)101, WrittenAt(plan, Loop5).ModelId);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("Roegadyn Female") && d.Message.Contains("stays")),
            "Roegadyn female plays the source race's new pose 5");
    }

    private static void SlotGroupsFollowTheLender()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        var lala3 = Pap(1101, "emote/pose03_loop").GamePath;
        var lala5 = Pap(1101, "emote/pose05_loop").GamePath;
        game.Files[lala3] = BuildPap([("cbem_pose03_1lp", 0)], model: 1101);
        game.Files[lala5] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
        // Lalafell female borrows both from the male; Highlander male borrows pose 5 from Midlander, pose 3 from Lalafell male.
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop"],
            (1201, "emote/pose03_loop", 1101), (1201, "emote/pose05_loop", 1101),
            (301, "emote/pose03_loop", 1101), (301, "emote/pose05_loop", 101));

        // No group for the lender: the first race that loads it holds the file, the others follow.
        var alone = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path,
            SlotGroupRequest(ConversionOutputMode.NewMod) with { SourceRace = 101, TargetRaces = [1201, 301], IncludeSourceRace = false });
        Assert.True(!alone.HasBlockers, string.Join(" ", alone.Diagnostics.Select(d => d.Message)));
        var groups = alone.Result.Groups.ToDictionary(g => g.Name);
        var highlander = SlotOptions(groups["Standing idle (Highlander Male)"]);
        Assert.Equal(new[] { lala3 }, highlander["Standing idle 3"].Keys.ToArray());
        Assert.Equal(new[] { Loop5 }, highlander["Standing idle 5"].Keys.ToArray());
        var lalafell = SlotOptions(groups["Standing idle (Lalafell Female)"]);
        Assert.True(!lalafell.ContainsKey("Standing idle 3"), "Highlander male's group holds that file");
        Assert.Equal(new[] { lala5 }, lalafell["Standing idle 5"].Keys.ToArray());

        // The lender is written for itself: only its group holds the file.
        var withLender = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path,
            SlotGroupRequest(ConversionOutputMode.NewMod) with { SourceRace = 101, TargetRaces = [1201, 1101], IncludeSourceRace = false });
        Assert.True(!withLender.HasBlockers, string.Join(" ", withLender.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Standing idle (Lalafell Male)" }, withLender.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(withLender.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("follows the Lalafell Male group")), "told");
    }

    private static void ExpressionGroupGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var source = Pap(1101, Box).GamePath;
        var lender = Pap(101, Box).GamePath;
        Definition(mod, $$$"""{"Files":{"{{{source}}}":"c1101\\box.pap"}}""");
        mod.File("c1101/box.pap", BuildPap([("cbem_box", 0)], model: 1101));
        var game = BorrowingGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        game.Files["chara/human/c1101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        var request = new AnimationConversionRequest([Pap(1101, Box).Location], AnimationOperation.Swap, ConversionOutputMode.AddToMod, "test")
        {
            StaysAtSource = true,
            KeepOriginal = true,
            SourceRace = 1101,
            // Both load the Midlander's; Lalafell female plays the source's.
            TargetRaces = [801, 1301, 1201],
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
        };
        var plan = new AnimationConversionPlanner(game, _ => null, new FakeRetargeter()).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));

        Assert.Equal(new[] { lender, source }.Order().ToArray(), Keys(plan));
        Assert.Equal(0, TmbTimeline.Parse(WrittenAt(plan, lender).Timeline(0)).Faces.Count());
        var group = plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName);
        var faced = group.Containers[1].FileEntries().Select(e => GamePath.Normalize(e.Key)).Order().ToArray();
        Assert.Equal(new[] { lender, source }.Order().ToArray(), faced);
        Assert.Equal(1, plan.Outputs.Count(o => o.Scope.Contains(AnimationConversionPlanner.ExpressionGroupName) && o.GamePath == lender));
    }

    /// <summary>A swap of pose 3 to pose 5, in a game where Miqo'te females borrow pose 5 from Midlander males.</summary>
    private static FakeGame PoseBorrowingGame()
    {
        var game = Game();
        game.Files[PapLoadTable.FilePath] = LoadTable(["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop"],
            (801, "emote/pose05_loop", 101), (1001, "emote/pose05_loop", 101));
        return game;
    }

    private static void SwapGoesWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var miqo3 = Pap(801, "emote/pose03_loop").GamePath;
        var miqo5 = Pap(801, "emote/pose05_loop").GamePath;
        Definition(mod, $$$"""{"Files":{"{{{miqo3}}}":"loop.pap"}}""");
        mod.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        string Location(string path) => PapPath.TryParse(path, out var p) ? p.Location : throw new Exception(path);
        var request = new AnimationConversionRequest([Location(miqo3)], AnimationOperation.Swap, ConversionOutputMode.InPlace, "test")
        {
            Variants = [new AnimationSwapVariant("Standing idle 5",
                ImmutableDictionary<string, string>.Empty.Add(Location(miqo3), Location(miqo5)))],
        };

        // No retargeter is needed: the file goes there as it is, naming its own race, and the game converts it.
        var plan = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { Loop5 }, Keys(plan));
        var written = WrittenAt(plan, Loop5);
        Assert.Equal((ushort)801, written.ModelId);
        Assert.Equal("cbem_pose05_1lp", written.Entries.Single().Name);
        var note = plan.Diagnostics.Single(d => d.Code == "borrowed_file");
        Assert.True(note.Message.Contains("Roegadyn Female") && note.Message.Contains("Midlander Male"), note.Message);

        // The mod's own file for the lender, not part of what moves, stays, and nothing is left to do.
        using var kept = new TempDir();
        Definition(kept, $$$"""{"Files":{"{{{miqo3}}}":"loop.pap","{{{Loop5}}}":"mine.pap"}}""");
        kept.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        kept.File("mine.pap", BuildPap([("cbem_pose05_1lp", 0)], model: 101));
        var blocked = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null).Plan(kept.Path, request);
        Assert.True(blocked.Diagnostics.Any(d => d.IsBlocker && d.Code == "nothing_written"), "the animation is not removed for nothing");
        var added = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null)
            .Plan(kept.Path, request with { Mode = ConversionOutputMode.AddToMod, KeepOriginal = true });
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        Assert.Equal(@"mine.pap", GamePath.NormalizeLocal(added.Result.Default.FileEntries().Single(e => GamePath.Normalize(e.Key) == Loop5).Local));

        // The game has nothing at the file it loads: the race is named, by what the table says.
        var missing = PoseBorrowingGame();
        missing.Files.Remove(Loop5);
        var none = new AnimationConversionPlanner(missing, _ => null, null).Plan(mod.Path, request);
        Assert.True(none.Diagnostics.Any(d => d.Code == "no_race_file" && d.Message.StartsWith("The game has no") && d.Message.Contains("Miqo'te")),
            "the race is named");
    }

    private static void SwapLenderWins()
    {
        var miqo3 = Pap(801, "emote/pose03_loop").GamePath;
        var roe3 = Pap(1001, "emote/pose03_loop").GamePath;
        foreach (var files in new[]
                 {
                     // The borrowers before the lender, then after: the mod's order must not matter.
                     $$$"""{"Files":{"{{{miqo3}}}":"m.pap","{{{roe3}}}":"r.pap","{{{Loop3}}}":"o.pap"}}""",
                     $$$"""{"Files":{"{{{Loop3}}}":"o.pap","{{{miqo3}}}":"m.pap","{{{roe3}}}":"r.pap"}}""",
                 })
        {
            using var mod = new TempDir();
            Definition(mod, files);
            mod.File("m.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
            mod.File("r.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1001));
            mod.File("o.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
            var plan = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null)
                .Plan(mod.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.Equal(new[] { Loop5 }, Keys(plan));
            Assert.Equal((ushort)101, WrittenAt(plan, Loop5).ModelId);
            Assert.Equal(2, plan.Diagnostics.Count(d => d.Code == "borrowed_file" && d.Message.Contains("stays")));
            Assert.True(!plan.Diagnostics.Any(d => d.Code == "destination_replaced"), "nothing was replaced");
            Assert.Equal(0, AnimationConversionVerifierIssues(mod, plan));
        }

        // With no lender among them, the first borrower takes the file and the other is told.
        using var borrowers = new TempDir();
        Definition(borrowers, $$$"""{"Files":{"{{{miqo3}}}":"m.pap","{{{roe3}}}":"r.pap"}}""");
        borrowers.File("m.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        borrowers.File("r.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1001));
        var first = new AnimationConversionPlanner(PoseBorrowingGame(), _ => null, null)
            .Plan(borrowers.Path, SlotRequest(ConversionOutputMode.NewMod, ("Standing idle 5", Loop5, Start5)));
        Assert.True(!first.HasBlockers, string.Join(" ", first.Diagnostics.Select(d => d.Message)));
        Assert.Equal((ushort)801, WrittenAt(first, Loop5).ModelId);
        Assert.True(first.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("Roegadyn Female") && d.Message.Contains("stays")), "told");
        Assert.Equal(0, AnimationConversionVerifierIssues(borrowers, first));
    }

    private static void SwapSlotGroupsGoWhereTheRaceLoads()
    {
        using var mod = new TempDir();
        var miqo3 = Pap(801, "emote/pose03_loop").GamePath;
        Definition(mod, $$$"""{"Files":{"{{{miqo3}}}":"m.pap"}}""");
        mod.File("m.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 801));
        var game = PoseBorrowingGame();
        game.Files[miqo3] = BuildPap([("cbem_pose03_1lp", 0)], model: 801);
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.NewMod));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var options = SlotOptions(plan.Result.Groups.Single());
        Assert.Equal(new[] { miqo3 }, options["Standing idle 3"].Keys.ToArray());
        Assert.Equal(new[] { Loop5 }, options["Standing idle 5"].Keys.ToArray());
    }

    private const string Cheer = "emote_sp/sp49_loop";
    private const string Dance = "emote/dance16_loop";

    /// <summary>
    /// A game like the real one for Cheer Jump Green swapped to Bee's Knees (2026-12-09): only
    /// Midlander males have the cheer, which Miqo'te females and Au Ra males play too; the dance has
    /// a file for each of the three, and Midlander females play the Miqo'te female's. Au Ra males name
    /// their dance differently, so their renamed copy differs.
    /// </summary>
    private static FakeGame FollowingGame()
    {
        var game = new FakeGame();
        game.Files["chara/action/emote_sp/sp49_loop.tmb"] = ActionTimeline("cbem_sp49_1lp");
        game.Files["chara/action/emote/dance16_loop.tmb"] = ActionTimeline("cbem_dance16_1lp");
        game.Files[Pap(101, Cheer).GamePath] = BuildPap([("cbem_sp49_1lp", 0)], model: 101);
        game.Files[Pap(101, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 101);
        game.Files[Pap(801, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 801);
        game.Files[Pap(1301, Dance).GamePath] = BuildPap([("cbem_dance16_au", 0)], model: 1301);
        game.Files[PapLoadTable.FilePath] = LoadTable([Cheer, Dance], (801, Cheer, 101), (1301, Cheer, 101), (201, Dance, 801));
        return game;
    }

    private static AnimationConversionRequest CheerToDance(ConversionOutputMode mode)
        => new([Pap(101, Cheer).Location], AnimationOperation.Swap, mode, "test")
        {
            Variants = [new AnimationSwapVariant("Bee's Knees", ImmutableDictionary<string, string>.Empty.Add(Pap(101, Cheer).Location, Pap(101, Dance).Location))],
        };

    /// <summary>
    /// At the source the load table sends Miqo'te females and Au Ra males to the Midlander male's
    /// file; at the destination each plays a file of its own, so the swap writes there too.
    /// </summary>
    private static void SwapFollowersGoAlong()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{cheer}}}":"anim\\cheer.pap"}}""");
        mod.File("anim/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));

        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), Keys(plan));
        var locals = plan.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        // The same renamed content shares one file; the Au Ra's, named differently, has its own.
        Assert.Equal(locals[midlander], locals[miqote]);
        Assert.Equal(@"anim\c1301\dance16_loop.pap", locals[aura]);
        Assert.Equal(2, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));
        Assert.Equal("cbem_dance16_1lp", WrittenAt(plan, miqote).Entries.Single().Name);
        Assert.Equal("cbem_dance16_au", WrittenAt(plan, aura).Entries.Single().Name);
        Assert.Equal((ushort)101, WrittenAt(plan, aura).ModelId);
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.StartsWith("Miqo'te Female played the Midlander Male file")),
            string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.StartsWith("Midlander Female play the Miqo'te Female file")),
            "a race that did not play the cheer gets the dance too");
        Assert.True(!plan.Diagnostics.Any(d => d.Code == "destination_replaced"), "nothing was replaced");
        Assert.Equal(0, AnimationConversionVerifierIssues(mod, new AnimationConversionPlanner(FollowingGame(), _ => null, null)
            .Plan(mod.Path, CheerToDance(ConversionOutputMode.NewMod))));

        // Without a load table every race plays its own path: one destination, as before.
        var bare = FollowingGame();
        bare.Files.Remove(PapLoadTable.FilePath);
        var alone = new AnimationConversionPlanner(bare, _ => null, null).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.True(!alone.HasBlockers, string.Join(" ", alone.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { midlander }, Keys(alone));
        Assert.Equal(1, alone.Files.Count(f => f.Operation == LocalFileOperation.Write));
        Assert.True(!alone.Diagnostics.Any(d => d.Code == "followed_file"), "nobody followed");

        // The mod's own file for a race that plays the Miqo'te female's dance itself wins over a follower.
        using var own = new TempDir();
        var cheer201 = Pap(201, Cheer).GamePath;
        Definition(own, $$$"""{"Files":{"{{{cheer}}}":"anim\\cheer.pap","{{{cheer201}}}":"anim\\female.pap"}}""");
        own.File("anim/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        own.File("anim/female.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        var direct = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(own.Path, CheerToDance(ConversionOutputMode.InPlace));
        Assert.True(!direct.HasBlockers, string.Join(" ", direct.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), Keys(direct));
        Assert.Equal((ushort)201, WrittenAt(direct, miqote).ModelId);
        Assert.Equal((ushort)101, WrittenAt(direct, aura).ModelId);
        Assert.True(!direct.Diagnostics.Any(d => d.Code == "destination_replaced"), "nothing was replaced");

        // So does a file the mod already has at that destination.
        using var kept = new TempDir();
        Definition(kept, $$$"""{"Files":{"{{{cheer}}}":"anim\\cheer.pap","{{{miqote}}}":"mine.pap"}}""");
        kept.File("anim/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        kept.File("mine.pap", BuildPap([("cbem_dance16_1lp", 0)], model: 801));
        var added = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(kept.Path, CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod));
        Assert.True(!added.HasBlockers, string.Join(" ", added.Diagnostics.Select(d => d.Message)));
        var addedLocals = added.Result.Default.FileEntries().ToDictionary(e => GamePath.Normalize(e.Key), e => GamePath.NormalizeLocal(e.Local));
        Assert.Equal("mine.pap", addedLocals[miqote]);
        Assert.True(addedLocals.ContainsKey(aura), "the Au Ra still get theirs");
        Assert.True(!added.Diagnostics.Any(d => d.Code == "destination_replaced"), "the mod's own file stays");

        // A face the game has only for Midlander males: the followers keep the game's dance, with a warning.
        var faced = FollowingGame();
        faced.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        var smiling = new AnimationConversionPlanner(faced, _ => null, null).Plan(mod.Path,
            CheerToDance(ConversionOutputMode.InPlace) with { Expression = new ExpressionDonor("/Smile", Pose: "smile") });
        Assert.True(!smiling.HasBlockers, string.Join(" ", smiling.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { midlander }, Keys(smiling));
        Assert.True(smiling.Diagnostics.Any(d => d.Code == "follower_skipped"), string.Join(" ", smiling.Diagnostics.Select(d => d.Code)));
    }

    private static string CheersGroup(string cheer, string? second = null, string? blueSecond = null)
        => $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\cheer.pap"{{{(second == null ? "" : $",\"{second}\":\"Green\\\\second.pap\"")}}}}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\cheer.pap"{{{(blueSecond == null ? "" : $",\"{blueSecond}\":\"Blue\\\\second.pap\"")}}}}}]}]
            """;

    /// <summary>
    /// The Midlander male's own dance plays two animations, so no version can be renamed for it and
    /// only the followers get them. Converting in place, a group per emote keeps every version in
    /// its option, so the cheer still plays them. A group per version, with nothing else written,
    /// is refused rather than move the versions away for followers alone.
    /// </summary>
    private static void FollowersDoNotTakeAVersionAway()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer1101 = Pap(1101, Cheer).GamePath;
        var game = FollowingGame();
        game.Files[Pap(101, Dance).GamePath] = BuildPap([("cbem_dance16_a", 0), ("cbem_dance16_b", 0)], model: 101);
        game.Files[Pap(1101, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: 1101);
        var request = CheerToDance(ConversionOutputMode.InPlace) with { EveryVersion = true };

        using var mod = new TempDir();
        Definition(mod, "{}", CheersGroup(cheer, second: cheer1101));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Green/second.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "version_skipped"), "the Midlander male's dance cannot take it");
        var dance = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        // Green holds the Lalafell male's own dance beside the followers'; Blue only the followers'.
        Assert.Equal(new[] { Pap(801, Dance).GamePath, Pap(1101, Dance).GamePath, Pap(1301, Dance).GamePath }.Order().ToArray(),
            dance["Green"].Keys.Order().ToArray());
        Assert.Equal(new[] { Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath }.Order().ToArray(), dance["Blue"].Keys.Order().ToArray());
        var source = SlotOptions(plan.Result.Groups.Single(g => !g.Name.StartsWith("Bee's Knees")));
        Assert.Equal(new[] { cheer, cheer1101 }.Order().ToArray(), source["Green"].Keys.Order().ToArray());
        Assert.Equal(new[] { cheer }, source["Blue"].Keys.ToArray());
        Assert.True(!plan.Files.Any(f => f.Operation == LocalFileOperation.Delete), "no version's file goes");

        // Followers alone: nothing of the mod's own races is written, so the versions do not move for them.
        using var alone = new TempDir();
        Definition(alone, "{}", CheersGroup(cheer));
        alone.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        alone.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var refused = new AnimationConversionPlanner(game, _ => null, null).Plan(alone.Path, request with { GroupPerVersion = true });
        Assert.True(refused.Diagnostics.Any(d => d.IsBlocker && d.Code == "nothing_written"), string.Join(" ", refused.Diagnostics.Select(d => d.Code)));
        var kept = new AnimationConversionPlanner(game, _ => null, null).Plan(alone.Path, request);
        Assert.True(!kept.HasBlockers, "a group per emote moves nothing: " + string.Join(" ", kept.Diagnostics.Select(d => d.Message)));
    }

    /// <summary>
    /// The mod already has the Miqo'te female's dance in Default. A swapped option, or a new group,
    /// would outrank it, so the followers leave it alone, and the plan says so.
    /// </summary>
    private static void FollowersKeepTheModsOwnFiles()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{miqote}}}":"mine.pap"}}""", CheersGroup(cheer));
        mod.File("mine.pap", BuildPap([("cbem_dance16_1lp", 0)], model: 801));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));

        foreach (var request in new[]
                 {
                     CheerToDance(ConversionOutputMode.InPlace),
                     CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true },
                 })
        {
            var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.Equal(new[] { miqote }, Keys(plan));
            Assert.Equal("mine.pap", GamePath.NormalizeLocal(plan.Result.Default.FileEntries().Single().Local));
            var held = plan.Result.Groups.SelectMany(g => g.Containers).SelectMany(c => c.FileEntries())
                .Select(e => GamePath.Normalize(e.Key)).ToHashSet();
            Assert.True(held.Contains(midlander) && held.Contains(aura) && !held.Contains(miqote), string.Join(", ", held));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.Contains("has its own file, which stays")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        }
    }

    /// <summary>
    /// Only Green has a Midlander female cheer, whose own dance request plays the Miqo'te female's
    /// file. In Green that file is the Midlander female's; in Blue the followers of the Midlander
    /// male keep it, since no race has a Blue of its own to give it.
    /// </summary>
    private static void FollowersKeepAFileOtherVersionsHold()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer201 = Pap(201, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        using var mod = new TempDir();
        Definition(mod, "{}", CheersGroup(cheer, second: cheer201));
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Green/second.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true };
        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), options["Green"].Keys.Order().ToArray());
        Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), options["Blue"].Keys.Order().ToArray());
        Assert.True(options["Green"][miqote] != options["Green"][midlander], "Green plays the Midlander female's own file there");
        Assert.Equal(options["Blue"][midlander], options["Blue"][miqote]);
    }

    /// <summary>
    /// Swapped with every version, the emote's group holds the followers' files in each option. A
    /// race with a version of its own that plays one of those files has its own file there.
    /// </summary>
    private static void VersionGroupsTakeFollowersAlong()
    {
        var cheer = Pap(101, Cheer).GamePath;
        var cheer201 = Pap(201, Cheer).GamePath;
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true };

        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\cheer.pap"}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\cheer.pap"}}]}]
            """);
        mod.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
        foreach (var version in new[] { "Green", "Blue" })
        {
            Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), options[version].Keys.Order().ToArray());
            Assert.Equal(options[version][midlander], options[version][miqote]);
        }
        Assert.True(options["Green"][midlander] != options["Blue"][midlander], "each version keeps a file of its own");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file"), "told");
        Assert.True(plan.Diagnostics.Any(d => d.Code == "version_copies"), "the plan says how much it writes");

        // Midlander females' own version plays the Miqo'te female's dance: every option holds theirs there.
        using var both = new TempDir();
        Definition(both, "{}", $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\cheer.pap","{{{cheer201}}}":"Green\\female.pap"}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\cheer.pap","{{{cheer201}}}":"Blue\\female.pap"}}]}]
            """);
        both.File("Green/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        both.File("Blue/cheer.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
        both.File("Green/female.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
        both.File("Blue/female.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201, havokSize: 24));
        var split = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(both.Path, request);
        Assert.True(!split.HasBlockers, string.Join(" ", split.Diagnostics.Select(d => d.Message)));
        var dance = SlotOptions(split.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        foreach (var version in new[] { "Green", "Blue" })
        {
            Assert.Equal(new[] { midlander, miqote, aura }.Order().ToArray(), dance[version].Keys.Order().ToArray());
            Assert.True(dance[version][miqote] != dance[version][midlander], $"{version} plays the Midlander female's own file there");
        }
        Assert.True(dance["Green"][miqote] != dance["Blue"][miqote], "each version keeps the female's file of its own");
    }

    private const string Dance2 = "emote/dance17_loop";

    /// <summary>A game where Midlander and Lalafell males each have the cheer and two dances of their own, and no race borrows.</summary>
    private static FakeGame TwoRaceDanceGame()
    {
        var game = new FakeGame();
        game.Files["chara/action/emote_sp/sp49_loop.tmb"] = ActionTimeline("cbem_sp49_1lp");
        game.Files["chara/action/emote/dance16_loop.tmb"] = ActionTimeline("cbem_dance16_1lp");
        game.Files["chara/action/emote/dance17_loop.tmb"] = ActionTimeline("cbem_dance17_1lp");
        foreach (var race in new ushort[] { 101, 1101 })
        {
            game.Files[Pap(race, Cheer).GamePath] = BuildPap([("cbem_sp49_1lp", 0)], model: race);
            game.Files[Pap(race, Dance).GamePath] = BuildPap([("cbem_dance16_1lp", 0)], model: race);
            game.Files[Pap(race, Dance2).GamePath] = BuildPap([("cbem_dance17_1lp", 0)], model: race);
        }
        return game;
    }

    private static AnimationConversionRequest CheerTo(string label, string dance)
        => new([Pap(101, Cheer).Location], AnimationOperation.Swap, ConversionOutputMode.InPlace, $"Cheer Jump → {label}")
        {
            Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty.Add(Pap(101, Cheer).Location, Pap(101, dance).Location))],
        };

    /// <summary>
    /// Midlander and Lalafell males each have the cheer. Swapped to two dances at once, it goes into
    /// one group named after the cheer, each dance an option that holds both races' files.
    /// </summary>
    private static void EmoteChoiceHoldsEveryRace()
    {
        var (cheer, cheerLala) = (Pap(101, Cheer).GamePath, Pap(1101, Cheer).GamePath);
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{cheer}}}":"anim\\m.pap","{{{cheerLala}}}":"anim\\l.pap"}}""");
        mod.File("anim/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
        mod.File("anim/l.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        var request = AnimationSwapChoices.Combine([CheerTo("Ball Dance", Dance), CheerTo("Hum", Dance2)], ConversionOutputMode.InPlace, "Cheer Jump");
        Assert.True(request.InSlotGroups && !request.EveryVersion, "an emote choice");
        var plan = new AnimationConversionPlanner(TwoRaceDanceGame(), _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var group = plan.Result.Groups.Single();
        Assert.Equal("Cheer Jump", group.Name);
        var options = SlotOptions(group);
        Assert.Equal(new[] { "-", "Ball Dance", "Hum" }, options.Keys.ToArray());
        foreach (var (label, dance) in new[] { ("Ball Dance", Dance), ("Hum", Dance2) })
            Assert.Equal(new[] { Pap(101, dance).GamePath, Pap(1101, dance).GamePath }.Order().ToArray(), options[label].Keys.Order().ToArray());
        Assert.Equal(Array.Empty<string>(), Keys(plan));
    }

    /// <summary>
    /// Midlander and Lalafell males each have a cheer in Green and in Blue. Swapped to two dances with
    /// every version, each dance gets one group whose options hold both races' files. Added to the
    /// mod, the cheers' group is named and described after the cheer, starts on "-", and sorts among
    /// the new groups, every group keeping the index the run's plans address it by. The collections'
    /// choices then no longer fit by position, and the cheers' group is found again by its GUID. Past
    /// another group of the mod's of the same priority, it stays where it is.
    /// </summary>
    private static void VersionGroupsHoldEveryRace()
    {
        var (cheer, cheerLala) = (Pap(101, Cheer).GamePath, Pap(1101, Cheer).GamePath);
        const string cheersId = "5d0c1a52-3c43-4f6e-9a55-2f6f4d0b7e11";
        string Cheers(string? other = null) => $$$"""
            [{"Id":"{{{cheersId}}}","Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{cheer}}}":"Green\\m.pap","{{{cheerLala}}}":"Green\\l.pap"}},
              {"Name":"Blue","Files":{"{{{cheer}}}":"Blue\\m.pap","{{{cheerLala}}}":"Blue\\l.pap"}}]}{{{other}}}]
            """;
        void Files(TempDir dir)
        {
            dir.File("Green/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
            dir.File("Green/l.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
            dir.File("Blue/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
            dir.File("Blue/l.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101, havokSize: 24));
        }
        using var mod = new TempDir();
        Definition(mod, "{}", Cheers());
        Files(mod);
        var request = AnimationSwapChoices.Combine(
            [CheerTo("Ball Dance", Dance) with { EveryVersion = true }, CheerTo("Hum", Dance2) with { EveryVersion = true }],
            ConversionOutputMode.AddToMod, "Cheer Jump: Green");
        var plan = new AnimationConversionPlanner(TwoRaceDanceGame(), _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Ball Dance", "Cheer Jump: Green", "Hum" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        foreach (var (name, dance) in new[] { ("Ball Dance", Dance), ("Hum", Dance2) })
        {
            var group = plan.Result.Groups.Single(g => g.Name == name);
            Assert.Equal($"Choose the version played as {name}. Created by Universal Mod Converter.", Json.GetString(group.Node["Description"]));
            var options = SlotOptions(group);
            Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
            var (midlander, lalafell) = (Pap(101, dance).GamePath, Pap(1101, dance).GamePath);
            foreach (var version in new[] { "Green", "Blue" })
                Assert.Equal(new[] { midlander, lalafell }.Order().ToArray(), options[version].Keys.Order().ToArray());
            Assert.True(options["Green"][midlander] != options["Blue"][midlander] && options["Green"][lalafell] != options["Blue"][lalafell],
                "each version keeps a file of its own");
        }

        var source = plan.Result.Groups.Single(g => g.Name == "Cheer Jump: Green");
        Assert.Equal("Choose the version played as Cheer Jump: Green. Created by Universal Mod Converter.", Json.GetString(source.Node["Description"]));
        Assert.Equal(new[] { "-", "Green", "Blue" }, source.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal(1, Json.GetInt(source.Node["DefaultSettings"], 0));
        Assert.Equal(new[] { 1, 0, 2 }, plan.Result.Groups.Select(g => g.Index).ToArray());
        Assert.True(plan.Changes.Any(c => c.Category == "Group" && c.Scope == "Cheers" && c.To.Contains("renamed Cheer Jump: Green") &&
                                          c.To.Contains("described") && c.To.Contains("moved")), string.Join("; ", plan.Changes.Select(c => c.To)));

        // Choices kept by position would land on the wrong groups; by GUID, the cheers' group is found again.
        var before = ModGroupLayout.Of(PenumbraMod.Load(mod.Path));
        var after = ModGroupLayout.Of(plan.Result);
        Assert.True(!ModGroupLayout.KeepsPositions(before, after), "the groups moved");
        Assert.Equal("Cheer Jump: Green", ModGroupLayout.NameNow("Cheers", before, after));
        Assert.Equal("Gone", ModGroupLayout.NameNow("Gone", before, after));

        // Another group of the mod's with the same priority keeps the cheers' group from passing it.
        foreach (var (priority, order) in new[]
                 {
                     (0, new[] { "Cheer Jump: Green", "Other", "Ball Dance", "Hum" }),
                     (5, new[] { "Other", "Ball Dance", "Cheer Jump: Green", "Hum" }),
                 })
        {
            using var other = new TempDir();
            Definition(other, "{}", Cheers($$$""",{"Type":"Multi","Name":"Other","Priority":{{{priority}}},"Options":[{"Name":"On"}]}"""));
            Files(other);
            var placed = new AnimationConversionPlanner(TwoRaceDanceGame(), _ => null, null).Plan(other.Path, request);
            Assert.True(!placed.HasBlockers, string.Join(" ", placed.Diagnostics.Select(d => d.Message)));
            Assert.Equal(order, placed.Result.Groups.Select(g => g.Name).ToArray());
        }
    }

    /// <summary>
    /// Group layouts as collection settings see them: a group or option added after the others keeps
    /// every value in place; a group gone, moved or renamed, or an option inserted first or among
    /// the others, does not.
    /// </summary>
    private static void GroupLayoutsKeepPositions()
    {
        ModGroupLayout Group(string name, params string[] options) => new(null, name, options);
        List<ModGroupLayout> before = [Group("A", "x", "y"), Group("B", "z")];
        Assert.True(ModGroupLayout.KeepsPositions(before, [Group("A", "x", "y"), Group("B", "z"), Group("C")]), "a group added last");
        Assert.True(ModGroupLayout.KeepsPositions(before, [Group("A", "x", "y", "w"), Group("B", "z")]), "an option added last");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A", "x", "y")]), "a group gone");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("B", "z"), Group("A", "x", "y")]), "groups moved");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A2", "x", "y"), Group("B", "z")]), "a group renamed");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A", "-", "x", "y"), Group("B", "z")]), "\"-\" inserted first");
        Assert.True(!ModGroupLayout.KeepsPositions(before, [Group("A", "x", "w", "y"), Group("B", "z")]), "an option inserted among the others");
    }

    /// <summary>
    /// Lalafell females play the Lalafell male's dance. Green has a cheer for both, Blue only for the
    /// female: Green's option holds the male's own file there, Blue's the female's, as no file of the
    /// male's is in Blue to cover her. Where the male's version cannot be renamed, the female's takes
    /// his place in Green too.
    /// </summary>
    private static void VersionGroupsBorrowPerOption()
    {
        var (male, female) = (Pap(1101, Cheer).GamePath, Pap(1201, Cheer).GamePath);
        var dance = Pap(1101, Dance).GamePath;
        var game = new FakeGame();
        game.Files["chara/action/emote_sp/sp49_loop.tmb"] = ActionTimeline("cbem_sp49_1lp");
        game.Files["chara/action/emote/dance16_loop.tmb"] = ActionTimeline("cbem_dance16_1lp");
        game.Files[male] = BuildPap([("cbem_sp49_1lp", 0)], model: 1101);
        game.Files[female] = BuildPap([("cbem_sp49_1lp", 0)], model: 1201);
        game.Files[dance] = BuildPap([("cbem_dance16_1lp", 0)], model: 1101);
        game.Files[PapLoadTable.FilePath] = LoadTable([Cheer, Dance], (1201, Dance, 1101));

        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Cheers","Options":[
              {"Name":"Green","Files":{"{{{male}}}":"Green\\m.pap","{{{female}}}":"Green\\f.pap"}},
              {"Name":"Blue","Files":{"{{{female}}}":"Blue\\f.pap"}}]}]
            """);
        mod.File("Green/m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1101));
        mod.File("Green/f.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1201));
        mod.File("Blue/f.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 1201, havokSize: 24));
        var request = CheerToDance(ConversionOutputMode.AddToMod).ForMode(ConversionOutputMode.AddToMod) with { EveryVersion = true };
        var plan = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { "-", "Green", "Blue" }, options.Keys.ToArray());
        ushort Model(string local) => new PapFile(plan.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == local).Content!).ModelId;
        Assert.Equal(new[] { dance }, options["Green"].Keys.ToArray());
        Assert.Equal(new[] { dance }, options["Blue"].Keys.ToArray());
        Assert.Equal((ushort)1101, Model(options["Green"][dance]));
        Assert.Equal((ushort)1201, Model(options["Blue"][dance]));
        Assert.True(plan.Diagnostics.Any(d => d.Code == "borrowed_file" && d.Message.Contains("the Lalafell Male files in the same option cover it")),
            string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.True(!plan.Diagnostics.Any(d => d.Message.Contains("group there")), "no group of the lender's to follow");

        // The male's Green has a face entry, so it cannot be renamed: the female's file fills Green.
        mod.File("Green/m.pap", BuildPap([("cbem_sp49_1lp", 1)], model: 1101));
        var broken = new AnimationConversionPlanner(game, _ => null, null).Plan(mod.Path, request);
        Assert.True(!broken.HasBlockers, string.Join(" ", broken.Diagnostics.Select(d => d.Message)));
        Assert.True(broken.Diagnostics.Any(d => d.Code == "version_skipped"), string.Join(" ", broken.Diagnostics.Select(d => d.Code)));
        var filled = SlotOptions(broken.Result.Groups.Single(g => g.Name == "Bee's Knees"));
        Assert.Equal(new[] { dance }, filled["Green"].Keys.ToArray());
        Assert.Equal((ushort)1201, new PapFile(broken.Files.Single(f => f.Operation == LocalFileOperation.Write &&
            GamePath.NormalizeLocal(f.Destination) == filled["Green"][dance]).Content!).ModelId);
    }

    /// <summary>
    /// The Midlander female's own cheer plays the Miqo'te female's dance. "Slow" has only the Midlander
    /// male's, whose followers would take that dance over while the option is on. The other way round,
    /// Default's followers keep it, as the option with the Midlander female's wins anyway, and so do
    /// those of an option that is never on together with hers.
    /// </summary>
    private static void FollowersLeaveOtherContainersAlone()
    {
        var (cheer, cheer201) = (Pap(101, Cheer).GamePath, Pap(201, Cheer).GamePath);
        var (midlander, miqote, aura) = (Pap(101, Dance).GamePath, Pap(801, Dance).GamePath, Pap(1301, Dance).GamePath);
        string Entry(string key, string local) => $"\"{key}\":\"{local}\"";
        string Group(params string[] options)
            => $"[{{\"Type\":\"Single\",\"Name\":\"Style\",\"Options\":[{string.Join(",", options.Select((o, i) => $"{{\"Name\":\"{i}\",\"Files\":{{{o}}}}}"))}]}}]";
        AnimationConversionPlan Planned(TempDir mod, string defaults, string groups, ConversionOutputMode mode)
        {
            Definition(mod, $"{{\"Files\":{{{defaults}}}}}", groups);
            mod.File("m.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101));
            mod.File("f.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 201));
            mod.File("slow.pap", BuildPap([("cbem_sp49_1lp", 0)], model: 101, havokSize: 24));
            var plan = new AnimationConversionPlanner(FollowingGame(), _ => null, null).Plan(mod.Path, CheerToDance(ConversionOutputMode.InPlace).ForMode(mode));
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            return plan;
        }
        string[] Dances(ModContainer container)
            => [.. container.FileEntries().Select(e => GamePath.Normalize(e.Key)).Where(k => k.Contains("dance16")).Order()];
        var all = new[] { midlander, miqote, aura }.Order().ToArray();

        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            using var mod = new TempDir();
            var plan = Planned(mod, Entry(cheer, "m.pap") + "," + Entry(cheer201, "f.pap"), Group(Entry(cheer, "slow.pap")), mode);
            Assert.Equal(all, Dances(plan.Result.Default));
            Assert.Equal((ushort)201, WrittenAt(plan, miqote).ModelId);
            Assert.Equal(new[] { midlander, aura }.Order().ToArray(), Dances(plan.Result.Groups[0].Containers[0]));
            Assert.True(plan.Diagnostics.Any(d => d.Code == "followed_file" && d.Message.Contains("'Default' has another race's own animation, which stays")),
                string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        }

        using var below = new TempDir();
        var kept = Planned(below, Entry(cheer, "m.pap"), Group(Entry(cheer201, "f.pap")), ConversionOutputMode.InPlace);
        Assert.Equal(all, Dances(kept.Result.Default));
        Assert.Equal(new[] { miqote }, Dances(kept.Result.Groups[0].Containers[0]));

        using var beside = new TempDir();
        var split = Planned(beside, "", Group(Entry(cheer, "m.pap") + "," + Entry(cheer201, "f.pap"), Entry(cheer, "slow.pap")), ConversionOutputMode.InPlace);
        Assert.Equal(all, Dances(split.Result.Groups[0].Containers[0]));
        Assert.Equal(all, Dances(split.Result.Groups[0].Containers[1]));
    }

    /// <summary>
    /// Default has /Box for both races, "Slow men" only the men's and "Silly women" only the women's.
    /// With "Slow men" chosen the women play Default's, as they do with it on, where the group is
    /// single-select; the options of a multi-select one stand for each other as before.
    /// </summary>
    private static void ChosenVersionFallsBackToDefault()
    {
        foreach (var (type, folder) in new[] { ("Single", "def"), ("Multi", "silly") })
        {
            using var mod = new TempDir();
            Definition(mod, $$$"""{"Files":{"{{{BoxLoop}}}":"def\\m.pap","{{{Female(BoxLoop)}}}":"def\\f.pap"}}""", $$$"""
                [{"Type":"{{{type}}}","Name":"Style","Options":[
                  {"Name":"Slow men","Files":{"{{{BoxLoop}}}":"slow\\m.pap"}},
                  {"Name":"Silly women","Files":{"{{{Female(BoxLoop)}}}":"silly\\f.pap"}}]}]
                """);
            foreach (var (name, i) in new[] { "def/m", "def/f", "slow/m", "silly/f" }.Select((n, i) => (n, i)))
                mod.File(name + ".pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i));
            var plan = Planner(TwoRaceBoxGame()).Plan(mod.Path,
                BoxToThreeAndFive(ConversionOutputMode.AddToMod, everyVersion: false, from: new ContainerAddress(0, 0)));
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            var three = SlotOptions(plan.Result.Groups.Single(g => g.Name == "/Box"))["/Three"];
            Assert.True(three[Loop3].StartsWith(@"slow\"), $"the chosen version: {three[Loop3]}");
            Assert.True(three[Female(Loop3)].StartsWith(folder + @"\"), $"{type}: {three[Female(Loop3)]}");
        }
    }

    /// <summary>
    /// "Style" chooses versions of /Box and of /Three. Swapping each with every version, in one run, must
    /// not name it after either: it only gets "-", once.
    /// </summary>
    private static void MixedGroupKeepsItsName()
    {
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Style","Description":"Mine","Options":[
              {"Name":"Sway","Files":{"{{{BoxLoop}}}":"sway_box.pap","{{{Loop3}}}":"sway_three.pap"}},
              {"Name":"Spin","Files":{"{{{BoxLoop}}}":"spin_box.pap","{{{Loop3}}}":"spin_three.pap"}}]}]
            """);
        mod.File("sway_box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
        mod.File("spin_box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
        mod.File("sway_three.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        mod.File("spin_three.pap", BuildPap([("cbem_pose03_1lp", 0)], havokSize: 24));
        AnimationConversionRequest Swap(string source, string from, string label, string to)
            => new([BodyLocation(from)], AnimationOperation.Swap, ConversionOutputMode.InPlace, $"{source} → {label}")
            {
                Variants = [new AnimationSwapVariant(label, ImmutableDictionary<string, string>.Empty.Add(BodyLocation(from), BodyLocation(to)))],
                EveryVersion = true,
            };
        var context = new ModPlanContext(mod.Path, ConversionOutputMode.InPlace, shared: true);
        foreach (var request in new[] { Swap("/Box", BoxLoop, "/Five", Loop5), Swap("/Three", Loop3, "/Idle", Idle0) })
        {
            var plan = Planner(BoxGame()).Plan(context, request);
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        }
        context.RunFinalizers();
        Assert.Equal(new[] { "Style", "/Five", "/Idle" }, context.Result.Groups.Select(g => g.Name).ToArray());
        var style = context.Result.Groups[0];
        Assert.Equal("Mine", Json.GetString(style.Node["Description"]));
        Assert.Equal(new[] { "-", "Sway", "Spin" }, style.Options.Select(o => Json.GetString(o["Name"])).ToArray());
        Assert.Equal(1, Json.GetInt(style.Node["DefaultSettings"], 0));
    }

    /// <summary>
    /// Each dance is one file for both races: every emote gets one file per dance, and a new mod with a
    /// group per version one copy of each dance for /Box.
    /// </summary>
    private static void SharedSourceIsWrittenOnce()
    {
        foreach (var perVersion in new[] { false, true })
        foreach (var mode in new[] { ConversionOutputMode.InPlace, ConversionOutputMode.AddToMod, ConversionOutputMode.NewMod })
        {
            using var mod = new TempDir();
            string Option(string name)
                => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}.pap","{{{Female(BoxLoop)}}}":"{{{name}}}.pap"}}""";
            Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}]");
            mod.File("Sway.pap", BuildPap([("cbem_loop_emot14_1lp", 0)]));
            mod.File("Spin.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24));
            var plan = Planner(TwoRaceBoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion: true, perVersion));
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            Assert.Equal(4, plan.Files.Count(f => f.Operation == LocalFileOperation.Write));
            Assert.Equal(perVersion && mode == ConversionOutputMode.NewMod ? 2 : 0, plan.Files.Count(f => f.Operation == LocalFileOperation.Copy));
            var three = SlotOptions(plan.Result.Groups.Single(g => g.Name == (perVersion ? "Spin" : "/Three")))[perVersion ? "/Three" : "Spin"];
            Assert.Equal(new[] { Loop3, Female(Loop3) }.Order().ToArray(), three.Keys.Order().ToArray());
            Assert.Equal(three[Loop3], three[Female(Loop3)]);
            WritesWhole(mod, plan);
        }
    }

    /// <summary>
    /// Sway has a hum of its own; Spin plays Default's. Each new option of Spin's holds Default's, or it
    /// would play Sway's while Sway is on elsewhere. Where "Sound" can silence it, it stays with Default.
    /// </summary>
    private static void DefaultSoundBesideAnotherVersions(ConversionOutputMode mode)
    {
        const string hum = "sound/custom/dance_hum.scd";
        foreach (var silenced in new[] { false, true })
        foreach (var (everyVersion, perVersion) in new[] { (true, false), (false, false), (true, true) })
        {
            using var mod = new TempDir();
            var sound = $$$""",{"Type":"Single","Name":"Sound","Options":[{"Name":"On"},{"Name":"Off","Files":{"{{{hum}}}":"silent.scd"}}]}""";
            Definition(mod, $$$"""{"Files":{"{{{hum}}}":"hum.scd"}}""", $$$"""
                [{"Type":"Single","Name":"Dances","Options":[
                  {"Name":"Sway","Files":{"{{{BoxLoop}}}":"sway.pap","{{{hum}}}":"sway.scd"}},
                  {"Name":"Spin","Files":{"{{{BoxLoop}}}":"spin.pap"}}]}{{{(silenced ? sound : "")}}}]
                """);
            mod.File("sway.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
            mod.File("spin.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24, timeline: name => Timeline(name, sound: hum)));
            foreach (var (name, i) in new[] { "hum", "sway", "silent" }.Select((n, i) => (n, i))) mod.File(name + ".scd", [(byte)i]);

            var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(mode, everyVersion, perVersion, everyVersion ? null : new ContainerAddress(0, 1)));
            var layout = $"every version {everyVersion}, per version {perVersion}, silenced {silenced}";
            Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
            var spin = everyVersion && !perVersion ? SourceOptions(plan, "/Three")["Spin"] : SourceOptions(plan, everyVersion ? "Spin" : "/Box")["/Three"];
            Assert.Equal(silenced ? "none" : "hum.scd", spin.GetValueOrDefault(hum) ?? "none");
            if (everyVersion && !silenced)
                Assert.Equal("sway.scd", (perVersion ? SourceOptions(plan, "Sway")["/Three"] : SourceOptions(plan, "/Three")["Sway"])[hum]);
            // Default's own stays where it is, but for a new mod whose options hold it.
            Assert.True(plan.Result.Default.FileEntries().Any() == (mode != ConversionOutputMode.NewMod || silenced), layout);
            WritesWhole(mod, plan);
        }
    }

    /// <summary>Spin with a face, in a group of its own, plays Spin's hum whatever "Dances" is on.</summary>
    private static void ExpressionGroupBringsCompanions()
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        string Option(string name) => $$$"""{"Name":"{{{name}}}","Files":{"{{{BoxLoop}}}":"{{{name}}}.pap","{{{hum}}}":"{{{name}}}.scd"}}""";
        Definition(mod, "{}", $"[{{\"Type\":\"Single\",\"Name\":\"Dances\",\"Options\":[{Option("Sway")},{Option("Spin")}]}}]");
        foreach (var (name, i) in new[] { ("Sway", 1), ("Spin", 2) })
        {
            mod.File(name + ".pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 16 + 4 * i, timeline: motion => Timeline(motion, sound: hum)));
            mod.File(name + ".scd", [(byte)i]);
        }
        var game = BoxGame();
        game.Files["chara/human/c0101/animation/f0002/nonresident/smile.pap"] = BuildPap([("cfxf_smile", 1)]);
        var plan = Planner(game).Plan(mod.Path, new AnimationConversionRequest([BodyLocation(BoxLoop)], AnimationOperation.Expression,
            ConversionOutputMode.AddToMod, "test")
        {
            Expression = new ExpressionDonor("/Smile", Pose: "smile"),
            SourceContainer = new ContainerAddress(0, 1),
        });
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        var options = SlotOptions(plan.Result.Groups.Single(g => g.Name == AnimationConversionPlanner.ExpressionGroupName));
        Assert.Equal(0, options["-"].Count);
        Assert.Equal("spin.scd", options["/Smile"].GetValueOrDefault(hum) ?? "no hum");
        Assert.Equal("spin.scd", SlotOptions(plan.Result.Groups[0])["Spin"][hum]);
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// "Fast" has no hum of its own and plays "Dance"'s, so a new mod keeps the group "Dance" for it: the
    /// version group of that name stays numbered. Nothing of the group "Speed" stays, so its is not.
    /// </summary>
    private static void NewModNumbersOnlyTakenNames()
    {
        const string hum = "sound/custom/dance_hum.scd";
        using var mod = new TempDir();
        Definition(mod, "{}", $$$"""
            [{"Type":"Single","Name":"Dance","Options":[{"Name":"On","Files":{"{{{BoxLoop}}}":"box.pap","{{{hum}}}":"hum.scd"}}]},
             {"Type":"Single","Name":"Speed","Options":[{"Name":"-"},{"Name":"Fast","Files":{"{{{BoxLoop}}}":"fast.pap"}}]}]
            """);
        mod.File("box.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], timeline: name => Timeline(name, sound: hum)));
        mod.File("fast.pap", BuildPap([("cbem_loop_emot14_1lp", 0)], havokSize: 24, timeline: name => Timeline(name, sound: hum)));
        mod.File("hum.scd", [1]);
        var plan = Planner(BoxGame()).Plan(mod.Path, BoxToThreeAndFive(ConversionOutputMode.NewMod, everyVersion: true, perVersion: true));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { "Dance", "Dance (2)", "Speed" }, plan.Result.Groups.Select(g => g.Name).ToArray());
        Assert.True(plan.Changes.Any(c => c is { Category: "Option", Scope: "Speed / /Three" }), string.Join("; ", plan.Changes.Select(c => c.Scope)));
        Assert.True(plan.Outputs.Any(o => o.Scope == "Speed / /Box") && plan.Outputs.Any(o => o.Scope == "Dance (2) / /Box"),
            string.Join("; ", plan.Outputs.Select(o => o.Scope)));
        WritesWhole(mod, plan);
    }

    /// <summary>
    /// Lalafell females play pose 5 from the male's files. The mod has the female's idle whole but only
    /// the start for the male, so his group holds that start and hers the loop, which would otherwise be
    /// nowhere. A race that followed the Midlander's loop gets it from the Midlander's group just the same.
    /// </summary>
    private static void SlotGroupsHoldWhatTheLenderLacks()
    {
        string[] names = ["emote/pose03_loop", "emote/pose03_start", "emote/pose05_loop", "emote/pose05_start"];
        string At(ushort race, int name) => Pap(race, names[name]).GamePath;
        FakeGame LalafellGame()
        {
            var game = Game();
            foreach (var race in new ushort[] { 1101, 1201 })
            {
                game.Files[At(race, 0)] = BuildPap([("cbem_pose03_1lp", 0)], model: race);
                game.Files[At(race, 1)] = BuildPap([("cbem_pose03_1st", 0)], model: race);
            }
            game.Files[At(1101, 2)] = BuildPap([("cbem_pose05_1lp", 0)], model: 1101);
            game.Files[At(1101, 3)] = BuildPap([("cbem_pose05_1st", 0)], model: 1101);
            return game;
        }
        Dictionary<string, string> PoseFive(AnimationConversionPlan plan, string race)
            => SlotOptions(plan.Result.Groups.Single(g => g.Name == $"Standing idle ({race})"))["Standing idle 5"];

        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{At(1101, 1)}}}":"m_start.pap","{{{At(1201, 0)}}}":"f_loop.pap","{{{At(1201, 1)}}}":"f_start.pap"}}""");
        mod.File("m_start.pap", BuildPap([("cbem_pose03_1st", 0)], model: 1101));
        mod.File("f_loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 1201));
        mod.File("f_start.pap", BuildPap([("cbem_pose03_1st", 0)], model: 1201));
        var game = LalafellGame();
        game.Files[PapLoadTable.FilePath] = LoadTable(names, (1201, names[2], 1101), (1201, names[3], 1101));
        var plan = Planner(game).Plan(mod.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.True(!plan.HasBlockers, string.Join(" ", plan.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { At(1101, 3) }, PoseFive(plan, "Lalafell Male").Keys.ToArray());
        Assert.Equal(new[] { At(1101, 2) }, PoseFive(plan, "Lalafell Female").Keys.ToArray());

        using var followed = new TempDir();
        Definition(followed, $$$"""{"Files":{"{{{Loop3}}}":"loop.pap","{{{At(1101, 1)}}}":"m_start.pap"}}""");
        followed.File("loop.pap", BuildPap([("cbem_pose03_1lp", 0)]));
        followed.File("m_start.pap", BuildPap([("cbem_pose03_1st", 0)], model: 1101));
        game = LalafellGame();
        game.Files[PapLoadTable.FilePath] = LoadTable(names, (1101, names[0], 101));
        var along = Planner(game).Plan(followed.Path, SlotGroupRequest(ConversionOutputMode.InPlace));
        Assert.True(!along.HasBlockers, string.Join(" ", along.Diagnostics.Select(d => d.Message)));
        Assert.Equal(new[] { At(1101, 3) }, PoseFive(along, "Lalafell Male").Keys.ToArray());
        Assert.Equal(new[] { Loop5, At(1101, 2) }.Order().ToArray(), PoseFive(along, "Midlander Male").Keys.Order().ToArray());
    }

    /// <summary>Havok saves through a temporary file: where that is refused, the plan names the file and race and goes on.</summary>
    private static void RetargetSaveFailureStaysWithItsFile()
    {
        using var mod = new TempDir();
        Definition(mod, $$$"""{"Files":{"{{{Loop3}}}":"c0101\\loop.pap"}}""");
        mod.File("c0101/loop.pap", BuildPap([("cbem_pose03_1lp", 0)], model: 101));
        var game = Game();
        foreach (var race in new ushort[] { 801, 1101, 1201 })
            game.Files[Pap(race, "emote/pose03_loop").GamePath] = BuildPap([("cbem_pose03_1lp", 0)], model: race);
        var retargeter = new FakeRetargeter
        {
            Fails = race => race switch
            {
                801  => new IOException("Could not open the Havok output file."),
                1101 => new UnauthorizedAccessException("Access is denied."),
                _    => null,
            },
        };
        var plan = new AnimationConversionPlanner(game, _ => null, retargeter).Plan(mod.Path,
            new AnimationConversionRequest([BodyLocation(Loop3)], AnimationOperation.Retarget, ConversionOutputMode.AddToMod, "test")
            {
                SourceRace = 101,
                TargetRaces = [801, 1101, 1201],
            });
        Assert.Equal(2, plan.Diagnostics.Count(d => d is { Code: "retarget_failed", IsBlocker: true }));
        Assert.Equal(new[] { Loop3, Pap(1201, "emote/pose03_loop").GamePath }.Order().ToArray(), Keys(plan));
    }

    private static FakeGame Game()
    {
        var game = new FakeGame();
        // Like the game's: the default idle also holds an additive hit reaction.
        game.Files[Idle0] = BuildPap([("cbna_add_dmg_f", 0), ("cbnm_id0", 0)]);
        game.Files["chara/action/normal/idle.tmb"] = ActionTimeline("cbnm_id0");
        game.Files["chara/action/emote/pose03_loop.tmb"] = ActionTimeline("cbem_pose03_1lp");
        game.Files["chara/action/emote/pose05_loop.tmb"] = ActionTimeline("cbem_pose05_1lp");
        game.Files[Loop3] = BuildPap([("cbem_pose03_1lp", 0)]);
        game.Files[Start3] = BuildPap([("cbem_pose03_1st", 0)]);
        game.Files[Loop5] = BuildPap([("cbem_pose05_1lp", 0)]);
        game.Files[Start5] = BuildPap([("cbem_pose05_1st", 0)]);
        return game;
    }

    /// <summary>A PAP whose Havok section is opaque bytes and whose timelines each play their own entry.</summary>
    internal static byte[] BuildPap((string Name, int Face)[] entries, ushort model = 101, int havokSize = 16,
        Func<string, byte[]>? timeline = null)
    {
        const int header = 26;
        var info = header;
        var havok = info + entries.Length * 40;
        var timelines = entries.Select(e => timeline?.Invoke(e.Name) ?? Timeline(e.Name)).ToList();
        var timelineOffset = havok + havokSize;
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        writer.Write("pap "u8);
        writer.Write(0x00020001);
        writer.Write((short)entries.Length);
        writer.Write(model);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write(info);
        writer.Write(havok);
        writer.Write(timelineOffset);
        for (var i = 0; i < entries.Length; i++)
        {
            var name = new byte[32];
            Encoding.ASCII.GetBytes(entries[i].Name).CopyTo(name, 0);
            writer.Write(name);
            writer.Write((short)(entries[i].Face != 0 ? 17 : 0)); // facial animations are type 17
            writer.Write((short)i);
            writer.Write(entries[i].Face);
        }
        writer.Write(Enumerable.Range(0, havokSize).Select(i => (byte)i).ToArray());
        for (var i = 0; i < timelines.Count; i++)
        {
            writer.Write(timelines[i]);
            if (i + 1 < timelines.Count) writer.Write(new byte[(int)((timelineOffset - stream.Position) & 3)]);
        }
        return stream.ToArray();
    }

    /// <summary>
    /// A timeline as the game lays one out: TMDH, TMAL, one actor (TMAC) with one track (TMTR)
    /// playing <paramref name="motion"/> in a C009 (and <paramref name="sound"/> in a C063), then
    /// the id lists and the strings.
    /// </summary>
    internal static byte[] Timeline(string motion, int duration = 40, string? sound = null)
    {
        const int tmal = 28, tmac = 44, tmtr = 72, c009 = 96, c063 = 120;
        var lists = sound == null ? 120 : 152;
        var text = lists + (sound == null ? 6 : 8);
        var name = Encoding.ASCII.GetBytes(motion + "\0");
        var soundName = sound == null ? [] : Encoding.ASCII.GetBytes(sound + "\0");
        var bytes = new byte[text + name.Length + soundName.Length];
        void Item(int at, string magic, int size, short id = -1)
        {
            Encoding.ASCII.GetBytes(magic).CopyTo(bytes, at);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 4), size);
            if (id >= 0) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at + 8), id);
        }
        // Pointers count from their item's start + 8; lists carry their length after the pointer.
        void Pointer(int item, int field, int target, int count = -1)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(item + field), target - (item + 8));
            if (count >= 0) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(item + field + 4), count);
        }

        "TMLB"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), sound == null ? 5 : 6);
        Item(12, "TMDH", 16, 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(12 + 12), (short)duration);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(12 + 14), 3);
        Item(tmal, "TMAL", 16);
        Pointer(tmal, 8, lists, 1);
        Item(tmac, "TMAC", 28, 2);
        Pointer(tmac, 20, lists + 2, 1);
        Item(tmtr, "TMTR", 24, 3);
        Pointer(tmtr, 12, lists + 4, sound == null ? 1 : 2);
        Item(c009, "C009", 24, 4);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(c009 + 12), duration);
        Pointer(c009, 20, text);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists + 2), 3);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists + 4), 4);
        name.CopyTo(bytes, text);
        if (sound != null)
        {
            Item(c063, "C063", 32, 5);
            Pointer(c063, 20, text + name.Length);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(lists + 6), 5);
            soundName.CopyTo(bytes, text + name.Length);
        }
        return bytes;
    }

    /// <summary>A standalone action timeline (bare TMLB) whose C010 entry plays <paramref name="motion"/>.</summary>
    private static byte[] ActionTimeline(string motion)
    {
        var text = Encoding.ASCII.GetBytes(motion + "\0");
        var bytes = new byte[12 + 36 + text.Length];
        "TMLB"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 1);
        "C010"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 36);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12 + 32), 48 - (12 + 8));
        text.CopyTo(bytes, 48);
        return bytes;
    }

    private sealed class FakeRetargeter : IAnimationRetargeter
    {
        public string? Reason { get; init; }
        public string? Source { get; init; }
        public Func<ushort, Exception?> Fails { get; init; } = _ => null;
        public List<RetargetRequest> Requests { get; } = [];
        public int Calls => Requests.Count;
        public string? UnavailableReason => Reason;

        public RetargetedPap Retarget(RetargetRequest request)
        {
            Requests.Add(request);
            if (Fails(request.TargetRace) is { } failure) throw failure;
            return new RetargetedPap(new PapFile(request.Pap).WithModel(request.TargetRace, 0), ["test note"], Source);
        }
    }

    private sealed class FakeGame : IGameFileProvider
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[]? ReadFile(string gamePath) => Files.GetValueOrDefault(GamePath.Normalize(gamePath));
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir(bool create = true)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-anim-" + Guid.NewGuid().ToString("N"));
            if (create) Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Json(string relative, string text) => File(relative, Encoding.UTF8.GetBytes(text));

        public void File(string relative, byte[] bytes)
        {
            var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, bytes);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch (IOException) { }
        }
    }
}
