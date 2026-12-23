using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>A file, or with <paramref name="Swap"/> a file swap, of the mod's that the animation may load.</summary>
        private sealed record Companion(ModContainer From, string Path, string Target, bool Swap);

        private List<Companion>? _companions;

        private CustomizationOutput.FileReferences? _loads;

        /// <summary>What the mod's files load, each read once however many options are asked about.</summary>
        private CustomizationOutput.FileReferences Loads => _loads ??= new CustomizationOutput.FileReferences(_root, Game);

        /// <summary>
        /// Everything the animation's files may load from the mod, in any of its containers: the
        /// sounds and effects their timelines name, the textures those use in turn, and so on (see
        /// <see cref="CustomizationOutput.WithDependencies"/>).
        /// </summary>
        private List<Companion> Companions
        {
            get
            {
                if (_companions != null) return _companions;
                var own = _providers.Select(p => GamePath.Normalize(p.Key)).ToHashSet(StringComparer.Ordinal);
                var loaded = CustomizationOutput.WithDependencies(Loads, _mod, own);
                loaded.ExceptWith(own);
                return _companions = loaded.Count == 0 ? [] :
                [
                    .. _mod.Containers.SelectMany(Redirects).Where(c => loaded.Contains(c.Path)),
                ];
            }
        }

        private static IEnumerable<Companion> Redirects(ModContainer container)
            => container.FileEntries().Select(e => new Companion(container, GamePath.Normalize(e.Key), e.Local, false))
                .Concat(container.SwapEntries().Select(e => new Companion(container, GamePath.Normalize(e.Key), e.Target, true)));

        /// <summary>
        /// Puts what the files of new options (<paramref name="playing"/>) load from the containers
        /// they were taken from (<paramref name="from"/>, the first winning) into each of the
        /// <paramref name="options"/>: the option they came from may be off, or on another version,
        /// while a new one is chosen. The mod a swap edits keeps the files where they are, a new mod
        /// gets one copy of each. What Default or a group without a version supplies stays there
        /// alone, as does a file such a group replaces with its own (a sound switched off), which new
        /// options that <paramref name="outranks">outrank</paramref> it would take out of its hands.
        /// One exception: a file of Default's that another option of the version's own single-select
        /// group replaces. That option was never on with the version, but may be on while a new option
        /// is chosen, so the options hold Default's, which also stays where it is.
        /// Where the animation <paramref name="moves"/> out of its containers, what the options took
        /// goes too (see <see cref="RemoveMovedCompanions"/>).
        /// </summary>
        private void AddOptionCompanions(List<Provider> playing, List<ModContainer> from, IEnumerable<JsonNode?> options, string scope,
            bool moves, bool outranks = true)
        {
            if (Companions.Count == 0) return;
            var switches = Companions.Where(c => from.Contains(c.From)).Select(c => (Companion: c, By: outranks ? SwitchedBy(c) : null)).ToList();
            var own = new Dictionary<string, Companion>(StringComparer.Ordinal);
            foreach (var container in from)
            foreach (var (companion, by) in switches)
                if (by == null && companion.From == container) own.TryAdd(companion.Path, companion);
            var others = Companions.Where(c => !from.Contains(c.From) && from.Any(f => NeverTogether(f, c.From))).ToList();
            foreach (var companion in Companions.Where(c => c.From.Address.IsDefault))
                if (switches.All(s => s.Companion.Path != companion.Path) &&
                    others.Any(o => o.Path == companion.Path && !SameFile(o, companion)) && SwitchedBy(companion) == null)
                    own.TryAdd(companion.Path, companion);

            var loaded = LoadedWith(playing.Select(p => new Companion(p.Container, GamePath.Normalize(p.Key), p.Local, false)), own.Values);
            foreach (var (companion, by) in switches)
                if (by != null && loaded.Contains(companion.Path))
                    Note("companion_switched", $"'{by.Label}' has its own {companion.Path}, which wins over the one in '{companion.From.Label}', so the " +
                                               $"new options leave that file to them: '{companion.From.Label}' plays its own only while it is on.");
            _loadedElsewhere.Add((loaded.Where(path => !own.ContainsKey(path)).ToHashSet(StringComparer.Ordinal), from));

            var held = own.Values.Where(c => loaded.Contains(c.Path)).ToList();
            var added = 0;
            foreach (var companion in held)
            {
                if ((companion.Swap ? companion.Target : OutputLocal(companion)) is not { } target) continue;
                added++;
                foreach (var option in options.OfType<JsonObject>().Where(o => Json.GetString(o["Name"]) != ModGroup.OffOptionName))
                    if (option[companion.Swap ? "FileSwaps" : "Files"] is JsonObject redirects && GamePath.FindKey(redirects, companion.Path) == null)
                        redirects[companion.Path] = target;
                if (moves && !companion.From.Address.IsDefault) _movedCompanions.Add(companion);
            }
            if (added == 0) return;
            _plan.Changes.Add(new PlanChange("Reference", scope,
                $"{added} file(s) of {string.Join(", ", held.Select(c => $"'{c.From.Label}'").Distinct())}",
                "kept beside the animation in each option: it plays them"));
            _followerChanges++; // nothing written for the destinations
        }

        /// <summary>
        /// The option without a version of the animation whose own file at a companion's path wins over
        /// it while both are on, if there is one. An option that has the file for another animation of
        /// its own (a second dance to the same song) switches nothing, nor does one that has the very
        /// same file.
        /// </summary>
        private ModContainer? SwitchedBy(Companion companion)
        {
            return Companions.FirstOrDefault(c => c.Path == companion.Path && Outranks(c.From, companion.From) &&
                _providers.All(p => p.Container != c.From) &&
                !SameFile(c, companion) &&
                !LoadedByOthers(c.From, onlyAnimations: true).Contains(c.Path))?.From;
        }

        private static bool SameFile(Companion a, Companion b)
            => a.Swap == b.Swap && GamePath.NormalizeLocal(a.Target) == GamePath.NormalizeLocal(b.Target);

        /// <summary>
        /// Whether <paramref name="other"/>'s files win over <paramref name="container"/>'s while both are
        /// on, which two options of a single-select group never are. Every option wins over Default. Of two
        /// groups of one priority the later wins, of two options of a multi-select group the earlier.
        /// </summary>
        private static bool Outranks(ModContainer other, ModContainer container)
        {
            static int Priority(JsonObject node) => Json.GetInt(node["Priority"], 0);
            if (other.Group is not { } group) return false;
            if (container.Group is not { } own) return true;
            return group == own
                ? !NeverTogether(other, container) &&
                  (Priority(other.Node), -other.Address.Index).CompareTo((Priority(container.Node), -container.Address.Index)) > 0
                : (Priority(group.Node), group.Index).CompareTo((Priority(own.Node), own.Index)) > 0;
        }

        /// <summary>Whether two containers belong to one group that has only one of them on at a time.</summary>
        private static bool NeverTogether(ModContainer a, ModContainer b)
            => a != b && a.Group != null && a.Group == b.Group && !a.Group.IsMulti;

        private readonly Dictionary<(ContainerAddress, bool), HashSet<string>> _loadedByOthers = [];

        /// <summary>
        /// The game paths of <see cref="Companions"/> that a container's files and swaps load without the
        /// animation, or with <paramref name="onlyAnimations"/> what its other animations do.
        /// </summary>
        private HashSet<string> LoadedByOthers(ModContainer container, bool onlyAnimations = false)
        {
            if (_loadedByOthers.TryGetValue((container.Address, onlyAnimations), out var loaded)) return loaded;
            var animation = _providers.Where(p => p.Container == container).Select(p => GamePath.Normalize(p.Key)).ToHashSet(StringComparer.Ordinal);
            var companions = Companions.Where(c => c.From == container).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            var others = Redirects(container).Where(c => !animation.Contains(c.Path))
                .ToLookup(c => onlyAnimations ? c.Path.EndsWith(".pap", StringComparison.Ordinal) : !companions.Contains(c.Path));
            return _loadedByOthers[(container.Address, onlyAnimations)] = others[true].Any() ? LoadedWith(others[true], others[false]) : [];
        }

        /// <summary>
        /// Whether another container that can be on with <paramref name="holder"/> has files, other than
        /// the animation, that load a path it has no file for itself: they play the holder's.
        /// </summary>
        private bool PlayedBeside(ModContainer holder, string path)
            => _mod.Containers.Any(c => c != holder && !NeverTogether(c, holder) &&
                LoadedByOthers(c).Contains(path) && !Companions.Exists(o => o.From == c && o.Path == path));

        /// <summary>
        /// The game paths of <see cref="Companions"/> that <paramref name="playing"/> load where
        /// <paramref name="own"/> are at hand: any other path may be any container's.
        /// </summary>
        private HashSet<string> LoadedWith(IEnumerable<Companion> playing, IEnumerable<Companion> own)
        {
            var keys = playing.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            var atHand = own.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
            // A container holds one file per path, so the n-th file of each path goes into the n-th option.
            var others = Companions.Where(c => !atHand.Contains(c.Path)).GroupBy(c => c.Path)
                .SelectMany(g => g.DistinctBy(c => (c.Target, c.Swap)).Select((c, i) => (Companion: c, Option: i)))
                .GroupBy(c => c.Option, c => c.Companion);
            var mod = PenumbraMod.FromJson(new JsonObject
            {
                ["FileVersion"] = PenumbraMod.UnifiedFileVersion,
                ["DefaultData"] = Data(own.Concat(playing)),
                ["Groups"] = new JsonArray(new JsonObject { ["Options"] = new JsonArray([.. others.Select(Data)]) }),
            });
            var loaded = CustomizationOutput.WithDependencies(Loads, mod, keys);
            loaded.ExceptWith(keys);
            return loaded;

            static JsonNode Data(IEnumerable<Companion> companions)
            {
                var (files, swaps) = (new JsonObject(), new JsonObject());
                foreach (var companion in companions) (companion.Swap ? swaps : files)[companion.Path] = companion.Target;
                return new JsonObject { ["Files"] = files, ["FileSwaps"] = swaps };
            }
        }

        /// <summary>
        /// What the options of each new group load without holding it, and the containers they were
        /// taken from: a new mod keeps it where it is (see <see cref="AddCompanions"/>).
        /// </summary>
        private readonly List<(HashSet<string> Paths, List<ModContainer> From)> _loadedElsewhere = [];

        /// <summary>
        /// What an animation that moved into option groups took along from its containers (see
        /// <see cref="AddOptionCompanions"/>).
        /// </summary>
        private readonly List<Companion> _movedCompanions = [];

        /// <summary>
        /// Takes <see cref="_movedCompanions"/> out of their containers; what the rest of a container still loads stays there, as
        /// does what files beside it play (see <see cref="PlayedBeside"/>) and what other new options load from it.
        /// </summary>
        private void RemoveMovedCompanions()
        {
            foreach (var moved in _movedCompanions.GroupBy(c => c.From))
            {
                var leaves = moved.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
                var gone = _providers.Where(p => p.Container == moved.Key).Select(p => GamePath.Normalize(p.Key)).Concat(leaves)
                    .ToHashSet(StringComparer.Ordinal);
                var option = PenumbraMod.FromJson(new JsonObject
                {
                    ["FileVersion"] = PenumbraMod.UnifiedFileVersion,
                    ["DefaultData"] = moved.Key.Node.DeepClone(),
                });
                var rest = option.Default.FileEntries().Select(e => e.Key).Concat(option.Default.SwapEntries().Select(e => e.Key))
                    .Select(GamePath.Normalize).Where(k => !gone.Contains(k)).ToList();
                leaves.ExceptWith(CustomizationOutput.WithDependencies(Loads, option, rest));
                leaves.ExceptWith(LoadedByOthers(moved.Key));
                leaves.RemoveWhere(path => PlayedBeside(moved.Key, path) || NewOptionsLoad(moved.Key, path));

                var container = Result.GetContainer(moved.Key.Address);
                foreach (var key in leaves)
                {
                    if (container.Files is { } files && GamePath.FindKey(files, key) is { } file) files.Remove(file);
                    if (container.FileSwaps is { } swaps && GamePath.FindKey(swaps, key) is { } swap) swaps.Remove(swap);
                }
            }
        }

        /// <summary>
        /// A new mod also gets what the animations' own timelines play from the mod: effects, the
        /// sounds and textures those use in turn, and so on. The timelines name them by game path
        /// and keep doing so wherever the animation moves, so each comes along unchanged, in the
        /// options it is in, but for what the options of new groups hold themselves (see
        /// <see cref="StaysInItsOption"/>). In place, the rest of the mod stays anyway.
        /// </summary>
        private void AddCompanions()
        {
            foreach (var companion in Companions.Where(StaysInItsOption))
            {
                var output = Result.GetContainer(companion.From.Address);
                if (GamePath.FindKey((companion.Swap ? output.FileSwaps : output.Files) ?? [], companion.Path) != null ||
                    (companion.Swap ? companion.Target : OutputLocal(companion)) is not { } target) continue;
                (companion.Swap ? output.GetOrCreateFileSwaps() : output.GetOrCreateFiles())[companion.Path] = target;
                _plan.Changes.Add(new PlanChange("Reference", companion.From.Label, companion.Path, "kept: the animation plays it"));
            }
        }

        /// <summary>
        /// Whether a new mod needs a companion in the option it is in. Once the animation is in option
        /// groups, only options that load it without holding it do.
        /// </summary>
        private bool StaysInItsOption(Companion companion)
            => !InSlotGroups && !_request.EveryVersion || NewOptionsLoad(companion.From, companion.Path);

        /// <summary>
        /// Whether options of new groups load <paramref name="path"/> from <paramref name="holder"/>: they don't hold it, and it
        /// can be on with the container they were taken from. Another option of a single-select group never was.
        /// </summary>
        private bool NewOptionsLoad(ModContainer holder, string path)
            => _loadedElsewhere.Any(l => l.Paths.Contains(path) &&
                (holder.Group is not { } group || group.IsMulti ||
                 l.From.Contains(holder) || l.From.All(c => c.Group != group)));

        private readonly Dictionary<string, string> _unchangedCopies = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The one copy a new mod gets of the mod file at <paramref name="full"/>, planned when it is first asked for.</summary>
        private string CopyUnchanged(string full, string reason)
        {
            // The context finds a copy only once the result uses it, which an option still being made does not.
            if (!_unchangedCopies.TryGetValue(full, out var copy) && (copy = _context.UnchangedCopy(full)) == null)
            {
                var relative = Path.GetRelativePath(_root, full);
                copy = _locals.Reserve(relative, null);
                _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Copy, relative, copy, null, reason));
                _context.NoteUnchangedCopy(full, copy);
            }
            return _unchangedCopies[full] = copy;
        }

        /// <summary>
        /// Where the result has a companion's file: its own in the mod the conversion edits, and in a
        /// new mod the one copy every option shares, or null where there is no file to copy.
        /// </summary>
        private string? OutputLocal(Companion companion)
        {
            if (_request.Mode.EditsSourceMod()) return companion.Target;
            string full;
            try { full = _context.Folder.Resolve(GamePath.ToLocal(companion.Target)); }
            catch (InvalidDataException) { return null; }
            if (!File.Exists(full)) return null;
            _plan.InputFiles.Add(full);
            return GamePath.ToLocal(CopyUnchanged(full, "played by the animation"));
        }
    }
}
