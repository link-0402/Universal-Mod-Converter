using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>
        /// Every version of the animation that options of the mod hold becomes an option (see
        /// <see cref="AnimationConversionRequest.EveryVersion"/>): each destination gets one
        /// single-select group named after it, "-" first, then an option per version in the mod's
        /// order, named after the option it comes from (see <see cref="OptionNames"/>) and holding
        /// that version renamed for the destination, for every race the option has it for (see
        /// <see cref="PlaceForEveryRace"/>). A location an option does not fill takes Default's
        /// version. The groups outrank the mod's other groups. A version that cannot be renamed for
        /// a destination is left out of that group with a warning instead of holding up the rest.
        /// Each option also holds what its version's files load from the option it comes from (see
        /// <see cref="AddOptionCompanions"/>). The versions stay in their options in the mod the swap edits (see <see cref="Keeps"/>),
        /// so the source emote still plays each of them.
        /// </summary>
        private void PlanVersionGroups(List<Provider> sources)
        {
            if (Versions(sources) is not { } versions) return;
            var fallback = sources.Where(p => p.Container.Address.IsDefault).ToList();
            var names = OptionNames(versions);
            var providers = versions.ToDictionary(v => v.Address, v => VersionProviders(v, sources, fallback));
            var claimed = new Dictionary<string, string>(StringComparer.Ordinal);
            // The files each version's own races play (with Default's, which every option takes).
            var directs = versions.ToDictionary(v => v.Address,
                v => DirectDestinations(sources.Where(p => p.Container.Address == v.Address).Concat(fallback)));
            var priority = ModGroupBuilder.TopPriority(Result) + 1;
            var written = _plan.Files.Count;
            var added = new List<JsonObject>();
            var played = new Dictionary<ModContainer, (List<Provider> Files, List<JsonObject> Options)>();
            foreach (var variant in Variants)
            {
                _destinationLabel = variant.Label;
                var name = NewGroupName(variant.Label);
                var options = new JsonArray { ModGroupBuilder.OffOption() };
                var ownBefore = _ownPlacements;
                foreach (var version in versions)
                {
                    var files = new JsonObject();
                    PlaceForEveryRace(providers[version.Address],
                        new OptionFill(variant, files, $"{name} / {names[version.Address]}", directs[version.Address])
                            { Claimed = claimed, SkipFailed = true });
                    if (files.Count == 0) continue;
                    var option = ModGroupBuilder.Option(names[version.Address], string.Empty, files);
                    options.Add(option);
                    if (!played.TryGetValue(version, out var plays)) played[version] = plays = (providers[version.Address], []);
                    plays.Options.Add(option);
                }
                if (options.Count == 1) continue;
                _plan.Changes.Add(ModGroupBuilder.Add(Result, name, VersionGroupDescription(variant.Label), priority, "Single", 0, options));
                added.Add(Result.Groups[^1].Node);
                if (_ownPlacements == ownBefore) _followerChanges++; // a group of followers only
            }
            foreach (var (version, plays) in played)
                AddOptionCompanions(plays.Files, [version], plays.Options, names[version.Address], moves: false);
            NoteVersionCopies(written, "Every version is written once per emote");
            FinishVersionSource(versions, added);
        }

        /// <summary>
        /// The files of a <paramref name="version"/>: every race with one of its own among the
        /// <paramref name="sources"/>, in race order, each with Default's (<paramref name="fallback"/>) it does not replace.
        /// </summary>
        private static List<Provider> VersionProviders(ModContainer version, List<Provider> sources, List<Provider> fallback)
            =>
            [
                .. sources.Where(p => p.Container.Address == version.Address).GroupBy(p => p.Path.Race).OrderBy(own => own.Key)
                    .SelectMany(own => own.Concat(fallback.Where(p => p.Path.Race == own.Key && own.All(o => o.Path.GamePath != p.Path.GamePath)))),
            ];

        /// <summary>
        /// Every version of the animation that options of the mod hold gets a group of its own (see
        /// <see cref="AnimationConversionRequest.GroupPerVersion"/>): one single-select group for every
        /// race, named after the option the version comes from (see <see cref="OptionNames"/>), "-"
        /// first, then an option for the source emote that plays the version as it is (see
        /// <see cref="SourceEmoteFiles"/>), then an option per destination in the order given, holding
        /// the version renamed for it for every race the version has (see <see cref="PlaceForEveryRace"/>).
        /// A location the version does not fill for a race takes Default's version, as with a group
        /// per emote; a race the version lacks altogether is left out of its group. Two destinations
        /// that load the same file are two options of one group, so both keep it. The groups share one
        /// priority above the mod's other groups; where two of them play the same emote, Penumbra takes
        /// each file from the one lower in the list. A version that cannot be renamed for a destination
        /// is left out of that option with a warning.
        /// <para>
        /// A version alone in a single-select group of the mod it edits, in an option named after the
        /// source emote (the mod is laid out a group per version already), gets no group: its own takes
        /// the destinations as options in name order among the others (see <see cref="SortAddedOptions"/>),
        /// which keep their order, as the group keeps its priority and default option and the version
        /// its own keys (see <see cref="_stayingVersions"/>).
        /// A destination that already names an option there is left out of it, which is said. Every
        /// option a version gets also holds what its files load from its own option (see
        /// <see cref="AddOptionCompanions"/>).
        /// </para>
        /// </summary>
        private void PlanGroupPerVersion(List<Provider> sources, List<Provider> all)
        {
            if (Versions(sources) is not { } versions) return;
            var fallback = sources.Where(p => p.Container.Address.IsDefault).ToList();
            var names = OptionNames(versions);
            var sourceEmote = SourceEmoteOption;
            var priority = ModGroupBuilder.TopPriority(Result) + 1;
            var written = _plan.Files.Count;
            var added = new List<JsonObject>();
            var extended = new HashSet<int>();
            var extendedWithOptions = 0;
            var kept = new Dictionary<string, int>(StringComparer.Ordinal);
            var alone = versions.GroupBy(v => v.Address.Group).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet();
            foreach (var version in versions)
            {
                var providers = VersionProviders(version, sources, fallback);
                var asItIs = SourceEmoteProviders(version, all);
                var group = alone.Contains(version.Address.Group) ? OwnGroupOf(version, sourceEmote) : null;
                if (group != null)
                {
                    extended.Add(version.Address.Group);
                    foreach (var provider in providers.Concat(asItIs))
                        _stayingVersions.Add((provider.Container.Address, GamePath.Normalize(provider.Key)));
                }
                var name = group?.Name ?? NewGroupName(names[version.Address]);
                var taken = group == null
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModGroup.OffOptionName }
                    : group.Options.Select(o => Json.GetString(o["Name"]) ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var options = new List<JsonObject>();
                if (group == null) options.Add(ModGroupBuilder.OffOption());
                var ownBefore = _ownPlacements;
                if (taken.Add(sourceEmote) && SourceEmoteFiles(asItIs, $"{name} / {sourceEmote}") is { Count: > 0 } asItIsFiles)
                    options.Add(ModGroupBuilder.Option(sourceEmote, string.Empty, asItIsFiles));
                var directs = DirectDestinations(providers);
                foreach (var variant in Variants)
                {
                    if (!taken.Add(variant.Label))
                    {
                        kept[variant.Label] = kept.GetValueOrDefault(variant.Label) + 1;
                        continue;
                    }
                    _destinationLabel = variant.Label;
                    var files = new JsonObject();
                    // Without claims: two emotes that load the same file are two options here, and both keep it.
                    PlaceForEveryRace(providers, new OptionFill(variant, files, $"{name} / {variant.Label}", directs) { SkipFailed = true });
                    if (files.Count > 0) options.Add(ModGroupBuilder.Option(variant.Label, string.Empty, files));
                }
                if (options.Count(o => Json.GetString(o["Name"]) != ModGroup.OffOptionName) == 0) continue;
                AddOptionCompanions(asItIs, [version], options, name, moves: group == null && !Keeps, outranks: group == null);
                if (group != null)
                {
                    extendedWithOptions++;
                    ExtendGroup(group, options);
                }
                else
                {
                    _plan.Changes.Add(ModGroupBuilder.Add(Result, name,
                        "Choose the emote this version plays as. Created by Universal Mod Converter.", priority, "Single", 0,
                        new JsonArray([.. options])));
                    added.Add(Result.Groups[^1].Node);
                }
                if (_ownPlacements == ownBefore) _followerChanges++; // a group of followers only
            }
            NoteVersionCopies(written, "Every version is written once for each emote it can play as");
            if (kept.Count > 0)
                Note("options_kept", string.Join(" ", kept.Select(k =>
                    $"'{k.Key}' is already an option in {k.Value} {(k.Value == 1 ? "group" : "groups")}; left as it is.")));
            NoteVersionGroupOrder(added.Count, extendedWithOptions);
            FinishVersionSource(versions, added, extended);
        }

        /// <summary>
        /// The group a version alone in it already has for itself (see <see cref="PlanGroupPerVersion"/>), in the mod
        /// the swap edits: a single-select one, with the version as the option for the source emote. Null when it has none.
        /// </summary>
        private ModGroup? OwnGroupOf(ModContainer version, string sourceEmote)
            => _request.Mode.EditsSourceMod() && version.Group is { IsSingle: true } &&
               string.Equals(Json.GetString(version.Node["Name"]), sourceEmote, StringComparison.OrdinalIgnoreCase)
                ? Result.Groups[version.Address.Group]
                : null;

        /// <summary>
        /// Adds <paramref name="options"/> to a group of the result, sorted in once the run has planned (see
        /// <see cref="SortAddedOptions"/>).
        /// </summary>
        private void ExtendGroup(ModGroup group, List<JsonObject> options)
        {
            if (group.Node["Options"] is not JsonArray existing) group.Node["Options"] = existing = new JsonArray();
            foreach (var option in options) existing.Add(option);
            // A group lists its options as it was built: rebuilt, the result sees the new ones.
            Result.Groups[Result.Groups.IndexOf(group)] = new ModGroup(group.Node, group.Index);
            _context.AddFinalizer(mod => SortAddedOptions(mod, group.Node, options));
            _plan.Changes.Add(new PlanChange("Group", group.Name, "option group",
                $"{options.Count} option(s) added: {string.Join(", ", options.Select(o => Json.GetString(o["Name"])))}"));
        }

        /// <summary>
        /// Says which group wins where several play the same emote, with <paramref name="added"/> new version groups
        /// and <paramref name="extended"/> of the mod's own that took the emotes as options.
        /// </summary>
        private void NoteVersionGroupOrder(int added, int extended)
        {
            if (added + extended <= 1) return;
            if (extended == 0)
            {
                Note("version_groups", $"The {added} version groups share one priority, above the mod's other groups: where two of them play " +
                                       "the same emote, Penumbra takes each file from the one lower in the list.");
                return;
            }
            var fresh = added == 0 ? string.Empty
                : $"The {added} new version {(added == 1 ? "group has a priority" : "groups share one priority")} " +
                  $"above the mod's other groups, so {(added == 1 ? "it wins" : "they win")} over the groups that " +
                  "took the emotes as options. ";
            Note("version_groups", fresh +
                $"The {extended} {(extended == 1 ? "group that took the emotes as options keeps its" : "groups that took the emotes as options keep their")} " +
                "own priority: where two groups of the same priority play the same emote, Penumbra takes each file from the one " +
                "lower in the list.");
        }

        /// <summary>
        /// Once the run has planned, a group that took the emotes as options (see
        /// <see cref="PlanGroupPerVersion"/>) gets each of them (<paramref name="added"/>, one by one)
        /// before the first of its options whose name sorts after its own, as the emote list sorts
        /// names, or last; "-" stays where it is. Its other options keep their order, and its default
        /// stays on the option it was. Done last, like a group moved (see <see cref="NameAsSourceChoice"/>):
        /// until then every option the run's plans address is where it was. Each collection keeps its
        /// choice in it: options that moved are put back by name once the mod is reloaded (see
        /// <see cref="ModGroupLayout"/>).
        /// </summary>
        private static void SortAddedOptions(PenumbraMod mod, JsonObject node, IReadOnlyList<JsonObject> added)
        {
            var index = mod.Groups.FindIndex(g => ReferenceEquals(g.Node, node));
            if (index < 0 || node["Options"] is not JsonArray options) return;
            var selected = Json.TryGetInt(node["DefaultSettings"], out var at) && at >= 0 && at < options.Count ? options[at] : null;
            foreach (var option in added) options.Remove(option);
            foreach (var option in added)
            {
                var name = Json.GetString(option["Name"]) ?? string.Empty;
                var next = options.ToList().FindIndex(o => Json.GetString(o?["Name"]) is { } other && other != ModGroup.OffOptionName &&
                                                           StringComparer.OrdinalIgnoreCase.Compare(other, name) > 0);
                options.Insert(next < 0 ? options.Count : next, option);
            }
            if (selected != null && options.IndexOf(selected) is var now && now != at) node["DefaultSettings"] = now;
            mod.Groups[index] = new ModGroup(node, mod.Groups[index].Index);
        }

        /// <summary>The name the source emote goes by: swaps planned together carry it; one alone says it first in its description.</summary>
        private string SourceEmoteName => _request.SlotGroupName ?? _request.Description.Split(" → ")[0];

        /// <summary>
        /// What the source emote's option and group are named: its own name, as a swap to it names
        /// its option (see <see cref="AnimationConversionRequest.SourceEmoteLabel"/>), where known.
        /// </summary>
        private string SourceEmoteOption => _request.SourceEmoteLabel ?? SourceEmoteName;

        /// <summary>
        /// Everything <paramref name="version"/> holds for the source emote's locations, for every
        /// race, with Default's files for the races it has where it holds none of its own: the files
        /// it plays as the emote it was made for, parts no destination takes included.
        /// </summary>
        private static List<Provider> SourceEmoteProviders(ModContainer version, List<Provider> all)
        {
            var own = all.Where(p => p.RetargetedFrom == null && p.Container.Address == version.Address).ToList();
            var races = own.Select(p => p.Path.Race).ToHashSet();
            return
            [
                .. own,
                .. all.Where(p => p.RetargetedFrom == null && p.Container.Address.IsDefault && races.Contains(p.Path.Race) &&
                                  own.All(o => o.Path.GamePath != p.Path.GamePath)),
            ];
        }

        /// <summary>
        /// The files of a version's option for the source emote (<paramref name="option"/> names it
        /// in the preview): <paramref name="providers"/> (see <see cref="SourceEmoteProviders"/>) at
        /// their own game paths, as they are. The mod it edits keeps its own files; a new mod gets
        /// copies. Their keys leave the options they were in, converting in place.
        /// </summary>
        private JsonObject SourceEmoteFiles(List<Provider> providers, string option)
        {
            var files = new JsonObject();
            foreach (var provider in providers)
            {
                if (files.ContainsKey(provider.Path.GamePath) || Local(provider.FullPath) is not { } bytes) continue;
                var local = GamePath.ToLocal(provider.Local);
                if (!_request.Mode.EditsSourceMod())
                    local = GamePath.ToLocal(CopyUnchanged(provider.FullPath, "kept for the emote it was made for"));
                files[provider.Path.GamePath] = local;
                _placedVersions.Add((provider.Container.Address, GamePath.Normalize(provider.Key)));
                _plan.Outputs.Add(new AnimationOutput(option, provider.Path.GamePath, local, SourceHash(bytes)));
            }
            if (files.Count > 0)
            {
                _plan.Changes.Add(new PlanChange("Option", option, $"{files.Count} file(s)", "kept as they are"));
                _followerChanges++; // nothing written for the destinations
            }
            return files;
        }

        /// <summary>
        /// The options with a version of the animation of their own, in the mod's order, of one
        /// group or several; null, with a blocker, when there are none to choose between.
        /// </summary>
        private List<ModContainer>? Versions(List<Provider> sources)
        {
            var versions = sources.Where(p => !p.Container.Address.IsDefault).Select(p => p.Container)
                .DistinctBy(c => c.Address).OrderBy(c => c.Address.Group).ThenBy(c => c.Address.Index).ToList();
            if (versions.Count == 0)
            {
                Block("no_versions", "No option of this mod has its own version of this animation, so there is nothing to choose " +
                                     "between. Swap it without \"every version\".");
                return null;
            }
            return versions;
        }

        /// <summary>Says how much the version groups wrote: the files planned after the first <paramref name="written"/>.</summary>
        private void NoteVersionCopies(int written, string what)
        {
            var copies = _plan.Files.Skip(written).Where(f => f.Content != null).ToList();
            if (copies.Count > 0)
                Note("version_copies", $"{what}: {copies.Count} files, about {copies.Sum(f => (long)f.Content!.Length) / (1024 * 1024)} MB.");
        }

        /// <summary>
        /// Once the run has planned, what becomes of the groups the versions came from. A group per
        /// version took each version, for the source emote too, so converting in place each group
        /// goes where that left it empty, or else stays as it is, never renamed; a group that took
        /// the emotes itself (<paramref name="extended"/>) is left alone. A group per emote keeps
        /// the versions where they are: one group they came from is named as the source emote's own
        /// choice (see <see cref="NameAsSourceChoice"/>), among the groups the run
        /// <paramref name="added"/>, unless it chooses other body animations too, which that name would
        /// hide; several, or one where the run added none, stay as they are. A new mod holds only the new groups:
        /// the source groups, left empty, are pruned.
        /// </summary>
        private void FinishVersionSource(List<ModContainer> versions, List<JsonObject> added, ISet<int>? extended = null)
        {
            if (!_request.Mode.EditsSourceMod()) return;
            var sources = versions.Select(v => v.Address.Group).Distinct().Where(g => extended?.Contains(g) != true)
                .Select(g => Result.Groups[g].Node).ToList();
            if (_request.GroupPerVersion)
            {
                if (Keeps) return;
                foreach (var source in sources)
                    _context.AddFinalizer(mod =>
                    {
                        if (ModGroupPruning.RemoveEmptied(mod, source) is { } removed)
                            _plan.Changes.Add(new PlanChange("Group", removed, "option group", "removed (every version moved to the new groups)"));
                        else if (mod.Groups.FirstOrDefault(g => ReferenceEquals(g.Node, source)) is { } stays)
                            _plan.Changes.Add(new PlanChange("Group", stays.Name, "option group",
                                "stays as it is: it holds more than the versions that moved"));
                    });
                return;
            }
            // With no group added, the source group has nothing to be named among.
            if (sources.Count != 1 || added.Count == 0) return;
            var holdsMore = versions[0].Group!.Containers
                .SelectMany(c => c.FileEntries().Select(e => e.Key).Concat(c.SwapEntries().Select(e => e.Key)))
                .Any(key => PapPath.TryParse(key, out var path) && !path.IsFacial && !_sources.Contains(path.Location));
            var wanted = holdsMore ? null : SourceEmoteOption;
            _context.AddFinalizer(mod =>
            {
                if (NameAsSourceChoice(mod, sources[0], wanted, added) is { } changed)
                    _plan.Changes.Add(new PlanChange("Group", changed.From, "option group", changed.Change));
            });
        }

        /// <summary>The description of a version group: <paramref name="emote"/> names the emote its versions play as.</summary>
        private static string VersionGroupDescription(string emote)
            => $"Choose the version played as {emote}. Created by Universal Mod Converter.";

        /// <summary>
        /// The group the versions came from, where it stays, plays them for the emote they were
        /// made for, among the new groups (<paramref name="added"/>): it is named and described like
        /// them, after that emote (<paramref name="wanted"/>), and a single-select one gets an empty
        /// "-" first, which keeps its default on the option it was. It moves into the run of new
        /// groups, before the first whose name sorts after its own, or after the last, unless that
        /// passes another group of the mod's with the same priority, which it would then outrank or
        /// be outranked by the other way round: it stays where it is. Moved, it keeps its
        /// <see cref="ModGroup.Index"/>, as the groups it passes keep theirs: like a group pruned, a
        /// move changes where a group is saved, not the addresses the run's plans hold. Each
        /// collection keeps its choice in it: groups that moved, were renamed or got an option
        /// before the others have their choices put back by group GUID and option name once the mod
        /// is reloaded (see <see cref="ModGroupLayout"/>), so the "-" shifts nothing. A group that chooses
        /// more than that emote (<paramref name="wanted"/> is null) only gets the "-". Returns the old
        /// name and what changed, or null when nothing did.
        /// </summary>
        private static (string From, string Change)? NameAsSourceChoice(PenumbraMod mod, JsonObject node, string? wanted,
            IReadOnlyList<JsonObject> added)
        {
            var index = mod.Groups.FindIndex(g => ReferenceEquals(g.Node, node));
            if (index < 0) return null;
            var group = mod.Groups[index];
            var from = group.Name;
            var to = from;
            var described = false;
            if (wanted != null)
            {
                if (!string.Equals(from, wanted, StringComparison.OrdinalIgnoreCase)) node["Name"] = to = ModGroupBuilder.UniqueName(mod, wanted);
                var description = VersionGroupDescription(wanted);
                described = Json.GetString(node["Description"]) != description;
                node["Description"] = description;
            }
            var off = false;
            if (group.IsSingle && node["Options"] is JsonArray options &&
                !(options.FirstOrDefault() is JsonObject first && Json.GetString(first["Name"]) == ModGroup.OffOptionName))
            {
                options.Insert(0, ModGroupBuilder.OffOption());
                node["DefaultSettings"] = Json.GetInt(node["DefaultSettings"], 0) + 1;
                off = true;
            }

            mod.Groups.RemoveAt(index);
            var created = mod.Groups.Select((g, i) => (g.Node, g.Name, At: i)).Where(g => added.Any(a => ReferenceEquals(a, g.Node))).ToList();
            var at = created.Count == 0 || wanted == null ? index
                : created.FirstOrDefault(g => StringComparer.OrdinalIgnoreCase.Compare(g.Name, to) > 0) is { Node: not null } next ? next.At
                : created[^1].At + 1;
            // Of two groups of one priority Penumbra lets the later win: passing one of the mod's own would turn that round.
            var priority = Json.GetInt(node["Priority"], 0);
            if (mod.Groups.Skip(Math.Min(at, index)).Take(Math.Abs(at - index))
                .Any(g => !added.Any(a => ReferenceEquals(a, g.Node)) && Json.GetInt(g.Node["Priority"], 0) == priority))
                at = index;
            mod.Groups.Insert(at, new ModGroup(node, group.Index));

            var changes = new List<string>();
            if (to != from) changes.Add($"renamed {to}");
            if (described) changes.Add("described like the new groups");
            if (at != index) changes.Add("moved among the new groups");
            if (off) changes.Add("with \"-\" first so its emote can play the game's own");
            return changes.Count > 0 ? (from, string.Join(", ", changes)) : null;
        }

        /// <summary>
        /// The name each version's option gets, kept apart from "-" and from each other: its option's
        /// own. Versions in several groups are named after their group instead, "80s", or where it
        /// holds other versions too, after both, "Dances: Sway".
        /// </summary>
        private static Dictionary<ContainerAddress, string> OptionNames(IReadOnlyList<ModContainer> versions)
        {
            var names = new Dictionary<ContainerAddress, string>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ModGroup.OffOptionName };
            var several = versions.Select(v => v.Address.Group).Distinct().Count() > 1;
            foreach (var version in versions)
            {
                var option = Json.GetString(version.Node["Name"]) is { Length: > 0 } own ? own : $"#{version.Address.Index + 1}";
                var group = version.Group?.Name ?? string.Empty;
                var name = !several || group.Length == 0 ? option
                    : versions.Count(v => v.Address.Group == version.Address.Group) == 1 ? group
                    : $"{group}: {option}";
                var unique = name;
                for (var n = 2; !taken.Add(unique); n++) unique = $"{name} ({n})";
                names[version.Address] = unique;
            }
            return names;
        }
    }
}
