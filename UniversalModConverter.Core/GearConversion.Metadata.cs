using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class GearConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>The source's EQDP entries in the mod's default container, by race, once they were asked for.</summary>
        private Dictionary<ushort, ushort>? _modEqdp;

        /// <summary>Effective source EQDP entry: the mod's default container overrides vanilla.</summary>
        private ushort? SourceEqdp(ushort race)
        {
            if ((_modEqdp ??= ModEqdp()).TryGetValue(race, out var entry)) return entry;
            return Game(_src.Slot.EqdpFile(race)) is { } bytes ? GameMetadata.ReadEqdp(bytes, _src.SetId) : null;
        }

        /// <summary>Reads <see cref="_modEqdp"/>; of several entries for a race the first counts.</summary>
        private Dictionary<ushort, ushort> ModEqdp()
        {
            var entries = new Dictionary<ushort, ushort>();
            foreach (var manipulation in _mod.Default.ManipulationEntries())
                if (GearManipulations.IsEqdpFor(manipulation, _src, null) && IsRaceEntry(manipulation, out var race) &&
                    Json.TryGetInt(manipulation["Manipulation"]!["Entry"], out var entry))
                    entries.TryAdd(race, (ushort)entry);
            return entries;
        }

        /// <summary>
        /// The race whose source model the game shows <paramref name="race"/>: its own, or the
        /// first one down its fallback chain the source has a model for. Null when that is not known.
        /// </summary>
        private ushort? SourceModelRace(ushort race)
        {
            for (ushort? current = race; current is { } r; current = GenderRaces.ModelFallback(r))
            {
                if (SourceEqdp(r) is not { } entry) return null;
                if (GameMetadata.EqdpHasModel(entry, _src.Slot)) return r;
            }
            return null;
        }

        /// <summary>The normalized paths of the target the output redirects, each with the containers that do, in their order.</summary>
        private Dictionary<string, List<ModContainer>> TargetHolders(PenumbraMod result)
        {
            var prefix = _tgt.Root + "/";
            var holders = new Dictionary<string, List<ModContainer>>(StringComparer.Ordinal);
            foreach (var container in result.Containers)
            foreach (var key in container.FileEntries().Select(e => e.Key).Concat(container.SwapEntries().Select(e => e.Key)))
            {
                var path = GamePath.Normalize(key);
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (!holders.TryGetValue(path, out var list)) holders[path] = list = [];
                if (list.LastOrDefault() != container) list.Add(container);
            }
            return holders;
        }

        /// <summary>
        /// Whether the output ships a material of the target named for <paramref name="race"/>,
        /// which is what the material half of an EQDP entry makes the game look for.
        /// </summary>
        /// <param name="shipped">The paths of the target the output redirects.</param>
        private bool ShipsRaceMaterial(IEnumerable<string> shipped, ushort race)
        {
            var prefix = $"{_tgt.Root}/material/";
            var token = $"c{race:D4}";
            return shipped.Any(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(".mtrl", StringComparison.Ordinal) &&
                                    Path.GetFileName(k).Contains(token, StringComparison.Ordinal));
        }

        /// <param name="keepSource">
        /// Also keep the source item's own entry next to the converted one. Their identities
        /// differ (a different set or slot), so neither takes the other's place.
        /// </param>
        private void RetargetManipulations(PenumbraMod result, bool keepUnrelated, bool keepSource = false)
        {
            var seen = new HashSet<(ContainerAddress, string)>();
            ReplaceManipulations(result, keepUnrelated, "item", (original, manipulation, kept, converted) =>
            {
                var outcome = GearManipulations.Retarget(manipulation, _src, _tgt, _sourceVariant, TargetVariants);
                switch (outcome.Kind)
                {
                    case RetargetKind.Unrelated:
                        if (keepUnrelated) kept.Add(manipulation);
                        break;
                    case RetargetKind.OtherVariant:
                        if (keepUnrelated) kept.Add(manipulation);
                        else _plan.Changes.Add(new PlanChange("Metadata", original.Label,
                            GearManipulations.Describe(manipulation), "dropped (other source variant)"));
                        break;
                    case RetargetKind.NotTransferable:
                        // A lost extra skeleton can stop physics; the other entries mean nothing in the new slot.
                        Warn(Json.StringEquals(manipulation["Type"], "Est") ? "est_not_transferable" : "metadata_not_transferable",
                            $"{original.Label}: {outcome.Reason}");
                        if (keepUnrelated) kept.Add(manipulation);
                        break;
                    case RetargetKind.Retargeted:
                        if (keepSource) kept.Add(manipulation);
                        foreach (var item in outcome.Results)
                        {
                            // Of several entries that come to the same identity, the first counts.
                            if (seen.Add((original.Address, GearManipulations.Identity(item)))) converted.Add(item);
                            _plan.Changes.Add(new PlanChange("Metadata", original.Label,
                                GearManipulations.Describe(manipulation), GearManipulations.Describe(item)));
                        }
                        break;
                }
            });
        }

        /// <summary>
        /// Gives every container of the result the entries <paramref name="sort"/> keeps of its
        /// manipulations, then those it converts them to, which win over kept ones of the same identity.
        /// </summary>
        /// <param name="convertedBy">What the converted entries belong to, for the warning about a replaced one.</param>
        /// <param name="sort">Called with the source's container, one manipulation, and the lists of kept and of converted entries.</param>
        private void ReplaceManipulations(PenumbraMod result, bool keepUnrelated, string convertedBy,
            Action<ModContainer, JsonObject, List<JsonNode?>, List<JsonObject>> sort)
        {
            foreach (var original in _mod.Containers)
            {
                // In a run of several conversions the result already holds what the earlier ones
                // made of the metadata, which must survive this one. In place, that list is this
                // conversion's input (for a single conversion it is the source's own). A new mod
                // retargets the source's entries and adds them to whatever the result holds.
                var container = result.GetContainer(original.Address);
                var input = keepUnrelated ? container : original;
                if (input.Manipulations == null) continue;
                var kept = new List<JsonNode?>();
                if (!keepUnrelated && container.Manipulations is { } earlier) kept.AddRange(earlier);
                var converted = new List<JsonObject>();
                foreach (var manipulation in input.ManipulationEntries())
                    sort(original, manipulation, kept, converted);

                var identities = converted.Select(GearManipulations.Identity).ToHashSet(StringComparer.Ordinal);
                var merged = new JsonArray();
                foreach (var node in kept)
                    if (node is JsonObject existing && identities.Contains(GearManipulations.Identity(existing)))
                        Warn("metadata_replaced",
                            $"{original.Label}: {GearManipulations.Describe(existing)} is replaced by the converted {convertedBy}'s entry.");
                    else merged.Add(node?.DeepClone());
                foreach (var item in converted) merged.Add(item);

                if (merged.Count > 0) container.Node["Manipulations"] = merged;
                else container.Node.Remove("Manipulations");
            }
        }

        /// <summary>
        /// Adds the source item's vanilla metadata for the target wherever it differs from
        /// the target's vanilla metadata and the mod does not define it explicitly.
        /// </summary>
        private void InjectDefaults(PenumbraMod result)
        {
            if (_race != null)
            {
                InjectRaceDefaults(result);
                return;
            }

            var defaults = result.Default;
            var existing = defaults.ManipulationEntries().Select(GearManipulations.Identity).ToHashSet(StringComparer.Ordinal);
            var added = new List<JsonObject>();
            InjectEqdp(result, Add);
            InjectEqpAndGmp(Add);
            InjectEst(Add);
            InjectImc(Add);
            if (added.Count == 0) return;
            var manipulations = defaults.GetOrCreateManipulations();
            foreach (var manipulation in added) manipulations.Add(manipulation);

            void Add(JsonObject manipulation, string note)
            {
                if (!existing.Add(GearManipulations.Identity(manipulation))) return;
                added.Add(manipulation);
                _plan.Changes.Add(new PlanChange("Metadata", "Default", note, GearManipulations.Describe(manipulation)));
            }
        }

        /// <summary>
        /// EQDP: which races have their own model and material for the slot. Races the output
        /// ships a model for are marked as having one, or the game never asks for the file and
        /// loads the model of the race it falls back to instead (an item with no female model
        /// shows the male one). A race the source had no model for saw the mod that way, through
        /// its fallback; where the target has a model of its own for it, that is switched off so
        /// the race keeps falling back to the converted one. Every other race keeps the target's.
        /// </summary>
        /// <param name="add">Adds an entry to the default container; one for a model only options hold goes to those instead.</param>
        private void InjectEqdp(PenumbraMod result, Action<JsonObject, string> add)
        {
            var shipped = TargetHolders(result);
            foreach (var race in GenderRaces.Playable)
            {
                var holders = shipped.GetValueOrDefault(GamePath.Normalize(GearSlots.ModelPath(_tgt, race)));
                ushort bits;
                string note;
                if (holders != null)
                {
                    // The source's own entry says whether its materials are per race; without a
                    // model bit it says nothing, so the shipped files decide.
                    bits = SourceEqdp(race) is { } source &&
                           GameMetadata.EqdpHasModel(GameMetadata.RepositionEqdp(source, _src.Slot, _tgt.Slot), _tgt.Slot)
                        ? GameMetadata.EqdpBits(GameMetadata.RepositionEqdp(source, _src.Slot, _tgt.Slot), _tgt.Slot)
                        : (ushort)(2 | (ShipsRaceMaterial(shipped.Keys, race) ? 1 : 0));
                    note = $"{RaceNames.Name(race)} model shipped by the mod";
                }
                else if (SourceModelRace(race) is { } shown && shown != race &&
                         shipped.TryGetValue(GamePath.Normalize(GearSlots.ModelPath(_tgt, shown)), out var fallbackHolders))
                {
                    // A material of the race's own is only looked for when the output ships one.
                    holders = fallbackHolders;
                    bits = (ushort)(SourceEqdp(race) is { } source &&
                                    (GameMetadata.EqdpBits(GameMetadata.RepositionEqdp(source, _src.Slot, _tgt.Slot), _tgt.Slot) & 1) != 0 &&
                                    ShipsRaceMaterial(shipped.Keys, race) ? 1 : 0);
                    note = $"{RaceNames.Name(race)} shows the mod's {RaceNames.Name(shown)} model";
                }
                else continue;

                var targetBits = Game(_tgt.Slot.EqdpFile(race)) is { } bytes
                    ? GameMetadata.EqdpBits(GameMetadata.ReadEqdp(bytes, _tgt.SetId), _tgt.Slot)
                    : (ushort)0;
                if (bits == targetBits) continue;

                var entry = GearManipulations.Eqdp(_tgt, race, (ushort)(bits << _tgt.Slot.EqdpShift()));
                if (holders.Any(c => c.Address.IsDefault))
                {
                    add(entry, note);
                    continue;
                }

                // The model only exists while its option is on, and so must the entry: pointing the
                // game at a file nobody provides would make the item disappear for that race.
                foreach (var holder in holders)
                {
                    var own = holder.GetOrCreateManipulations();
                    var identity = GearManipulations.Identity(entry);
                    if (own.OfType<JsonObject>().Any(m => GearManipulations.Identity(m) == identity)) continue;
                    own.Add(entry.DeepClone());
                    _plan.Changes.Add(new PlanChange("Metadata", holder.Label, note, GearManipulations.Describe(entry)));
                }
            }
        }

        /// <summary>EQP / GMP: visibility of other slots and the visor, only meaningful for the same slot.</summary>
        private void InjectEqpAndGmp(Action<JsonObject, string> add)
        {
            if (_src.Slot.HasEqp() && _tgt.Slot == _src.Slot && Game(GameMetadata.EqpFile) is { } eqp)
            {
                var source = GameMetadata.ReadExpandedEntry(eqp, _src.SetId, GameMetadata.DefaultEqpEntry);
                if (source != GameMetadata.ReadExpandedEntry(eqp, _tgt.SetId, GameMetadata.DefaultEqpEntry))
                    add(GearManipulations.Eqp(_tgt, source), "source visibility flags");
            }
            else if (_src.Slot.HasEqp() && _tgt.Slot != _src.Slot)
                Warn("eqp_not_transferable",
                    $"Visibility flags (EQP) of the {_src.Slot} slot do not apply to the {_tgt.Slot} slot; the target keeps its own.");

            if (_src.Slot.HasGmp() && _tgt.Slot.HasGmp() && Game(GameMetadata.GmpFile) is { } gmp)
            {
                var source = GameMetadata.ReadExpandedEntry(gmp, _src.SetId, 0);
                if (source != GameMetadata.ReadExpandedEntry(gmp, _tgt.SetId, 0))
                    add(GearManipulations.Gmp(_tgt, source), "source visor settings");
            }
        }

        /// <summary>EST: extra skeletons (physics bones) for heads and bodies.</summary>
        private void InjectEst(Action<JsonObject, string> add)
        {
            if (_src.Slot.EstFile() is { } estFile && Game(estFile) is { } est)
            {
                var transferable = _tgt.Slot.EstType() == _src.Slot.EstType();
                foreach (var race in GenderRaces.Playable)
                {
                    ushort source = 0, target = 0;
                    try
                    {
                        ExtraSkeletonTable.TryGet(est, race, _src.SetId, out source);
                        if (transferable) ExtraSkeletonTable.TryGet(est, race, _tgt.SetId, out target);
                    }
                    catch (InvalidDataException) { break; }

                    if (source == target) continue;
                    if (!transferable)
                    {
                        Warn("est_not_transferable",
                            $"The source uses an extra skeleton that the {_tgt.Slot} slot cannot load; physics bones may not move.");
                        break;
                    }
                    add(GearManipulations.Est(_tgt, race, source), "source extra skeleton");
                }
            }
        }

        /// <summary>IMC: every target variant shows the source variant's material set and attributes.</summary>
        private void InjectImc(Action<JsonObject, string> add)
        {
            foreach (var variant in TargetVariants)
            {
                var vanilla = _targetImc.TryGetValue(variant, out var entry) ? entry : (ImcEntry?)null;
                var wanted = _sourceEntry with { SoundId = vanilla?.SoundId ?? _sourceEntry.SoundId };
                if (vanilla == wanted) continue;
                add(GearManipulations.Imc(_tgt, variant, wanted), $"source variant {_sourceVariant}");
            }
        }

        private void RetargetImcGroups(PenumbraMod result)
        {
            // Every race of an item shares its IMC entries, and the groups that switch them. They stay
            // as they are, and a new mod keeps the item's for as long as it has the converted model,
            // which every variant of the item shows.
            if (_race != null)
            {
                if (!EditsSourceMod)
                    foreach (var group in result.Groups.Where(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, null)))
                        _context.KeepGroup(PenumbraMod.Serialize(group.Node), RaceTargetModel);
                return;
            }
            var added = new List<ModGroup>();
            foreach (var group in result.Groups)
            {
                if (!group.IsImc) continue;
                if (GearManipulations.ImcGroupMatches(group.Node, _src, _sourceVariant))
                {
                    // A Penumbra IMC group carries exactly one identifier, so one group cannot
                    // drive two items. Keeping the source means the converted item needs its own
                    // copy, which is the one place additive mode cannot share a toggle.
                    var node = KeepsSource ? Duplicate(group, result) : group.Node;
                    var identifier = (JsonObject)node["Identifier"]!;
                    identifier["PrimaryId"] = Json.SameKindNumber(identifier["PrimaryId"], _tgt.SetId);
                    identifier["EquipSlot"] = _tgt.Slot.EquipSlotName();
                    identifier["ObjectType"] = _tgt.Slot.ImcObjectType();
                    identifier["Variant"] = Json.SameKindNumber(identifier["Variant"], TargetVariant);
                    if (TargetVariants.Count > 1) node["AllVariants"] = true;
                    // With OnlyAttributes the group would now give the target the game's entry of its
                    // own, whose folder holds none of the converted materials, so it sets them all
                    // (but the sound, which stays the target's as in InjectDefaults).
                    if (Json.TryGetBool(node["OnlyAttributes"], out var only) && only && GearLook.GroupEntry(node, _sourceVanilla) is { } look)
                    {
                        node["OnlyAttributes"] = false;
                        node["DefaultEntry"] = (_targetImc.TryGetValue(TargetVariant, out var own) ? look with { SoundId = own.SoundId } : look).ToJson();
                    }
                    _plan.Changes.Add(new PlanChange("IMC group", group.Name, Describe(_src), Describe(_tgt with { Variant = TargetVariant })));
                    if (KeepsSource)
                    {
                        KeepOrder(group, node, result);
                        added.Add(new ModGroup(node, result.Groups.Count + added.Count));
                        Warn("additive_imc_group_duplicated",
                            $"'{group.Name}' controls the IMC attributes of a single item, so the converted item " +
                            "got its own copy of it. Everything else stays under the original's options, but these " +
                            "attributes are toggled separately.");
                    }
                }
            }

            result.Groups.AddRange(added);
        }

        /// <summary>
        /// Of groups with the same priority the later one wins, and the copy of an IMC group comes last. One that sets
        /// the item's IMC entry after the original won over it, so the copy goes one priority below, where being last
        /// still puts it above everything the original won over. With such groups on both sides there is no place for it.
        /// </summary>
        private void KeepOrder(ModGroup original, JsonObject copy, PenumbraMod result)
        {
            var priority = Json.GetInt(copy["Priority"], 0);
            var rivals = result.Groups.Where(g => !g.IsImc && Json.GetInt(g.Node["Priority"], 0) == priority &&
                g.Containers.Any(c => c.ManipulationEntries().Any(m => GearManipulations.ImcGroupCovers(copy, m)))).ToList();
            if (rivals.All(g => g.Index < original.Index)) return;
            if (rivals.Any(g => g.Index < original.Index))
                Warn("imc_group_order",
                    $"'{original.Name}' sits between option groups of the same priority that set the same IMC entry. The converted " +
                    "item's copy of it comes after them all, so it wins over the ones that won over the original. Give those a " +
                    "higher priority in Penumbra if the converted item looks different.");
            else copy["Priority"] = priority - 1;
        }

        /// <summary>A copy of an IMC group with its own identity, ready to be retargeted.</summary>
        private static JsonObject Duplicate(ModGroup group, PenumbraMod result)
        {
            var node = (JsonObject)group.Node.DeepClone();
            node["Id"] = Guid.NewGuid().ToString();
            node["Name"] = UniqueGroupName(result, group.Name);
            foreach (var option in (node["Options"] as JsonArray)?.OfType<JsonObject>() ?? [])
                option["Id"] = Guid.NewGuid().ToString();
            return node;
        }

        /// <summary>Penumbra identifies a group by name in its UI, so the copy needs its own.</summary>
        private static string UniqueGroupName(PenumbraMod result, string name)
        {
            var taken = result.Groups.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var candidate = $"{name} (converted)";
            for (var i = 2; taken.Contains(candidate); i++) candidate = $"{name} (converted {i})";
            return candidate;
        }
    }
}
