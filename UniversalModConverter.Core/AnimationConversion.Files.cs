namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>
        /// Writes the source PAP renamed for <paramref name="destination"/>; returns its local path.
        /// One that cannot be renamed blocks the plan, or with <paramref name="skipFailed"/> is left
        /// out with a warning. For the races that followed the file (<paramref name="follower"/>, see
        /// <see cref="FollowerDestinations"/>), one that cannot be renamed or given the expression is left out with a warning.
        /// The same content as one already written from this file shares that file.
        /// </summary>
        private string? SwapContent(Provider provider, PapPath destination, bool skipFailed = false, bool follower = false)
        {
            if (_written.TryGetValue((provider.FullPath, destination.GamePath), out var known)) return known.Local;
            if (Content(provider, destination.Race) is not { } bytes) return null;

            byte[] renamed;
            string hash;
            try
            {
                (renamed, hash) = RenameFor(bytes, provider.Path, destination);
            }
            catch (InvalidDataException ex)
            {
                if (follower)
                    Warn("follower_skipped", $"{provider.Container.Label}: {GamePath.Normalize(provider.Key)} cannot be renamed for " +
                                             $"{RaceNames.Name(destination.Race)}'s {destination.Key} ({ex.Message}), so the races that " +
                                             "play that file keep the game's animation there.");
                else if (skipFailed)
                    Warn("version_skipped", $"{provider.Container.Label}: {GamePath.Normalize(provider.Key)} cannot be renamed for " +
                                            $"{_destinationLabel ?? destination.Key} ({ex.Message}), so it is left out there." +
                                            (_request.GroupPerVersion ? " Its group still plays it as the emote it was made for."
                                                : _request.Mode.EditsSourceMod() ? " It stays in its option." : string.Empty));
                else Block("swap_failed", $"{GamePath.Normalize(provider.Key)}: {ex.Message}");
                return null;
            }
            if (WithExpression(renamed, destination, follower) is not { } content) return null;
            if (_request.Expression != null) hash = AnimationConversionPlan.Hash(content);
            var wanted = SwapLocal(provider, destination, follower);
            string local;
            if (provider.RetargetedFrom == null && _request.Mode.EditsSourceMod() && content.AsSpan().SequenceEqual(bytes) &&
                string.Equals(GamePath.NormalizeLocal(wanted), GamePath.NormalizeLocal(provider.Local), StringComparison.Ordinal))
                local = GamePath.ToLocal(provider.Local); // The slot keeps its own, unchanged file.
            else if (_contentLocals.TryGetValue((provider.FullPath, hash), out var same))
                local = same; // Usually so for races that play one file: every race's file names the animations alike.
            else
                local = Write(content, wanted, provider, provider.RetargetedFrom == null
                    ? $"renamed for {destination.Key}"
                    : $"{RebuiltReason(provider, destination.Race)}, renamed for {destination.Key}");
            _contentLocals.TryAdd((provider.FullPath, hash), local);
            _written[(provider.FullPath, destination.GamePath)] = (local, hash);
            _plan.Outputs.Add(new AnimationOutput(provider.Container.Label, destination.GamePath, local, hash));
            return local;
        }

        /// <summary>The file written for each content of a source file, which every race and place that gets it shares.</summary>
        private readonly Dictionary<(string File, string Hash), string> _contentLocals = new();

        /// <summary>
        /// Where a swapped file goes. A mod that lays its files out like the game paths
        /// (<c>…/chara/human/c0101/animation/…/emote/pose03_loop.pap</c>) gets the destination's
        /// game path under the same prefix; otherwise the file stays next to the source, named
        /// after the destination, in a race folder when several races would share that name: when
        /// the mod has several, or for a race that followed the file (<paramref name="follower"/>).
        /// </summary>
        private string SwapLocal(Provider provider, PapPath destination, bool follower = false)
        {
            // Where it already is (a slot group's option for its own slot), it keeps its own name.
            if (provider.RetargetedFrom == null && destination.GamePath == provider.Path.GamePath) return GamePath.ToLocal(provider.Local);
            // A target race's file is named after the source race's, which it is made from.
            var origin = provider.RetargetedFrom is { } from ? provider.Path.WithRace(from) : provider.Path;
            if (Mirrored(provider.Local, origin.GamePath, destination.GamePath) is { } mirrored) return mirrored;

            var folder = Path.GetDirectoryName(GamePath.ToLocal(provider.Local)) ?? string.Empty;
            // A folder named like the game's (emote\ for an emote's file) becomes the destination's
            // (resident\ for the idle), as for a file laid out like its game path.
            var sourceFolder = Path.GetDirectoryName(GamePath.ToLocal(origin.Key));
            var destinationFolder = Path.GetDirectoryName(GamePath.ToLocal(destination.Key));
            if (!string.IsNullOrEmpty(sourceFolder) && !string.IsNullOrEmpty(destinationFolder) &&
                !string.Equals(sourceFolder, destinationFolder, StringComparison.OrdinalIgnoreCase) &&
                folder.EndsWith(sourceFolder, StringComparison.OrdinalIgnoreCase) &&
                (folder.Length == sourceFolder.Length || folder[folder.Length - sourceFolder.Length - 1] == '\\'))
                folder = folder[..^sourceFolder.Length] + destinationFolder;
            if (_races > 1 || destination.IsFacial || follower) folder = Path.Combine(folder, $"c{destination.Race:D4}");
            // A race has a pack per face animation set, all named after the pose.
            if (destination.IsFacial) folder = Path.Combine(folder, destination.Set);
            return Path.Combine(folder, Path.GetFileName(destination.Key) + ".pap");
        }

        /// <summary>
        /// Renames the animations the source location plays to the names the destination
        /// location plays. Which entry a location plays is named by its action timeline
        /// (<c>chara/action/{key}.tmb</c>); a PAP may hold more, such as the hit reaction
        /// <c>resident/idle.pap</c> carries next to the idle. Those are left alone. Returns the file and its hash.
        /// </summary>
        private (byte[] Bytes, string Hash) RenameFor(byte[] bytes, PapPath source, PapPath destination)
        {
            if (source.IsFacial)
            {
                var face = RenameFace(bytes, source, destination);
                return (face, AnimationConversionPlan.Hash(face));
            }
            var pap = new PapFile(bytes);
            var body = pap.BodyEntries.ToList();
            if (body.Count == 0) throw new InvalidDataException("The file has no body animation to move.");

            // Swaps only write where the game has a file of its own (see GameHas), which names the animations.
            if (Game(destination.GamePath) is not { } game)
                throw new InvalidDataException(
                    $"The game has no animation at {destination.GamePath}, so there is no name to give the converted animation.");
            var destinationBody = new PapFile(game).BodyEntries.ToList();

            var from = Played(source, body);
            var to = Played(destination, destinationBody);
            if (from.Count != to.Count)
                throw new InvalidDataException($"It plays {from.Count} body animation(s) but {destination.Key} plays {to.Count}; " +
                                               "the animations cannot be paired.");
            if (from.Count > 1)
                Warn("multiple_animations", $"{source.Key} plays {from.Count} body animations; they are paired with {destination.Key}'s in order.");

            var entries = new Dictionary<int, string>();
            var motions = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < from.Count; i++)
            {
                // Timelines name what they play, so two animations of one name can only go to one name, their own included.
                if (motions.TryGetValue(from[i].Entry.Name, out var previous) && previous != to[i].Entry.Name)
                    throw new InvalidDataException($"The animation name '{from[i].Entry.Name}' is used twice with different destinations.");
                motions[from[i].Entry.Name] = to[i].Entry.Name;
                if (from[i].Entry.Name != to[i].Entry.Name) entries[from[i].Index] = to[i].Entry.Name;
            }
            if (entries.Count == 0) return (bytes, SourceHash(bytes));
            var names = pap.Entries.Select((e, i) => entries.GetValueOrDefault(i, e.Name)).ToList();
            // Every race's file names its animations alike, so one source file mostly gets the same names for all of them.
            var key = (bytes, string.Join('\0', names));
            if (_renamed.TryGetValue(key, out var known)) return known;
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
                throw new InvalidDataException($"Renaming would give two animations in the file the same name ({string.Join(", ", names)}).");

            var renamed = pap.WithEntryNames(entries);
            // Timelines that do not reference their own animation are left as they are.
            var referenced = PapTimeline.ReadStrings(renamed).Where(s => s.IsMotion).Select(s => s.Value).ToHashSet(StringComparer.Ordinal);
            var applicable = motions.Where(m => m.Key != m.Value && referenced.Contains(m.Key)).ToDictionary(m => m.Key, m => m.Value, StringComparer.Ordinal);
            if (applicable.Count > 0) renamed = PapTimeline.RenameMotions(renamed, applicable);
            return _renamed[key] = (renamed, AnimationConversionPlan.Hash(renamed));
        }

        /// <summary>
        /// Source files renamed, by the array itself, of which there is one per file and race it was rebuilt for, and the
        /// names its entries got.
        /// </summary>
        private readonly Dictionary<(byte[] Source, string Names), (byte[] Bytes, string Hash)> _renamed = new();

        private readonly Dictionary<byte[], string> _sourceHashes = new();

        /// <summary>The hash of a source file as it is, worked out once for every race that plays it.</summary>
        private string SourceHash(byte[] source)
            => _sourceHashes.TryGetValue(source, out var hash) ? hash : _sourceHashes[source] = AnimationConversionPlan.Hash(source);

        /// <summary>
        /// A facial expression's pack moved to another pose: the game plays <c>cfxf_{pose}</c> from
        /// <c>nonresident/{pose}.pap</c>, so the face and its timeline are renamed to the
        /// destination pose. Other faces the pack holds are left alone. A pose the game keeps in
        /// the shared resident pack cannot be a destination: that pack holds every face at once.
        /// </summary>
        private byte[] RenameFace(byte[] bytes, PapPath source, PapPath destination)
        {
            var from = GameExpressions.EntryName(source.Key);
            var to = GameExpressions.EntryName(destination.Key);
            var pap = new PapFile(bytes);
            var index = pap.Entries.ToList().FindIndex(e => e.Name == from);
            if (index < 0)
                throw new InvalidDataException($"It holds no {from}, the face the game plays for {source.Key}, so there is no face to move.");

            if (Game(destination.GamePath) == null)
            {
                var resident = Game(GameExpressions.ResidentPack(destination.Race, destination.Set));
                var shared = false;
                try { shared = resident != null && new PapFile(resident).Entries.Any(e => e.Name == to); }
                catch (InvalidDataException) { /* unreadable: not known to be shared */ }
                if (shared)
                    throw new InvalidDataException(
                        $"{_destinationLabel ?? destination.Key} is kept in {RaceNames.Describe(destination.Race)}'s shared face pack " +
                        $"({destination.Set}/resident/face.pap) with every other face, so it cannot be replaced on its own.");
                Note("no_game_face",
                    $"The game has no {_destinationLabel ?? destination.Key} of its own for {RaceNames.Describe(destination.Race)} " +
                    $"in {destination.Set}; the face is placed there anyway.");
            }

            if (from == to) return bytes;
            if (pap.Entries.Any(e => e.Name == to))
                throw new InvalidDataException($"It already holds {to} beside {from}, so renaming would give both the same name.");
            var renamed = pap.WithEntryNames(new Dictionary<int, string> { [index] = to });
            return PapTimeline.ReadStrings(renamed).Any(s => s.IsMotion && s.Value == from)
                ? PapTimeline.RenameMotions(renamed, new Dictionary<string, string> { [from] = to })
                : renamed;
        }

        /// <summary>
        /// <paramref name="local"/> moved along with its file: when it spells out the game path it
        /// replaces, as whole folders (<c>mymod\chara\...</c>), that part becomes <paramref name="to"/>.
        /// Null when it does not, and the caller picks a name of its own.
        /// </summary>
        private static string? Mirrored(string local, string from, string to)
        {
            local = GamePath.ToLocal(local);
            var suffix = GamePath.ToLocal(from);
            return local.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                   (local.Length == suffix.Length || local[local.Length - suffix.Length - 1] == '\\')
                ? local[..^suffix.Length] + GamePath.ToLocal(to)
                : null;
        }

        /// <summary>
        /// The expression's own timeline (<c>chara/action/facial/pose/{pose}.tmb</c>), which names
        /// the face's pack and sets its pace, moves with the face: in every container that has
        /// one, so options such as speed choices keep working at the new pose.
        /// </summary>
        private void SwapFaceTimelines(AnimationSwapVariant variant)
        {
            var poses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (from, to) in variant.Locations)
                if (PapPath.TryAt(101, from, out var source) && source.IsFacial &&
                    PapPath.TryAt(101, to, out var destination) && destination.IsFacial)
                    poses.TryAdd(source.Key, destination.Key);

            foreach (var (fromPose, toPose) in poses.Where(p => p.Key != p.Value))
            {
                var sourcePath = GameExpressions.TimelinePath(fromPose);
                var destinationPath = GameExpressions.TimelinePath(toPose);
                var moved = false;
                foreach (var container in _mod.Containers)
                foreach (var (key, local) in container.FileEntries())
                {
                    if (GamePath.Normalize(key) != sourcePath) continue;
                    moved = true;
                    var full = _context.Folder.Resolve(GamePath.ToLocal(local));
                    if (Local(full) is not { } bytes) continue;

                    byte[] content;
                    try
                    {
                        var timeline = TmbTimeline.Parse(bytes);
                        timeline.RenameMotions(new Dictionary<string, string>
                            { [GameExpressions.EntryName(fromPose)] = GameExpressions.EntryName(toPose) });
                        if (timeline.FacePack == fromPose) timeline.FacePack = toPose;
                        content = timeline.ToArray();
                    }
                    catch (InvalidDataException ex)
                    {
                        Block("timeline_swap_failed", $"{container.Label}: {sourcePath}: {ex.Message}");
                        continue;
                    }

                    var sourceLocal = GamePath.ToLocal(local);
                    var wanted = Mirrored(sourceLocal, sourcePath, destinationPath)
                                 ?? Path.Combine(Path.GetDirectoryName(sourceLocal) ?? string.Empty, toPose + ".tmb");
                    var written = _locals.Reserve(wanted, null);
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, Path.GetRelativePath(_root, full), written, content,
                        $"moved to {destinationPath}"));
                    _movedTimelines.Add(sourceLocal);

                    var output = Result.GetContainer(container.Address);
                    MapFile(output, destinationPath, written, warn: true);
                    if (!_request.KeepOriginal && output.Files is { } files && GamePath.FindKey(files, sourcePath) is { } old)
                        files.Remove(old);
                    _plan.Outputs.Add(new AnimationOutput(container.Label, destinationPath, written, AnimationConversionPlan.Hash(content)));
                    _plan.Changes.Add(new PlanChange("Game path", container.Label, sourcePath, destinationPath));
                }
                if (!moved)
                    Note("no_face_timeline",
                        $"The mod has no timeline of its own for {fromPose}, so {_destinationLabel ?? toPose} plays the face " +
                        "at the pace the game plays that expression.");
            }
        }

        /// <summary>
        /// The entries of <paramref name="body"/> the action timeline of <paramref name="path"/>
        /// plays, in file order; every body entry when the timeline is unknown or names none.
        /// </summary>
        private List<(PapFile.Entry Entry, int Index)> Played(PapPath path, List<(PapFile.Entry Entry, int Index)> body)
        {
            var timeline = $"chara/action/{AnimationKeys.TimelineKey(path.Key)}.tmb";
            var bytes = ModFile(timeline) ?? Game(timeline);
            if (bytes == null) return body;
            try
            {
                var motions = PapTimeline.ReadActionTimeline(bytes).Where(s => s.IsMotion).Select(s => s.Value).ToHashSet(StringComparer.Ordinal);
                var played = body.Where(e => motions.Contains(e.Entry.Name)).ToList();
                return played.Count > 0 ? played : body;
            }
            catch (InvalidDataException)
            {
                return body;
            }
        }

        /// <summary>A file the mod itself provides for <paramref name="gamePath"/>, default files first.</summary>
        private byte[]? ModFile(string gamePath)
        {
            if (_modFiles == null)
            {
                _modFiles = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var container in _mod.Containers)
                foreach (var (key, local) in container.FileEntries())
                    _modFiles.TryAdd(GamePath.Normalize(key), local);
            }
            return _modFiles.TryGetValue(gamePath, out var found) ? Local(_context.Folder.Resolve(GamePath.ToLocal(found))) : null;
        }

        /// <summary>The first file the mod has for each game path, for <see cref="ModFile"/>.</summary>
        private Dictionary<string, string>? _modFiles;

        private string Write(byte[] content, string wanted, Provider provider, string reason)
        {
            var local = _locals.Reserve(wanted, null);
            _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write,
                Path.GetRelativePath(_root, provider.FullPath), local, content, reason));
            return local;
        }
    }
}
