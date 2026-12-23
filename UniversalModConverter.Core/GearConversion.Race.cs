using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class GearConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>A race conversion: the route that reshapes the model from the source race to the target race.</summary>
        private RacialDeformationPlan? _route;

        /// <summary>
        /// A race conversion of head gear: the game's extra skeleton for the source race, which the
        /// target race gets an EST entry for beside its model; null when the mod's own entries or
        /// the game's entry for the target race already say what it loads.
        /// </summary>
        private ushort? _raceSkeleton;

        private const string HumanPbdPath = "chara/xls/boneDeformer/human.pbd";

        private string RaceSourceModel => GamePath.Normalize(GearSlots.ModelPath(_src, _race!.Value.Source));

        private string RaceTargetModel => GamePath.Normalize(GearSlots.ModelPath(_src, _race!.Value.Target));

        /// <summary>
        /// Checks that the mod ships a model of its own for the source race, and finds the route
        /// in the game's race tree that reshapes it for the target race. False when it blocks.
        /// </summary>
        private bool PrepareRaceConversion()
        {
            var (from, to) = _race!.Value;
            if (!_files.ContainsKey(RaceSourceModel))
            {
                Block("race_model_missing", _swaps.ContainsKey(RaceSourceModel)
                    ? $"The mod swaps the {RaceNames.Name(from)} model of {Describe(_src)} to another file, which cannot be " +
                      "reshaped for another race."
                    : $"This mod has no {RaceNames.Name(from)} model for {Describe(_src)}, so there is nothing to convert.");
                return false;
            }

            if (Game(HumanPbdPath) is not { } pbd)
            {
                Block("pbd_missing", "human.pbd could not be read, so the model cannot be reshaped for another race.");
                return false;
            }
            try { _route = RacialDeformationPlan.Create(new HumanPbd(pbd), from, to); }
            catch (InvalidDataException ex)
            {
                Block("pbd_invalid", $"human.pbd cannot be used ({ex.Message}), so the model cannot be reshaped for {RaceNames.Name(to)}.");
                return false;
            }
            return true;
        }

        /// <summary>
        /// Reshapes a model of the source race for the target race the way the game's race tree
        /// (human.pbd) deforms one into the other, as a hair or face conversion does. Bones the tree
        /// does not list, such as an extra skeleton's, follow the bone they hang from.
        /// </summary>
        private byte[] Reshape(string origin, byte[] data)
        {
            var (from, to) = _race!.Value;
            try
            {
                var model = MdlFile.Read(data);
                var report = MdlRaceConverter.Convert(model, _route!.Materialize(model.Bones));
                var output = model.Write();
                _plan.Changes.Add(new PlanChange("Model", origin, RaceNames.Name(from),
                    $"reshaped for {RaceNames.Name(to)} ({report.VertexCount} vertices)"));
                var unresolved = report.BoneResolutions.Where(r => r.Strategy == BoneResolutionStrategy.Identity)
                    .Select(r => r.Bone).Distinct().Order(StringComparer.Ordinal).ToList();
                if (unresolved.Count > 0)
                    Warn("race_bones_unresolved",
                        $"{origin}: {string.Join(", ", unresolved)} {(unresolved.Count == 1 ? "is" : "are")} in neither the game's race " +
                        $"tree nor below a bone that is, so the parts weighted to {(unresolved.Count == 1 ? "it" : "them")} keep their " +
                        $"{RaceNames.Name(from)} shape.");
                if (report.SkippedMeshes > 0)
                    Warn("race_mesh_unskinned",
                        $"{origin}: {report.SkippedMeshes} {(report.SkippedMeshes == 1 ? "mesh hangs" : "meshes hang")} on no bones and " +
                        $"cannot be reshaped, so {(report.SkippedMeshes == 1 ? "it keeps its" : "they keep their")} {RaceNames.Name(from)} " +
                        $"shape and place while the rest of the model fits {RaceNames.Name(to)}.");
                return output;
            }
            catch (UnsupportedMdlVersionException ex)
            {
                Block("unsupported_mdl_version",
                    $"{origin}: {ex.Message} Re-export the model with a current tool to convert it to another race.");
            }
            catch (MdlConversionException ex)
            {
                Block(ex.Code, $"{origin}: {ex.Message}");
            }
            catch (InvalidDataException ex)
            {
                Block("malformed_mdl", $"{origin} cannot be reshaped: {ex.Message}");
            }
            return data;
        }

        /// <summary>
        /// Head gear with physics loads the extra skeleton its EST entry names, from a folder of each
        /// race's own, and a model weighted to that skeleton's bones does not show on a race without
        /// it. The target race loads what the source race does: what the mod's entries say, else the
        /// game's skeleton for the item (the target's own when the game gives it one). A skeleton
        /// the target race has none of is copied to its folder from the source race's, the mod's
        /// files first, then the game's.
        /// </summary>
        private void PlanRaceSkeletons()
        {
            if (_src.Slot.EstFile() is not { } estFile) return;
            var (from, to) = _race!.Value;
            ushort gameSource = 0, gameTarget = 0;
            if (Game(estFile) is { } est)
            {
                try
                {
                    ExtraSkeletonTable.TryGet(est, from, _src.SetId, out gameSource);
                    ExtraSkeletonTable.TryGet(est, to, _src.SetId, out gameTarget);
                }
                catch (InvalidDataException ex)
                {
                    Warn("est_invalid", $"{estFile} cannot be read ({ex.Message}), so the extra skeleton is not carried over.");
                    return;
                }
            }

            // The mod's own entries for the source race go to the target race (see RaceManipulations).
            var skeletons = new SortedSet<ushort>();
            foreach (var container in _mod.Containers)
            foreach (var manipulation in container.ManipulationEntries())
                if (GearManipulations.IsEstFor(manipulation, _src) && IsRaceEntry(manipulation, out var race) && race == from &&
                    Json.TryGetInt(manipulation["Manipulation"]!["Entry"], out var entry) && entry != 0)
                    skeletons.Add((ushort)entry);

            // Without one in the default option, the source race loads the game's.
            if (EstEntry(_mod.Default, from) == null && EstEntry(_mod.Default, to) == null && gameTarget == 0 && gameSource != 0)
            {
                _raceSkeleton = gameSource;
                skeletons.Add(gameSource);
            }

            foreach (var skeleton in skeletons) ProvideRaceSkeleton(skeleton);

            // What the target race loads by itself comes along as well: the skeletons the mod's entries for it name, where
            // no converted entry takes their place, and the game's own, whose files the mod may replace.
            foreach (var container in _mod.Containers)
                if (EstEntry(container, from) == null && EstEntry(container, to) is { } own && own != 0)
                    EnqueueSkeleton(to, own);
            if (EstEntry(_mod.Default, from) == null && EstEntry(_mod.Default, to) == null && gameTarget != 0)
                EnqueueSkeleton(to, gameTarget);
        }

        /// <summary>An entry names a skeleton, not a file, so what the mod ships of it is brought along here.</summary>
        private void EnqueueSkeleton(ushort race, ushort skeleton)
        {
            var folder = GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)!;
            foreach (var path in _files.Keys.Concat(_swaps.Keys))
                if (path.StartsWith(folder, StringComparison.Ordinal))
                    Enqueue(path);
        }

        /// <summary>Makes sure the target race has extra skeleton <paramref name="skeleton"/>; see <see cref="PlanRaceSkeletons"/>.</summary>
        private void ProvideRaceSkeleton(ushort skeleton)
        {
            var (from, to) = _race!.Value;
            var kind = ExtraSkeletons.Of(_src.Slot)!;
            var name = $"{kind.Letter}{skeleton:D4}";
            var target = kind.Skeleton(to, skeleton);
            if (_files.ContainsKey(target) || _swaps.ContainsKey(target) || Game(target) != null)
            {
                EnqueueSkeleton(to, skeleton);
                return;
            }

            var sourceFolder = kind.Directory(from, skeleton);
            var shipped = _files.Keys.Concat(_swaps.Keys).Where(p => p.StartsWith(sourceFolder, StringComparison.Ordinal)).ToList();
            foreach (var path in shipped) _map[path] = RaceSkeletonPath(path, from, to);
            foreach (var path in new[] { kind.Skeleton(from, skeleton), kind.Physics(from, skeleton) })
                if (!shipped.Contains(path) && Game(path) is { } bytes)
                {
                    _generated[path] = bytes;
                    _map[path] = RaceSkeletonPath(path, from, to);
                }

            if (!_map.ContainsKey(kind.Skeleton(from, skeleton)))
            {
                Warn("extra_skeleton_missing",
                    $"The item loads extra skeleton {name}, which neither the mod nor the game has for " +
                    $"{RaceNames.Name(from)} or {RaceNames.Name(to)}; the model may not show for {RaceNames.Name(to)}.");
                return;
            }
            _plan.Changes.Add(new PlanChange("Extra skeleton", "Default", $"{RaceNames.Name(from)} {name}",
                $"copied for {RaceNames.Name(to)}, who has none"));
            Warn("race_skeleton_copied",
                $"{RaceNames.Name(to)} has no extra skeleton {name} of its own, so the {RaceNames.Name(from)} one is copied " +
                "for it: the model shows, but the bones it moves keep their " + RaceNames.Name(from) + " positions.");
        }

        /// <summary>A path in one race's extra skeleton folder, moved to another race's.</summary>
        private string RaceSkeletonPath(string path, ushort from, ushort to)
            => ExtraSkeletons.Of(_src.Slot) is { } kind
                ? path.Replace($"c{from:D4}/skeleton/", $"c{to:D4}/skeleton/", StringComparison.OrdinalIgnoreCase)
                    .Replace($"_c{from:D4}{kind.Letter}", $"_c{to:D4}{kind.Letter}", StringComparison.OrdinalIgnoreCase)
                : path;

        /// <summary>Whether a manipulation is the item's EQDP or EST entry for one race, and for which.</summary>
        private bool IsRaceEntry(JsonObject manipulation, out ushort race)
        {
            race = 0;
            if (!GearManipulations.IsEqdpFor(manipulation, _src, null) && !GearManipulations.IsEstFor(manipulation, _src)) return false;
            var m = (JsonObject)manipulation["Manipulation"]!;
            return GenderRaces.TryParse(Json.GetString(m["Race"]), Json.GetString(m["Gender"]), out race);
        }

        /// <summary>The extra skeleton a container's EST entry gives the item for <paramref name="race"/>, or null.</summary>
        private ushort? EstEntry(ModContainer container, ushort race)
        {
            foreach (var manipulation in container.ManipulationEntries())
                if (GearManipulations.IsEstFor(manipulation, _src) && IsRaceEntry(manipulation, out var own) && own == race &&
                    Json.TryGetInt(manipulation["Manipulation"]!["Entry"], out var entry))
                    return (ushort)entry;
            return null;
        }

        /// <summary>
        /// The metadata of a race conversion. The item's IMC entries, visibility and visor flags and
        /// part toggles apply to every race, so they stay as they are (and a new mod takes them
        /// along). The source race's EQDP and EST entries, which tell the game whether the race has
        /// a model of its own and which extra skeleton it loads, are given to the target race in the
        /// same option; converted in place, the source race's go with its model.
        /// </summary>
        private void RaceManipulations(PenumbraMod result, bool keepUnrelated)
        {
            var (from, to) = _race!.Value;
            ReplaceManipulations(result, keepUnrelated, "model", (original, manipulation, kept, converted) =>
            {
                if (!IsRaceEntry(manipulation, out var race))
                {
                    if (keepUnrelated || GearManipulations.Retarget(manipulation, _src, _src, _sourceVariant, [_sourceVariant]).Kind
                        != RetargetKind.Unrelated)
                        kept.Add(manipulation);
                    return;
                }
                if (race != from)
                {
                    // A new mod is about the target race, whose own skeleton goes on applying to it.
                    if (keepUnrelated || race == to && GearManipulations.IsEstFor(manipulation, _src))
                        kept.Add(manipulation);
                    return;
                }

                var copy = (JsonObject)manipulation.DeepClone();
                var (raceName, gender) = GenderRaces.Names(to);
                copy["Manipulation"]!["Race"] = raceName;
                copy["Manipulation"]!["Gender"] = gender;
                converted.Add(copy);
                if (keepUnrelated && KeepsSource) kept.Add(manipulation);
                _plan.Changes.Add(new PlanChange("Metadata", original.Label, GearManipulations.Describe(manipulation),
                    GearManipulations.Describe(copy) + (keepUnrelated && !KeepsSource ? " (moved with the model)" : string.Empty)));
            });
        }

        /// <summary>
        /// The entries the target race needs to load the converted model: an EQDP entry with the
        /// model bit, without which the game never asks for the race's own model and shows it the one
        /// of the race it falls back to, and the EST entry of the extra skeleton the source race loads
        /// (see <see cref="PlanRaceSkeletons"/>). Like the model, they go where it is: the default
        /// option, or each option that holds it.
        /// </summary>
        private void InjectRaceDefaults(PenumbraMod result)
        {
            var to = _race!.Value.Target;
            var holders = result.Containers.Where(c => Redirects(c, RaceTargetModel)).ToList();
            if (holders.Count == 0) return;
            if (holders.Any(c => c.Address.IsDefault)) holders = [result.Default];

            var shift = _src.Slot.EqdpShift();
            var vanilla = Game(_src.Slot.EqdpFile(to)) is { } bytes
                ? GameMetadata.EqdpBits(GameMetadata.ReadEqdp(bytes, _src.SetId), _src.Slot)
                : (ushort)0;
            foreach (var holder in holders)
            {
                var own = holder.ManipulationEntries().LastOrDefault(m => GearManipulations.IsEqdpFor(m, _src, to));
                if (own != null)
                {
                    // The mod's entry, or the source race's given to the target, must still let it load its model.
                    if (Json.TryGetInt(own["Manipulation"]!["Entry"], out var entry) && !GameMetadata.EqdpHasModel((ushort)entry, _src.Slot))
                    {
                        own["Manipulation"]!["Entry"] = Json.SameKindNumber(own["Manipulation"]!["Entry"], entry | 2 << shift);
                        _plan.Changes.Add(new PlanChange("Metadata", holder.Label, $"{RaceNames.Name(to)} model shipped by the mod",
                            GearManipulations.Describe(own)));
                    }
                }
                else if ((vanilla & 2) == 0)
                    Add(holder, GearManipulations.Eqdp(_src, to, (ushort)((vanilla | 2) << shift)), $"{RaceNames.Name(to)} model shipped by the mod");

                if (_raceSkeleton is { } skeleton && EstEntry(holder, to) == null)
                    Add(holder, GearManipulations.Est(_src, to, skeleton), $"{RaceNames.Name(_race.Value.Source)} extra skeleton");
            }

            void Add(ModContainer holder, JsonObject manipulation, string note)
            {
                holder.GetOrCreateManipulations().Add(manipulation);
                _plan.Changes.Add(new PlanChange("Metadata", holder.Label, note, GearManipulations.Describe(manipulation)));
            }
        }
    }
}
