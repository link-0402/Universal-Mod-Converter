using System.Collections.Immutable;

namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>Source race files rebuilt for a target race, and the race each was made for.</summary>
        private readonly Dictionary<(string File, ushort Race), (byte[] Bytes, ushort Authored)?> _rebuilt = new();

        /// <summary>
        /// The target races get the source race's animation, rebuilt for them, where it is. The
        /// source race keeps its own when adding to this mod, loses it converting in place, and
        /// comes along into a new mod when asked (see <see cref="SourceRaceStays"/>).
        /// </summary>
        private void PlanRetarget(List<Provider> providers)
        {
            var targets = TargetRaces();
            if (targets.Count == 0) { Block("no_target_race", "Choose at least one race other than the source race."); return; }
            if (Retargeter() == null) return;

            foreach (var target in targets)
            foreach (var provider in providers)
                PlaceRetargeted(RetargetedTo(provider, target), withExpression: true);
            // As for a swap: every target race may have been left out (no file of its own in the game,
            // or one in another folder), and the source race's animation would go with nothing in its place.
            if (!SourceRaceStays && _targetFiles.Count == 0 && _lentFiles.Count == 0 && !_plan.HasBlockers)
            {
                Block("nothing_written", "Nothing would be written for the chosen races, yet the source race's animation would " +
                                         "be removed. Choose a race the game has this animation for, or add it to this mod instead.");
                return;
            }
            if (!SourceRaceStays) foreach (var provider in providers) RemoveKey(provider);
            else if (_request.Mode.IsNewMod()) EditAtSource(providers);
            if (_plan.HasBlockers) return;
            DescribeInheritance([.. providers.Select(p => p.Path).DistinctBy(p => p.Location)], targets);
        }

        /// <summary>The retargeter, or null when retargeting cannot run, which blocks the plan.</summary>
        private IAnimationRetargeter? Retargeter()
        {
            if (_owner._retargeter is not { } retargeter) { Block("retarget_unavailable", "Retargeting is not available."); return null; }
            if (retargeter.UnavailableReason is { } reason) { Block("retarget_unavailable", reason); return null; }
            return retargeter;
        }

        /// <summary><paramref name="provider"/>, a source race's file, as <paramref name="target"/>'s: see <see cref="Provider.RetargetedFrom"/>.</summary>
        private static Provider RetargetedTo(Provider provider, ushort target)
            => provider with { Path = provider.Path.WithRace(target), RetargetedFrom = provider.Path.Race };

        /// <summary>
        /// The animation a provider plays: its file, or for a target race, the source race's file
        /// rebuilt for <paramref name="race"/>'s skeleton, the race of the path it goes to, once.
        /// Null when it cannot be had, which is reported.
        /// </summary>
        private byte[]? Content(Provider provider, ushort race)
        {
            if (provider.RetargetedFrom is not { } from) return Local(provider.FullPath);
            var key = (provider.FullPath, race);
            if (!_rebuilt.TryGetValue(key, out var rebuilt)) _rebuilt[key] = rebuilt = Rebuild(provider, from, race);
            return rebuilt?.Bytes;
        }

        private (byte[] Bytes, ushort Authored)? Rebuild(Provider provider, ushort from, ushort target)
        {
            if (Local(provider.FullPath) is not { } bytes) return null;
            ushort authored;
            try
            {
                // Bindings index the skeleton the file was authored for, which is not always the
                // race of the path it is placed at.
                var pap = new PapFile(bytes);
                authored = pap.ModelType == 0 && GenderRaces.Playable.Contains(pap.ModelId) ? pap.ModelId : from;
            }
            catch (InvalidDataException ex)
            {
                Block("invalid_pap", $"{GamePath.Normalize(provider.Key)}: {ex.Message}");
                return null;
            }
            if (authored != from)
                Note("authored_race", $"{GamePath.Normalize(provider.Key)} says it was made for {RaceNames.Describe(authored)}, " +
                                      "so it is rebuilt from a skeleton of that race.");
            if (authored == target) return (bytes, authored);

            if (Retargeter() is not { } retargeter) return null;
            try
            {
                var retargeted = retargeter.Retarget(new RetargetRequest(bytes, authored, target)
                {
                    ModSkeletons = ModSkeletons(),
                    ParentRace = _owner._parentRace,
                });
                if (retargeted.Source is { } source && _sourceNoted.Add(provider.FullPath))
                    Note("retarget_source", $"{GamePath.Normalize(provider.Key)} was made for {source}, which it is rebuilt from.");
                foreach (var note in retargeted.Notes)
                    Warn("retarget_note", $"{provider.Path.Key} ({RaceNames.Name(authored)} to {RaceNames.Name(target)}): {note}");
                foreach (var detail in retargeted.Details)
                    Note("retarget_detail", $"{provider.Path.Key} ({RaceNames.Name(authored)} to {RaceNames.Name(target)}): {detail}");
                return (retargeted.Bytes, authored);
            }
            // Havok saves through a temporary file, which may be refused or fail for one animation alone.
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Block("retarget_failed", $"{GamePath.Normalize(provider.Key)} → {RaceNames.Describe(target)}: {ex.Message}");
                return null;
            }
        }

        /// <summary>Source files whose skeleton was already named.</summary>
        private readonly HashSet<string> _sourceNoted = new(StringComparer.OrdinalIgnoreCase);

        private ImmutableArray<ModSkeleton>? _modSkeletons;

        /// <summary>
        /// Every race's base skeleton the mod replaces, in any of its containers, the default
        /// one first: the retargeter's first choice for the source, and the target race's
        /// skeleton wherever the mod has one. Paths that lead nowhere are left out.
        /// </summary>
        private ImmutableArray<ModSkeleton> ModSkeletons()
        {
            if (_modSkeletons is { } known) return known;
            var found = ImmutableArray.CreateBuilder<ModSkeleton>();
            foreach (var container in _mod.Containers)
            foreach (var (key, local) in container.FileEntries())
            {
                if (!PapPath.TryParseBaseSkeleton(key, out var race)) continue;
                string full;
                try { full = _context.Folder.Resolve(GamePath.ToLocal(local)); }
                catch (InvalidDataException) { continue; }
                if (File.Exists(full) && Local(full) is { } bytes) found.Add(new ModSkeleton(race, container.Label, bytes));
            }
            _modSkeletons = found.ToImmutable();
            return _modSkeletons.Value;
        }

        /// <summary>What was done to a target race's file, built for <paramref name="race"/>, for the file list.</summary>
        private string RebuiltReason(Provider provider, ushort race)
            => _rebuilt.GetValueOrDefault((provider.FullPath, race)) is { } rebuilt && rebuilt.Authored != race
                ? $"rebuilt for {RaceNames.Name(race)} from {RaceNames.Name(rebuilt.Authored)}"
                : "copied, already made for this race";

        /// <summary>
        /// A target race's animation where the source race's is, in the same container, in the file
        /// the race loads (see <see cref="CopyPath"/>). Where the game has no file for it to load,
        /// a file written for it would never be asked for, and none is.
        /// </summary>
        private void PlaceRetargeted(Provider provider, bool withExpression)
        {
            var own = provider.Path;
            if (Game(Loaded(own).GamePath) == null)
            {
                Warn("no_race_file", LoadTable != null
                    ? $"The game has no {own.Key} for {RaceNames.Describe(own.Race)}, so none is written for it."
                    : $"{RaceNames.Describe(own.Race)} has no {own.Key} of its own in the game and plays the one of a race " +
                      "it inherits from, so none is written for it.");
                return;
            }
            if (CopyPath(provider, own) is not { } destination) return;
            if (!_written.TryGetValue((provider.FullPath, destination.GamePath), out var written))
            {
                if (Content(provider, destination.Race) is not { } content) return;
                if (withExpression)
                {
                    if (WithExpression(content, destination) is not { } expressed) return;
                    content = expressed;
                }
                written = (Write(content, AtSourceLocal(provider, destination.Race), provider, RebuiltReason(provider, destination.Race)),
                    AnimationConversionPlan.Hash(content));
                _written[(provider.FullPath, destination.GamePath)] = written;
            }
            MapRetargeted(provider, destination, written.Local, written.Hash);
        }

        /// <summary>The name of a provider's file where it is: its own, or for a target race, the source race's with the race swapped for <paramref name="race"/>.</summary>
        private static string AtSourceLocal(Provider provider, ushort race)
            => provider.RetargetedFrom is { } from
                ? RaceLocal(GamePath.ToLocal(provider.Local), from, race)
                : GamePath.ToLocal(provider.Local);

        private void MapRetargeted(Provider provider, PapPath destination, string local, string hash)
        {
            // Two target races may load the same file.
            if (!_targetFiles.Add((provider.Container.Address, destination.GamePath))) return;
            var container = Result.GetContainer(provider.Container.Address);
            // The source's own key gives way to its copy without a word: it would have gone anyway.
            MapFile(container, destination.GamePath, local, warn: destination.GamePath != GamePath.Normalize(provider.Key));
            _plan.Outputs.Add(new AnimationOutput(container.Label, destination.GamePath, local, hash));
            _plan.Changes.Add(new PlanChange("Retarget", container.Label, GamePath.Normalize(provider.Key), destination.GamePath));
        }

        private static string RaceLocal(string local, ushort from, ushort to)
        {
            var token = $"c{from:D4}";
            var index = local.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (index >= 0) return local[..index] + $"c{to:D4}" + local[(index + token.Length)..];
            return Path.Combine(Path.GetDirectoryName(local) ?? string.Empty, $"c{to:D4}", Path.GetFileName(local));
        }
    }
}
