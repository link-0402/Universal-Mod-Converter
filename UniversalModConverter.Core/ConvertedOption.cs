using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>The option a conversion added to this mod puts its new files into: "Miqo'te Female".</summary>
public sealed record ConvertedOptionRequest(string Name, string Description);

/// <summary>
/// Where the converted item's option went, for carrying the mod's settings in Penumbra across:
/// a collection saves a single-select group's choice as an index and a multi-select one's as a
/// mask, and Penumbra does not translate one into the other when a reloaded mod's group changed
/// type, nor tick an option added to a group a collection already has settings for.
/// </summary>
/// <param name="Group">The group's name, as Penumbra knows it.</param>
/// <param name="Option">The option's name.</param>
/// <param name="TurnedMulti">The group was single-select, with only the original's option, and is now multi-select.</param>
/// <param name="NewGroup">The group is new, so every collection starts it on its defaults (the option on).</param>
public sealed record ConvertedOptionPlacement(string Group, string Option, bool TurnedMulti, bool NewGroup);

/// <summary>
/// What a conversion added to this mod with an option of its own for the converted item.
/// </summary>
/// <param name="Label">"Converted / Miqo'te Female", the option the new files went into; null when nothing moved.</param>
/// <param name="MovedFiles">Where each moved file was added first, and its game path.</param>
/// <param name="Refusal">Why nothing moved although the conversion made new files.</param>
/// <param name="Kept">When some moved: why the others stay beside the source's, or null when none do.</param>
public sealed record ConvertedOptionOutcome(
    string? Label,
    ContainerAddress Option,
    IReadOnlyList<(ContainerAddress From, string GamePath)> MovedFiles,
    int Manipulations,
    string? Refusal,
    string? Kept = null,
    ConvertedOptionPlacement? Placement = null)
{
    public static ConvertedOptionOutcome Nothing { get; } = new(null, ContainerAddress.Default, [], 0, null);

    public bool Moved => Label != null;
}

/// <summary>
/// Adding to this mod with the converted item in an option of its own. A conversion added to the
/// mod puts the target's paths beside the source's, in the same options. Most of them load the
/// mod's own files (textures, shared materials); those stay there, so the mod's options keep
/// choosing them, and the option gets a copy of the paths only the options its model came from
/// have, which would be missing with them off. What the conversion made new, though (a converted
/// model, a copy it had to patch, a file it took from the game) and the metadata it added or changed for the target belong to the converted
/// item alone: they move into an option of their own beside the original's, so the converted item
/// is switched on and off by itself. That option goes into the group whose option holds the
/// original's model: a multi-select group (a toggle per item) as it is, a single-select one that
/// has only that option turned into a multi-select one. When the model is in Default, or in a
/// group that chooses between several options, it goes into the "Converted" group instead, which
/// a later conversion adds its option to as well.
/// <para>
/// The options that have a new file must all load the same one. The converted model then moves
/// unless only some choices of a single-select group load it (it would load with the others too);
/// the option takes over from a multi-select option that toggled it. Every other new file, and
/// the metadata, moves where it loaded whenever the model did anyway: in Default, in every option
/// of a single-select group, or only beside the model. What the mod's options choose (a material
/// per colour option, a model per variant) stays in them, like the paths to the mod's own files.
/// Where a converted model has to stay (another race's, say), so does all it may load: only the
/// other models move, with the entries about which race has them. The option then holds a copy of
/// what the options switch along with those models, which would be missing with them off.
/// </para>
/// <para>
/// An IMC group is for one item, so the converted one has a copy of its own, which gives it the
/// original's look. That copy works only with the option on, or the target would keep the look with
/// it off, and ranks above it where its toggles won over the entries that move into the option.
/// </para>
/// </summary>
public static class ConvertedOption
{
    public const string GroupName = "Converted";

    private const string GroupDescription =
        "One option per conversion added to this mod: the files made for its target, and its metadata. " +
        "Created by Universal Mod Converter.";

    private const int MaxMultiOptions = 32;

    /// <summary>
    /// Moves what the conversion added to <paramref name="after"/> and made new into an option
    /// named <paramref name="optionName"/>. <paramref name="before"/> is the mod as it was before
    /// the conversion, with the same groups (a conversion only appends groups), and
    /// <paramref name="newFiles"/> the local files it creates, normalized with
    /// <see cref="GamePath.NormalizeLocal"/>. Nothing moves when nothing is new, or when no
    /// converted model can move; the outcome then says why.
    /// </summary>
    /// <param name="dependencies">Normalized game paths of the mod's that the converted item loads as they are, if known.</param>
    public static ConvertedOptionOutcome Move(PenumbraMod before, PenumbraMod after, IReadOnlySet<string> newFiles,
        string optionName, string optionDescription, IReadOnlySet<string>? dependencies = null)
        => new Mover(before, after, newFiles, dependencies).Move(optionName, optionDescription);

    /// <summary>One <see cref="ConvertedOption.Move"/>: finds what the conversion added, decides what of it moves, and moves it.</summary>
    private sealed class Mover(PenumbraMod before, PenumbraMod after, IReadOnlySet<string> newFiles, IReadOnlySet<string>? dependencies)
    {
        /// <summary>What the conversion added: paths an option did not have, loading a file it made.</summary>
        private readonly List<(ModContainer Container, string Key, string Local)> _files = [];

        /// <summary>The paths it added for files the mod already had.</summary>
        private readonly HashSet<string> _reused = new(StringComparer.Ordinal);

        /// <summary>
        /// Metadata it added, and what it changed (a race given a model of its own, say). A changed entry
        /// goes into the option, and where it was gets the mod's own back, which is what applies with the
        /// option off. It stays changed where the mod's own would win over the option's (see <see cref="Outranks"/>).
        /// </summary>
        private readonly List<(ModContainer Container, JsonObject Manipulation, string Identity, JsonObject? Original)> _manipulations = [];

        /// <summary>The converted item's own copies of the mod's IMC groups.</summary>
        private readonly List<ModGroup> _copies = [];

        /// <summary>The containers that redirect each path to a file, with the file.</summary>
        private readonly Dictionary<string, List<(ModContainer Container, string Local)>> _loaded = new(StringComparer.Ordinal);
        private readonly HashSet<string> _swapped = new(StringComparer.Ordinal);

        private readonly HashSet<string> _moving = new(StringComparer.Ordinal);

        /// <summary>The new files that stay where they are, with the reason.</summary>
        private readonly SortedDictionary<string, string> _kept = new(StringComparer.Ordinal);

        /// <summary>The paths, and the identities of metadata, that stay and that the option gets a copy of.</summary>
        private readonly HashSet<string> _copied = new(StringComparer.Ordinal);

        /// <summary>The containers the models move out of.</summary>
        private readonly HashSet<ModContainer> _withModel = [];
        private bool _modelStays;

        /// <summary>The entries the option gets, by identity.</summary>
        private readonly Dictionary<string, JsonObject> _chosen = new(StringComparer.Ordinal);

        /// <summary>The <see cref="_copies"/> that have to win over what the option holds.</summary>
        private readonly HashSet<ModGroup> _aboveOption = [];

        /// <summary>The group the option goes into beside the original's, or null for the "Converted" group.</summary>
        private ModGroup? _home;

        public ConvertedOptionOutcome Move(string name, string description)
        {
            Collect();
            if (_files.Count == 0) return ConvertedOptionOutcome.Nothing;

            ChooseFiles();
            // An option of its own is for the converted item, so it needs the converted model.
            if (!_moving.Any(IsModel))
                return ConvertedOptionOutcome.Nothing with
                {
                    Refusal = _kept.FirstOrDefault(k => IsModel(k.Key)) is { Key: { } model } entry
                        ? $"its model, {model}, stays in the options that have it, since {entry.Value}."
                        : "the conversion made no new model.",
                };

            ChooseMetadata();
            return Apply(name, description);
        }

        private void Collect()
        {
            _copies.AddRange(after.Groups.Where(g => g.Index >= before.Groups.Count && g.IsImc));
            foreach (var container in after.Containers)
            {
                foreach (var (key, local) in container.FileEntries())
                {
                    var path = GamePath.Normalize(key);
                    if (!_loaded.TryGetValue(path, out var list)) _loaded[path] = list = [];
                    list.Add((container, GamePath.NormalizeLocal(local)));
                }
                foreach (var (key, _) in container.SwapEntries()) _swapped.Add(GamePath.Normalize(key));

                if (Original(before, container) is not { } original) continue; // a group the conversion added itself
                var had = original.FileEntries().Select(e => GamePath.Normalize(e.Key)).ToHashSet(StringComparer.Ordinal);
                foreach (var (key, local) in container.FileEntries())
                {
                    if (had.Contains(GamePath.Normalize(key))) continue;
                    if (newFiles.Contains(GamePath.NormalizeLocal(local))) _files.Add((container, key, local));
                    else _reused.Add(GamePath.Normalize(key));
                }

                var entries = original.ManipulationEntries().ToLookup(GearManipulations.Identity, StringComparer.Ordinal);
                foreach (var manipulation in container.ManipulationEntries())
                {
                    // Penumbra applies groups before Default and keeps the first entry for an identity, so
                    // an IMC group decides the entries it sets. Moved to the option, above the group, one
                    // would win over the group's toggles; where it is, the group keeps deciding. The
                    // conversion's own copies go above the option, so what they cover can move.
                    if (after.Groups.Any(g => g.IsImc && !_copies.Contains(g) && GearManipulations.ImcGroupCovers(g.Node, manipulation))) continue;
                    var identity = GearManipulations.Identity(manipulation);
                    if (!entries.Contains(identity)) _manipulations.Add((container, manipulation, identity, null));
                    else if (entries[identity].All(e => e.ToJsonString() != manipulation.ToJsonString()))
                        _manipulations.Add((container, manipulation, identity, entries[identity].First()));
                }
            }
        }

        private void ChooseFiles()
        {
            // Models first: the option takes over from whatever switched the model on. That may be a
            // multi-select option (a toggle for the item), but not a choice among others that do not
            // load it, which would then load it too.
            var paths = _files.Select(f => GamePath.Normalize(f.Key)).Distinct(StringComparer.Ordinal).ToList();
            foreach (var path in paths.Where(IsModel))
                if (Blocker(path) is { } reason) _kept[path] = reason;
                else if (!LoadsWhateverIsChosen(Holders(path)) && !Holders(path).All(c => c.Group is { IsMulti: true }))
                    _kept[path] = "only some of the mod's options load it";
                else _moving.Add(path);

            // Everything else goes along where it loads whenever the model does anyway. Beside a model that stays it is copied
            // instead, where it could be off while the option is on.
            _modelStays = _kept.Count > 0;
            _withModel.UnionWith(_files.Where(f => _moving.Contains(GamePath.Normalize(f.Key))).Select(f => f.Container));
            foreach (var path in paths.Where(p => !IsModel(p)))
                if (Blocker(path) is { } reason) _kept[path] = reason;
                else if (!GoesAlong(Holders(path))) _kept[path] = "only some of the mod's options load it";
                else if (!_modelStays) _moving.Add(path);
                else
                {
                    _kept[path] = "a converted model stays there";
                    if (!LoadsWhateverIsChosen(Holders(path))) _copied.Add(path);
                }
        }

        /// <summary>
        /// Metadata: options override Default, so an option's entry is the one the converted item goes
        /// with (Default only holds the fallback for when no option sets one). Entries the mod's
        /// options choose between stay with them.
        /// </summary>
        private void ChooseMetadata()
        {
            var byIdentity = after.Containers.SelectMany(c => c.ManipulationEntries().Select(m => (Container: c, Manipulation: m)))
                .ToLookup(h => GearManipulations.Identity(h.Manipulation), StringComparer.Ordinal);
            foreach (var identity in _manipulations.Select(m => m.Identity).Distinct(StringComparer.Ordinal))
            {
                var holders = byIdentity[identity].ToList();
                var fromOptions = holders.Where(h => !h.Container.Address.IsDefault).ToList();
                var candidates = fromOptions.Count > 0 ? fromOptions : holders;
                var manipulation = candidates[0].Manipulation;
                // Entries of one identity differ only in their value, which each writer puts in a place of its own.
                if (candidates.Exists(h => !JsonNode.DeepEquals(h.Manipulation["Manipulation"]?["Entry"], manipulation["Manipulation"]?["Entry"])) ||
                    !GoesAlong(candidates.Select(h => h.Container)))
                    continue;
                if (_modelStays && !AboutMovingModel(manipulation))
                {
                    // The item's IMC group is not above the option then, so it goes on deciding what it covers.
                    if (GearManipulations.EqdpAbout(manipulation) != null || LoadsWhateverIsChosen(candidates.Select(h => h.Container)) ||
                        _copies.Exists(c => GearManipulations.ImcGroupCovers(c.Node, manipulation)))
                        continue;
                    _copied.Add(identity);
                }
                _chosen[identity] = manipulation;
                // Where a group above the item's IMC group holds the entry, it wins over that group's, and the option's has to as well.
                foreach (var copy in _copies)
                    if (GearManipulations.ImcGroupCovers(copy.Node, manipulation) &&
                        !candidates.Exists(h => h.Container.Group is { } holder && Priority(holder) > Priority(copy)))
                        _aboveOption.Add(copy);
            }
        }

        private ConvertedOptionOutcome Apply(string name, string description)
        {
            var moved = _files.Where(f => _moving.Contains(GamePath.Normalize(f.Key))).ToList();
            _home = HomeGroup(moved.Where(f => IsModel(GamePath.Normalize(f.Key))).Select(f => f.Container));
            // The mod's own files the item loads only from the options its model came from would be missing with those off.
            var beside = after.Containers.Where(_withModel.Contains).SelectMany(c => c.FileEntries())
                .Where(e => OnlyBesideTheModel(GamePath.Normalize(e.Key))).ToList();
            foreach (var (container, key, _) in moved) container.Files!.Remove(key);
            var goesInto = _home ?? ReusableGroup(after);
            var optionPriority = 0;
            foreach (var (container, manipulation, identity, original) in _manipulations)
            {
                if (!_chosen.ContainsKey(identity) || _copied.Contains(identity)) continue;
                if (original == null) container.Manipulations!.Remove(manipulation);
                else if (Outranks(goesInto, container))
                {
                    container.Manipulations![container.Manipulations.IndexOf(manipulation)] = original.DeepClone();
                    if (container.Group is { } group && group == goesInto)
                        optionPriority = Math.Max(optionPriority, Json.GetInt(container.Node["Priority"], 0) + 1);
                }
            }

            var optionFiles = new JsonObject();
            foreach (var (key, local) in _files.Where(f => _copied.Contains(GamePath.Normalize(f.Key))).Concat(moved).Select(f => (f.Key, f.Local))
                         .Concat(beside).OrderBy(f => GamePath.Normalize(f.Item1), StringComparer.Ordinal))
                if (GamePath.FindKey(optionFiles, key) == null) optionFiles[key] = local;
            var option = ModGroupBuilder.Option(name, description, optionFiles);
            var optionManipulations = (JsonArray)option["Manipulations"]!;
            foreach (var manipulation in _chosen.Values) optionManipulations.Add(manipulation.DeepClone());

            option["Priority"] = optionPriority;
            var (label, address, placement) = _home is { } home
                ? AddBeside(after, home, option, name)
                : AddToConvertedGroup(after, goesInto, option, name);
            if (!_modelStays)
            {
                var from = moved.Where(f => IsModel(GamePath.Normalize(f.Key))).Select(f => f.Container).DistinctBy(c => c.Address).ToList();
                TieToOption(_copies, _aboveOption, option, after.Groups[address.Group], from.Count == 1 ? Json.GetString(from[0].Node["Id"]) : null);
            }
            return new ConvertedOptionOutcome(label, address,
                [.. moved.Select(f => (f.Container.Address, GamePath.Normalize(f.Key))).Distinct()], _chosen.Count, null, Note(),
                placement);
        }

        /// <summary>Why some of the new files stay beside the original's, or null when none do.</summary>
        private string? Note()
        {
            if (_kept.Count == 0) return null;
            var (path, reason) = _kept.OrderByDescending(k => IsModel(k.Key)).First();
            return (_kept.Count == 1 ? $"{path} stays" : $"{_kept.Count} new files stay, such as {path},") +
                   $" beside the original's, in the options that have it, since {reason}.";
        }

        private static bool IsModel(string path) => path.EndsWith(".mdl", StringComparison.Ordinal);

        private IEnumerable<ModContainer> Holders(string path) => _loaded[path].Select(h => h.Container);

        private bool GoesAlong(IEnumerable<ModContainer> holders)
        {
            var list = holders.ToList();
            return LoadsWhateverIsChosen(list) || list.All(_withModel.Contains);
        }

        /// <summary>A lone option of a single-select group is always chosen until the converted item's goes beside it.</summary>
        private bool OnlyBesideTheModel(string path)
            => (_reused.Contains(path) || dependencies?.Contains(path) == true) && !IsModel(path) && Blocker(path) == null &&
               Holders(path).All(_withModel.Contains) && (_home != null || !LoadsWhateverIsChosen(Holders(path)));

        /// <summary>Whether an EQDP entry says which race has a model that moves: its own, or the one the race borrows for having none.</summary>
        private bool AboutMovingModel(JsonObject manipulation)
        {
            if (GearManipulations.EqdpAbout(manipulation) is not { } about) return false;
            if (about.HasModel) return _moving.Contains(GearSlots.ModelPath(about.Item, about.Race));
            for (var race = GenderRaces.ModelFallback(about.Race); race is { } lender; race = GenderRaces.ModelFallback(lender))
                if (GearSlots.ModelPath(about.Item, lender) is var path && _loaded.ContainsKey(path)) return _moving.Contains(path);
            return false;
        }

        /// <summary>Why a path cannot move: one option holds one file per path, and a swap of the same path would compete with it.</summary>
        private string? Blocker(string path)
            => _loaded[path].Select(h => h.Local).Distinct(StringComparer.Ordinal).Count() > 1
                ? "the mod's options each load a file of their own for it"
                : _swapped.Contains(path) ? "it is also swapped to another file in this mod" : null;
    }

    private static int Priority(ModGroup group) => Json.GetInt(group.Node["Priority"], 0);

    /// <summary>
    /// Whether an entry of the converted item's option can win over one in <paramref name="container"/>. Default comes last, and
    /// a new group (<paramref name="goesInto"/> is null) goes above all others. Of equal priorities the later group wins. In one
    /// group it is the option with the higher priority, so the converted item's gets one above the option's.
    /// </summary>
    private static bool Outranks(ModGroup? goesInto, ModContainer container)
        => container.Group is not { } group || goesInto == null || group == goesInto ||
           Priority(goesInto) > Priority(group) || Priority(goesInto) == Priority(group) && goesInto.Index > group.Index;

    /// <summary>
    /// Makes the converted item's IMC groups work only while <paramref name="option"/> is on, on top of any condition they
    /// have; one on the option the model moved out of (<paramref name="movedFrom"/>, null when it was several, which the
    /// condition tells apart) is now about the new one. Those that win over what the option holds (<paramref name="above"/>)
    /// go above its group, in their own order. Of equal priorities the later group wins.
    /// </summary>
    private static void TieToOption(List<ModGroup> copies, IReadOnlyCollection<ModGroup> above, JsonObject option, ModGroup home, string? movedFrom)
    {
        var raise = above.Select(c => Priority(home) + (c.Index > home.Index ? 0 : 1) - Priority(c)).Append(0).Max();
        foreach (var copy in copies)
        {
            if (raise > 0 && above.Contains(copy)) copy.Node["Priority"] = Priority(copy) + raise;
            var isOn = new JsonObject { ["Type"] = "Setting", ["Setting"] = option["Id"]!.DeepClone() };
            var own = copy.Node["Condition"];
            FollowModel(own);
            copy.Node["Condition"] = own == null || JsonNode.DeepEquals(own, isOn)
                ? isOn
                : new JsonObject { ["Type"] = "And", ["Conditions"] = new JsonArray(own.DeepClone(), isOn) };
        }

        void FollowModel(JsonNode? condition)
        {
            if (condition is JsonArray conditions)
                foreach (var each in conditions) FollowModel(each);
            if (condition is not JsonObject node) return;
            if (Json.GetString(node["Setting"]) is { } setting && setting == movedFrom) node["Setting"] = option["Id"]!.DeepClone();
            FollowModel(node["Condition"]);
            FollowModel(node["Conditions"]);
        }
    }

    /// <summary>
    /// Whether something these containers hold loads whatever the mod's options are set to: it is
    /// in Default, or in every option of a single-select group, one of which is always chosen.
    /// </summary>
    private static bool LoadsWhateverIsChosen(IEnumerable<ModContainer> holders)
    {
        var list = holders.ToList();
        return list.Any(c => c.Address.IsDefault) || ModFileUses.InEveryChoice(list);
    }

    /// <summary>The container of <paramref name="before"/> at the same address, or null for one it does not have.</summary>
    private static ModContainer? Original(PenumbraMod before, ModContainer container)
    {
        var address = container.Address;
        if (address.IsDefault) return before.Default;
        if (address.Group >= before.Groups.Count) return null;
        var group = before.Groups[address.Group];
        return address.Index < group.Containers.Count ? group.Containers[address.Index] : null;
    }

    /// <summary>
    /// The group the original's model is switched on by, when the converted item's option can go
    /// beside it: a multi-select group, or a single-select one with only that option. Null when
    /// the model is in Default, in several groups, or in a group that chooses between options.
    /// </summary>
    private static ModGroup? HomeGroup(IEnumerable<ModContainer> holders)
    {
        var groups = holders.Select(h => h.Group).Distinct().ToList();
        if (groups is not [{ } group]) return null;
        if (group.IsMulti) return group.Containers.Count < MaxMultiOptions ? group : null;
        return group.IsSingle && group.Containers.Count == 1 ? group : null;
    }

    /// <summary>
    /// Adds the option beside the original's in <paramref name="group"/>, switched on; a
    /// single-select group becomes a multi-select one, keeping its choice switched on.
    /// </summary>
    private static (string Label, ContainerAddress Address, ConvertedOptionPlacement Placement) AddBeside(
        PenumbraMod mod, ModGroup group, JsonObject option, string name)
    {
        var turned = !group.IsMulti;
        if (turned)
        {
            // A single-select group's default is an index; a multi-select one's is a mask.
            var chosen = Math.Clamp(Json.GetInt(group.Node["DefaultSettings"], 0), 0, Math.Max(0, group.Containers.Count - 1));
            group.Node["Type"] = "Multi";
            group.Node["DefaultSettings"] = 1UL << chosen;
            foreach (var existing in group.Options)
                if (existing["Priority"] == null) existing["Priority"] = 0;
        }
        var (label, address) = Append(mod, group.Index, option, name);
        return (label, address, new ConvertedOptionPlacement(group.Name, Json.GetString(option["Name"])!, turned, false));
    }

    /// <summary>The group an earlier conversion made, while it has room for another option.</summary>
    private static ModGroup? ReusableGroup(PenumbraMod mod)
        => mod.Groups.Find(g => g.Name.Equals(GroupName, StringComparison.OrdinalIgnoreCase) && g.IsMulti &&
                                g.Node["Options"] is JsonArray options && options.Count < MaxMultiOptions);

    /// <summary>Adds the option to <paramref name="existing"/>, the group an earlier conversion made, or to a new one, switched on.</summary>
    private static (string Label, ContainerAddress Address, ConvertedOptionPlacement Placement) AddToConvertedGroup(
        PenumbraMod mod, ModGroup? existing, JsonObject option, string name)
    {
        if (existing != null)
        {
            var (label, address) = Append(mod, existing.Index, option, name);
            return (label, address, new ConvertedOptionPlacement(existing.Name, Json.GetString(option["Name"])!, false, false));
        }

        var groupName = ModGroupBuilder.UniqueName(mod, GroupName);
        ModGroupBuilder.Add(mod, groupName, GroupDescription, ModGroupBuilder.TopPriority(mod) + 1, "Multi", 1UL, [option]);
        return ($"{groupName} / {name}", new ContainerAddress(mod.Groups.Count - 1, 0),
            new ConvertedOptionPlacement(groupName, name, false, true));
    }

    /// <summary>Appends the option to a multi-select group under a name of its own there, switched on by default.</summary>
    private static (string Label, ContainerAddress Address) Append(PenumbraMod mod, int index, JsonObject option, string name)
    {
        var group = mod.Groups[index];
        var array = (JsonArray)group.Node["Options"]!;
        var taken = array.OfType<JsonObject>().Select(o => Json.GetString(o["Name"]) ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = name;
        for (var i = 2; taken.Contains(unique); i++) unique = $"{name} ({i})";
        option["Name"] = unique;
        array.Add(option);
        Json.TryGetULong(group.Node["DefaultSettings"], out var defaults);
        group.Node["DefaultSettings"] = defaults | 1UL << (array.Count - 1);
        // A group lists its containers when it is made, so the grown one is made again.
        mod.Groups[index] = new ModGroup(group.Node, index);
        return ($"{group.Name} / {unique}", new ContainerAddress(index, array.Count - 1));
    }
}
