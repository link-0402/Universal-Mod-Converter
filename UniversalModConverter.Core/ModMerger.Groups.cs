using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public static partial class ModMerger
{
    /// <summary>Penumbra's limit for a multi-selection group.</summary>
    private const int MaxMultiOptions = 32;

    private sealed partial class Builder
    {
        private void MergeGroups()
        {
            var baseGroups = _result.Groups.Count;
            // What the lower pack's groups change and how they rank, before merging mixes the two packs.
            var imc = ImcEntries(_result).Concat(ImcEntries(overlay)).ToList();
            var layers = _result.Groups
                .Select(g => new Layer(g.Name, g.Node, g.Index) { LowerRank = Rank(g.Node, g.Index), Held = Combined(Content(g, imc)) }).ToList();

            foreach (var group in overlay.Groups)
            {
                var match = _result.Groups.Take(baseGroups).FirstOrDefault(g =>
                    string.Equals(g.Name, group.Name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(g.Type, group.Type, StringComparison.OrdinalIgnoreCase));
                Layer layer;
                if (match != null && TryMerge(match, group))
                {
                    _groupsMerged++;
                    var merged = _result.Groups[match.Index];
                    layer = layers[match.Index];
                    layer.Node = merged.Node;
                    if (!merged.IsImc) (layer.Held, layer.Changes) = Shares(merged.Containers.Select(c => c.Node));
                    // A merged IMC group is the top pack's.
                    else (layer.Held, layer.Changes) = ([], Combined(Content(merged, imc)));
                }
                else
                {
                    var added = Append(group);
                    layers.Add(layer = new Layer(added.Name, added.Node, added.Index) { Changes = Combined(Content(added, imc)) });
                }
                layer.TopRank ??= Rank(group.Node, group.Index);
            }

            if (baseGroups > 0 && RaiseTopLayers(layers))
                _notes.Add($"Groups from '{OverlayName}' were given a higher priority than those of '{BaseName}', " +
                           "so its options win when options of both are enabled.");
        }

        /// <summary>
        /// A group of the merged mod, or an option of a multi-select group: several can be on together, and then the highest
        /// wins. Of equal priorities the larger <paramref name="place"/> does, which is the later group or the earlier option.
        /// </summary>
        private sealed class Layer(string name, JsonObject node, int place)
        {
            public string Name { get; } = name;
            public JsonObject Node { get; set; } = node;

            /// <summary>Where it stands now.</summary>
            public (int Priority, int Place) Rank => Builder.Rank(Node, place);

            /// <summary>Where it stood in the lower pack, and in the top pack; null for a pack without it.</summary>
            public (int Priority, int Place)? LowerRank { get; init; }
            public (int Priority, int Place)? TopRank { get; set; }

            /// <summary>What it still has from the lower pack, and what the top pack changes in it (see <see cref="Combined"/>).</summary>
            public Dictionary<string, string?> Held { get; set; } = [];
            public Dictionary<string, string?> Changes { get; set; } = [];
        }

        private static (int Priority, int Place) Rank(JsonObject node, int place) => (Json.GetInt(node["Priority"], 0), place);

        /// <summary>Each game path and metadata entry a container changes, and what it has there.</summary>
        private static IEnumerable<(string Key, string? Value)> Content(JsonObject container)
            => new[] { "Files", "FileSwaps" }
                .SelectMany(property => (container[property] as JsonObject)?.Select(e =>
                    (GamePath.Normalize(e.Key), (string?)$"{property} {GamePath.NormalizeLocal(Json.GetString(e.Value) ?? string.Empty)}")) ?? [])
                .Concat((container["Manipulations"] as JsonArray)?.OfType<JsonObject>()
                    .Select(m => (GearManipulations.Identity(m), (string?)m.ToJsonString())) ?? []);

        /// <summary>
        /// Every game path and metadata entry an option of <paramref name="group"/> changes; an IMC group changes the entries of
        /// <paramref name="imc"/> it covers, which can be those of every variant, to what its options make of them.
        /// </summary>
        private static IEnumerable<(string Key, string? Value)> Content(ModGroup group, IEnumerable<JsonObject> imc)
            => group.IsImc
                ? imc.Where(m => GearManipulations.ImcGroupCovers(group.Node, m)).Append(GroupImc(group)).Select(m => (GearManipulations.Identity(m), (string?)null))
                : group.Containers.SelectMany(c => Content(c.Node));

        /// <summary>What is at each path and entry; null where that differs from option to option.</summary>
        private static Dictionary<string, string?> Combined(IEnumerable<(string Key, string? Value)> content)
        {
            var combined = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var (key, value) in content)
                combined[key] = !combined.TryGetValue(key, out var other) || other == value ? value : null;
            return combined;
        }

        /// <summary>What merged containers still have from the lower pack, and what the top pack put into them.</summary>
        private (Dictionary<string, string?> Lower, Dictionary<string, string?> Top) Shares(IEnumerable<JsonObject> containers)
        {
            var fromTop = containers.SelectMany(c => Content(c).Select(e => (Entry: e, Top: _fromTop.Contains((c, e.Key))))).ToLookup(e => e.Top, e => e.Entry);
            return (Combined(fromTop[false]), Combined(fromTop[true]));
        }

        /// <summary>Whether it matters which of the two wins: they have something different at one path or entry.</summary>
        private static bool Clash(Dictionary<string, string?> one, Dictionary<string, string?> other)
        {
            if (one.Count > other.Count) (one, other) = (other, one);
            return one.Any(e => other.TryGetValue(e.Key, out var value) && (value == null || value != e.Value));
        }

        /// <summary>The IMC entries a mod's options and IMC groups name.</summary>
        private static IEnumerable<JsonObject> ImcEntries(PenumbraMod mod)
            => mod.Containers.SelectMany(c => c.ManipulationEntries()).Where(m => Json.StringEquals(m["Type"], "Imc"))
                .Concat(mod.Groups.Where(g => g.IsImc).Select(GroupImc));

        private static JsonObject GroupImc(ModGroup group)
            => new() { ["Type"] = "Imc", ["Manipulation"] = group.Node["Identifier"]?.DeepClone() ?? new JsonObject() };

        /// <summary>
        /// Puts what the top pack added above what the lower pack had, in the top pack's own order. One that was merged goes along
        /// only where its place there would let something else win over what the top pack changes in it: raising it takes the
        /// lower pack's content in it along, which can change which of the lower pack's own files wins. Returns whether the
        /// priorities had to go up for that.
        /// </summary>
        private bool RaiseTopLayers(List<Layer> layers)
        {
            // What each has to be above for what the top pack changes in it to win: those whose content from the lower pack
            // would hide it, and the top pack's own that it wins over there.
            var top = layers.Where(l => l.TopRank != null).ToList();
            var hiding = top.ToDictionary(t => t, t => layers.Where(l => l != t && Clash(l.Held, t.Changes)).ToHashSet());
            var below = top.ToDictionary(t => t, t => top.Where(l => t.TopRank!.Value.CompareTo(l.TopRank!.Value) > 0 &&
                                                                     Clash(l.Changes, t.Changes)).ToHashSet());
            static bool Outranks(Layer layer, Layer other) => layer.Rank.CompareTo(other.Rank) > 0;

            var raised = top.Where(t => t.LowerRank == null).ToList();
            bool Loses(Layer layer) => hiding[layer].Concat(below[layer]).Any(l => raised.Contains(l) || Outranks(l, layer));
            while (top.Find(t => !raised.Contains(t) && Loses(t)) is { } loser) raised.Add(loser);
            if (raised.Count == 0) return false;

            var kept = layers.Except(raised).ToList();
            var offset = kept.Count == 0 ? 0 : Math.Max(0, kept.Max(l => l.Rank.Priority) + 1 - raised.Min(l => l.TopRank!.Value.Priority));
            var last = (Priority: int.MinValue, Place: int.MinValue);
            foreach (var layer in LowestFirst(raised, hiding, below))
            {
                // Of equal priorities the place decides, and one that was merged has the lower pack's.
                var priority = Math.Max(layer.TopRank!.Value.Priority + offset, layer.Rank.Place > last.Place ? last.Priority : last.Priority + 1);
                layer.Node["Priority"] = priority;
                last = layer.Rank;
            }

            // One that wins over nothing more than it would where the lower pack had it goes back there.
            bool Idles(Layer layer) => layer.LowerRank is { } was && layer.Rank.CompareTo(was) > 0 &&
                !hiding[layer].Concat(below[layer]).Any(l => Outranks(layer, l) && l.Rank.CompareTo(was) > 0);
            while (raised.Find(Idles) is { } idle) idle.Node["Priority"] = idle.LowerRank!.Value.Priority;

            static string Names(IEnumerable<Layer> named) => string.Join(", ", named.Select(l => $"'{l.Name}'"));
            foreach (var layer in raised)
            {
                var winning = hiding[layer].Union(below[layer]).Where(l => Outranks(l, layer)).ToList();
                if (winning.Count > 0)
                    _notes.Add($"Where both change the same file, '{layer.Name}' loses to {Names(winning)}, the other way " +
                               $"round from '{OverlayName}' alone: no order in the merged mod suits every file they share.");

                // Where raising turned two of the lower pack's own around, over a file both still have.
                var passed = layers.Where(l => layer.LowerRank is { } was && l.LowerRank is { } above && above.CompareTo(was) > 0 &&
                                               Outranks(layer, l) && Clash(l.Held, layer.Held)).ToList();
                if (passed.Count > 0)
                    _notes.Add($"'{layer.Name}' now wins over {Names(passed)} where both change the same " +
                               $"file, the other way round from '{BaseName}', so that what '{OverlayName}' changes in it wins.");
            }
            return offset > 0;
        }

        /// <summary>
        /// The layers in the order they go above each other, by rank where nothing decides it. Where some have to be above
        /// each other in a circle, what the top pack changes stays above the lower pack's content before its own order counts.
        /// </summary>
        private static IEnumerable<Layer> LowestFirst(List<Layer> layers, Dictionary<Layer, HashSet<Layer>> hiding, Dictionary<Layer, HashSet<Layer>> below)
        {
            var left = layers.OrderBy(l => l.TopRank).ToList();
            while (left.Count > 0)
            {
                var among = left;
                bool Free(Layer layer, Dictionary<Layer, HashSet<Layer>> under) => !among.Exists(under[layer].Contains);
                var next = left.Find(l => Free(l, hiding) && Free(l, below));
                if (next == null)
                {
                    // Every one left has to be above another. Those with the fewest under them, however far down, are a circle.
                    among = left.Select(Under).MinBy(u => u.Count)!;
                    next = among.Find(l => Free(l, hiding)) ?? among[0];
                }
                left.Remove(next);
                yield return next;
            }

            List<Layer> Under(Layer layer)
            {
                var found = new HashSet<Layer>();
                var pending = new Queue<Layer>([layer]);
                while (pending.TryDequeue(out var at))
                    foreach (var other in left.Where(l => hiding[at].Contains(l) || below[at].Contains(l)))
                        if (found.Add(other)) pending.Enqueue(other);
                return left.Where(found.Contains).ToList();
            }
        }

        private bool TryMerge(ModGroup target, ModGroup group)
        {
            if (group.IsImc) return TryMergeImc(target, group);
            if (group.IsCombining) return TryMergeCombining(target, group);

            var options = target.Options.ToList();
            var incoming = group.Options.ToList();
            var unmatched = incoming.Count(o => FindOption(options, o) == null);
            if (group.IsMulti && options.Count + unmatched > MaxMultiOptions)
            {
                _notes.Add($"'{group.Name}' could not be merged: together the two would have more than " +
                           $"{MaxMultiOptions} options, so the one from '{OverlayName}' was added as its own group.");
                return false;
            }

            // In a multi-select group several options are on at once, so what the top pack adds and
            // changes goes above the lower pack's to win where both are on, and the added ones it
            // starts with on start on here too.
            var isMulti = group.IsMulti;
            Layer OptionLayer(JsonObject option, int index, (int, int)? lowerRank)
                => new($"{target.Name} / {Json.GetString(option["Name"])}", option, -index) { LowerRank = lowerRank };
            var layers = options.Select((o, i) => OptionLayer(o, i, Rank(o, -i))).ToList();
            Json.TryGetULong(target.Node["DefaultSettings"], out var defaults);
            Json.TryGetULong(group.Node["DefaultSettings"], out var incomingDefaults);
            var mergedDefaults = defaults;

            if (target.Node["Options"] is not JsonArray array) target.Node["Options"] = array = [];
            for (var i = 0; i < incoming.Count; i++)
            {
                var option = incoming[i];
                Layer layer;
                if (FindOption(options, option) is { } existing)
                {
                    var index = options.IndexOf(existing);
                    MergeContainer(target.Containers[index], Remapped(option));
                    MapId(option, existing);
                    layer = layers[index];
                }
                else
                {
                    var clone = Remapped(option);
                    FreshId(clone);
                    if (isMulti && i < 64 && (incomingDefaults >> i & 1) != 0) mergedDefaults |= 1UL << array.Count;
                    foreach (var (key, _) in Content(clone)) _fromTop.Add((clone, key));
                    layers.Add(layer = OptionLayer(clone, array.Count, null));
                    array.Add(clone);
                    _topNodes.Add(clone);
                }
                layer.TopRank ??= Rank(option, -i);
            }

            if (isMulti)
            {
                foreach (var layer in layers) (layer.Held, layer.Changes) = Shares([layer.Node]);
                RaiseTopLayers(layers);
            }
            if (mergedDefaults != defaults) target.Node["DefaultSettings"] = mergedDefaults;
            MapId(group.Node, target.Node);
            Rebuild(target);
            _notes.Add($"Merged the '{group.Name}' options of both modpacks.");
            return true;
        }

        private bool TryMergeImc(ModGroup target, ModGroup group)
        {
            if (!JsonNode.DeepEquals(target.Node["Identifier"], group.Node["Identifier"])) return false;
            if (JsonNode.DeepEquals(target.Node, group.Node)) return true;
            if (IsSet(target.Node, "AllVariants") && !IsSet(group.Node, "AllVariants"))
            {
                // Merged, the other variants would lose their options; on its own, the top pack's wins for its variant.
                _notes.Add($"'{group.Name}' is for every variant of the item in '{BaseName}' and for only one in '{OverlayName}', " +
                           $"so the one from '{OverlayName}' was added as its own group. It decides that variant, and the one from " +
                           $"'{BaseName}' the others.");
                return false;
            }

            // The top pack's attributes win, under the lower pack's IDs: those are what the lower
            // pack's conditions refer to, and references to the top pack's are mapped onto them.
            var clone = (JsonObject)group.Node.DeepClone();
            TakeId(clone, target.Node);
            // It stays on the lower pack's page, as every merged group does.
            if (target.Node["Page"] is { } page) clone["Page"] = page.DeepClone();
            else clone.Remove("Page");
            var options = (clone["Options"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            // Options pair by name, as in every other group, so a reordered or missing option does
            // not hand its ID to another one, then by the attributes they switch.
            var unmatched = target.Options.ToList();
            var pairs = new JsonObject?[options.Count];
            foreach (var find in new Func<JsonObject, JsonObject?>[]
                     {
                         o => FindOption(unmatched, o),
                         o => unmatched.Find(u => IsSet(o, "IsDisableSubMod")
                             ? IsSet(u, "IsDisableSubMod")
                             : ImcMask(o) != 0 && ImcMask(o) == ImcMask(u) && !IsSet(u, "IsDisableSubMod")),
                     })
                for (var i = 0; i < options.Count; i++)
                    if (pairs[i] == null && (pairs[i] = find(options[i])) is { } pair)
                        unmatched.Remove(pair);
            for (var i = 0; i < options.Count; i++)
            {
                TakeId(options[i], pairs[i]);
                _topNodes.Add(options[i]);
            }
            KeepImcOptions(group.Name, clone, options, unmatched);

            _result.Groups[target.Index] = new ModGroup(clone, target.Index);
            _topNodes.Add(clone);
            _conflicts.Add(new MergeConflict($"IMC attributes of '{group.Name}'", group.Name, OverlayName));
            return true;
        }

        /// <summary>
        /// Adds the lower pack's IMC options the top pack has no counterpart for to the merged group. Penumbra drops an
        /// option that switches an attribute another one does, or a second one that disables the group, and refuses the
        /// whole mod when a condition names it, so such an option is left out here and its references go to that other one.
        /// </summary>
        private void KeepImcOptions(string name, JsonObject merged, List<JsonObject> options, List<JsonObject> unmatched)
        {
            var kept = 0;
            var leftOut = new List<string>();
            foreach (var option in unmatched)
            {
                var other = options.Find(o => IsSet(o, "IsDisableSubMod") && IsSet(option, "IsDisableSubMod") ||
                                              (ImcMask(o) & ImcMask(option)) != 0);
                if (other == null)
                {
                    var clone = (JsonObject)option.DeepClone();
                    if (merged["Options"] is not JsonArray array) merged["Options"] = array = [];
                    array.Add(clone);
                    options.Add(clone);
                    kept++;
                    continue;
                }
                leftOut.Add($"'{Json.GetString(option["Name"])}'");
                if (Json.GetString(option["Id"]) is not { } id) continue;
                // The option left out no longer needs its ID.
                if (Json.GetString(other["Id"]) is { } otherId) _baseIdRemap[id] = otherId;
                else other["Id"] = id;
            }
            if (kept > 0)
                _notes.Add($"The '{name}' IMC options only '{BaseName}' has were kept in the merged group.");
            if (leftOut.Count > 0)
                _notes.Add($"'{name}' lost {string.Join(", ", leftOut)} of '{BaseName}': options of '{OverlayName}' switch the same " +
                           "attributes, and Penumbra allows only one for each.");
        }

        private static int ImcMask(JsonObject option) => Json.GetInt(option["AttributeMask"], 0) & 0x3FF;

        private static bool IsSet(JsonObject node, string property) => Json.TryGetBool(node[property], out var value) && value;

        /// <summary>
        /// Notes the lower pack's IMC groups that decide an entry the top pack sets by default. A group wins over the
        /// default, and taking the group away would take its options, so this can only be said.
        /// </summary>
        private void NoteHiddenImcEntries()
        {
            var entries = overlay.Default.ManipulationEntries()
                .Where(m => Json.StringEquals(m["Type"], "Imc") &&
                            !overlay.Groups.Any(g => g.IsImc && GearManipulations.ImcGroupCovers(g.Node, m))).ToList();
            foreach (var group in _result.Groups.Where(g => g.IsImc && !_topNodes.Contains(g.Node)))
            {
                var entry = ImcEntry.FromJson(group.Node["DefaultEntry"]);
                var variants = entries.Where(m => GearManipulations.ImcGroupCovers(group.Node, m) &&
                                                  ImcEntry.FromJson(m["Manipulation"]!["Entry"]) != entry)
                    .Select(m => Json.GetInt(m["Manipulation"]!["Variant"], 0)).Distinct().Order().ToList();
                if (variants.Count > 0)
                    _notes.Add($"'{group.Name}' from '{BaseName}' decides the item's look (IMC entry) for variant {string.Join(", ", variants)}, " +
                               $"which '{OverlayName}' sets differently by default: in Penumbra a group wins over the default.");
            }
        }

        private bool TryMergeCombining(ModGroup target, ModGroup group)
        {
            var names = target.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToList();
            var incoming = group.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToList();
            if (!names.SequenceEqual(incoming, StringComparer.OrdinalIgnoreCase) ||
                target.Containers.Count != group.Containers.Count)
            {
                _notes.Add($"'{group.Name}' combines different options in each modpack, so the one from " +
                           $"'{OverlayName}' was added as its own group.");
                return false;
            }

            for (var i = 0; i < group.Containers.Count; i++)
                MergeContainer(target.Containers[i], Remapped(group.Containers[i].Node));
            MapId(group.Node, target.Node);
            foreach (var (option, existing) in group.Options.Zip(target.Options)) MapId(option, existing);
            _notes.Add($"Merged the '{group.Name}' combinations of both modpacks.");
            return true;
        }

        private static JsonObject? FindOption(IEnumerable<JsonObject> options, JsonObject option)
        {
            var name = Json.GetString(option["Name"]) ?? string.Empty;
            return options.FirstOrDefault(o => string.Equals(Json.GetString(o["Name"]), name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Adds one of the top pack's groups as it is, with its files moved to their merged place, and returns the added one.</summary>
        private ModGroup Append(ModGroup group)
        {
            var node = (JsonObject)group.Node.DeepClone();
            var containers = group.IsCombining ? node["Containers"] as JsonArray
                : group.IsImc ? null
                : node["Options"] as JsonArray;
            if (containers != null)
                for (var i = 0; i < containers.Count; i++)
                    if (containers[i] is JsonObject container)
                        containers[i] = Remapped(container);

            var groupName = group.Name;
            if (_result.Groups.Any(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase)))
            {
                groupName = UniqueGroupName($"{group.Name} ({OverlayName})");
                node["Name"] = groupName;
                _notes.Add($"'{group.Name}' from '{OverlayName}' was added as '{groupName}', since '{BaseName}' " +
                           "has a different group of that name.");
            }

            // Penumbra shows a group with a parent below that parent, whatever its page.
            if (Json.GetString(node["ParentSetting"]) == null && MergedPage(Page(group)) is var page && page != Page(group))
                node["Page"] = page;

            FreshId(node);
            _topNodes.Add(node);
            if (node["Options"] is JsonArray options)
                foreach (var option in options.OfType<JsonObject>())
                {
                    FreshId(option);
                    _topNodes.Add(option);
                }

            var added = new ModGroup(node, _result.Groups.Count);
            _result.Groups.Add(added);
            _groupsAdded++;
            return added;
        }

        private string UniqueGroupName(string candidate)
        {
            var result = candidate;
            for (var i = 2; _result.Groups.Any(g => string.Equals(g.Name, result, StringComparison.OrdinalIgnoreCase)); i++)
                result = $"{candidate} {i}";
            return result;
        }

        private void Rebuild(ModGroup group) => _result.Groups[group.Index] = new ModGroup(group.Node, group.Index);
    }
}
