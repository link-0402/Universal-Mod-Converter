using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services.Animations;

/// <summary>
/// Retargets a PAP with the game's own Havok runtime, the way XIV Instant Edit does:
/// <list type="number">
/// <item>The skeleton the animation was made for is found among the game's, the mod's own and
/// the installed skeleton mods' (see <see cref="SkeletonMatcher.ChooseSource"/>): animations bind
/// bones by index, and most are made for a skeleton mod with far more bones than the game's.</item>
/// <item>Every body animation is sampled on it, which shows the bones it really moves.</item>
/// <item>The target race gets the smallest standard skeleton with those bones, or the mod's own
/// skeleton for it (see <see cref="SkeletonMatcher.ChooseTarget"/>).</item>
/// <item>Each frame is moved onto it with <see cref="SkeletonRetarget"/>, rebuilt, spline-compressed
/// when the original was compressed (in any encoding) and left uncompressed when it was
/// interleaved, serialized, and then decoded again and compared frame by frame.</item>
/// </list>
/// Facial animations bind to face skeletons and are kept unchanged.
/// <para>
/// Called from a background thread. Native work runs on the framework thread in batches of a
/// few milliseconds so the game keeps running.
/// </para>
/// </summary>
internal sealed class HavokAnimationRetargeter(HavokAnimation havok, SkeletonLibrary skeletons, IFramework framework) : IAnimationRetargeter
{
    public string? UnavailableReason => havok.UnavailableReason;

    public RetargetedPap Retarget(RetargetRequest request)
    {
        if (framework.IsInFrameworkUpdateThread)
            throw new InvalidOperationException("Animations cannot be retargeted on the framework thread.");
        if (UnavailableReason is { } reason) throw new InvalidOperationException(reason);

        var pap = new PapFile(request.Pap);
        var bindings = pap.BodyEntries.Select(e => (int)e.Entry.Binding).Distinct().Order().ToList();
        if (bindings.Count == 0) throw new InvalidDataException("The file has no body animation.");
        var channels = Run(() => HavokAnimation.ReadChannels(pap.Havok, bindings));
        var live = skeletons.LivePaths(GenderRaces.Playable);
        var source = FindSource(request, channels, live);

        // A rebuild for another race converts the clip as the game converts a borrowed one and plants the feet (an additive clip neither).
        var job = Run(() => new RetargetJob(havok, pap, bindings, source.Candidate.Skeleton, request.SourceRace != request.TargetRace));
        try
        {
            Run(job.CheckRoundTrip);
            while (!Tick(job.ScanBatch)) { }
            var (target, standards, unportable) = FindTarget(request, job.MovingBones(), live);
            // No game file tracks n_root, and with a track the races that play the file converted lose n_hara's
            // translation: a sitting pose floats (Instant Edit, measured in game 2026-11-20). The game plays the
            // track at weight 0, so leaving it out changes nothing else.
            Run(() => job.Target(target.Candidate.Skeleton, unportable.Add(RetargetJob.Root)));
            while (!Tick(job.SampleBatch)) { }
            if (job.HeldAtRest.Count > 0)
                job.Notes.Add(RetargetNotes.HeldAtRest(job.HeldAtRest));

            byte[] saved;
            var compress = havok.CanCompress;
            while (true)
            {
                saved = Run(() => job.Build(compress));
                Run(() => job.BeginValidation(saved));
                try
                {
                    while (!Tick(job.ValidateBatch)) { }
                    break;
                }
                catch (InvalidDataException ex) when (compress)
                {
                    // Spline compression is lossy; if it strays too far, keep the exact frames.
                    job.Details.Add($"Compression was not accurate enough ({ex.Message}); the animation is stored uncompressed.");
                    compress = false;
                }
            }
            if (!havok.CanCompress && job.HadCompressedSource)
                job.Details.Add("The game's animation compressor was not found; the animation is stored uncompressed and is larger.");

            var output = new PapFile(pap.ReplaceHavok(saved)).WithModel(request.TargetRace, pap.ModelType);
            // A target skeleton that has every bone the animation moves is only worth a detail.
            var targetNotes = RetargetNotes.TargetNotes(target, standards, request.TargetRace).ToList();
            var complete = target.Missing.IsEmpty;
            return new RetargetedPap(output, [.. RetargetNotes.RivalNotes(source, request.SourceRace), .. complete ? [] : targetNotes, .. job.Notes],
                RetargetNotes.SourceText(source.Candidate, request.SourceRace))
            {
                Details = [.. complete ? targetNotes : [], .. job.Details],
            };
        }
        finally
        {
            Run(() =>
            {
                job.Dispose();
                return true;
            });
        }
    }

    private T Run<T>(Func<T> action) => framework.RunOnFrameworkThread(action).GetAwaiter().GetResult();

    private void Run(Action action) => framework.RunOnFrameworkThread(action).GetAwaiter().GetResult();

    private bool Tick(Func<bool> batch) => framework.RunOnTick(batch, delayTicks: 1).GetAwaiter().GetResult();

    // ── Skeletons ───────────────────────────────────────────────────────────

    /// <summary>
    /// The skeleton the animation was made for: first among the mod's own, and the game's and the
    /// installed ones of the race it was made for and the races it inherits from; only when none
    /// of those fits, among every other race's too.
    /// </summary>
    private SourceChoice FindSource(RetargetRequest request, List<AnimationChannels> channels, IReadOnlyDictionary<ushort, string> live)
    {
        var race = request.SourceRace;
        var lineage = new List<ushort>();
        for (ushort? current = race; current is { } r && !lineage.Contains(r); current = request.ParentRace(r)) lineage.Add(r);

        var game = skeletons.Game(race, live);
        var candidates = skeletons.Mod(request.ModSkeletons);
        candidates.AddRange(lineage.Select(r => r == race ? game : skeletons.Game(r, live)).OfType<SkeletonCandidate>());
        candidates.AddRange(skeletons.Installed(lineage, live));
        if (SkeletonMatcher.ChooseSource(channels, candidates, race, game?.Skeleton, request.ParentRace) is { } near) return near;

        var others = GenderRaces.Playable.Where(r => !lineage.Contains(r)).ToList();
        candidates.AddRange(others.Select(r => skeletons.Game(r, live)).OfType<SkeletonCandidate>());
        candidates.AddRange(skeletons.Installed(others, live));
        return SkeletonMatcher.ChooseSource(channels, candidates, race, game?.Skeleton, request.ParentRace)
               ?? throw new InvalidDataException(RetargetNotes.NoSource(channels, candidates.Count, skeletons.SearchedMods));
    }

    /// <summary>
    /// The skeleton the target race gets, the standards it had to choose from, and the bones it
    /// leaves without a track: the one the mod itself has for the race, which is what the race
    /// plays the result on, and which keeps every bone; otherwise the smallest standard skeleton
    /// of the race with every bone the animation moves, which leaves out the game's bones that
    /// skeleton mods keep at other indices (see <see cref="SkeletonMatcher.UnportableBones"/>).
    /// </summary>
    private (TargetChoice Choice, ImmutableArray<SkeletonStandard> Standards, ImmutableHashSet<string> Unportable) FindTarget(
        RetargetRequest request, IReadOnlySet<string> moving, IReadOnlyDictionary<ushort, string> live)
    {
        var race = request.TargetRace;
        if (skeletons.Mod(request.ModSkeletons.Where(s => s.Race == race)).FirstOrDefault() is { } own)
            return (new TargetChoice(own, null, SkeletonMatcher.Missing(own.Skeleton, moving)), [], []);
        var game = skeletons.Game(race, live) ?? throw new InvalidDataException($"The game has no skeleton for {RaceNames.Describe(race)}.");
        var installed = skeletons.Installed([race], live);
        var standards = SkeletonMatcher.Standards(game, installed);
        return (SkeletonMatcher.ChooseTarget(standards, moving), [.. standards.Select(s => s.Standard)],
            SkeletonMatcher.UnportableBones(game.Skeleton, installed.Select(c => c.Skeleton)));
    }
}
