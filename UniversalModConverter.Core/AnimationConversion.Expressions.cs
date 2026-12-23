using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>
        /// Attaching a face on its own: every animation keeps its game path and its timeline gets
        /// the face. In place and in a new mod the file is edited; added to this mod, the edited
        /// animations go into an option group beside the originals.
        /// </summary>
        private void PlanExpression(List<Provider> providers)
        {
            if (_request.Expression == null) { Block("no_expression", "Choose the expression to attach."); return; }
            if (_request.Mode.KeepsSource()) PlanExpressionGroup(providers, _request.Expression.Label);
            else EditAtSource(providers);
        }

        /// <summary>
        /// The animation where it is, with the expression attached when there is one: converting
        /// in place edits its file, or a copy where another animation of the mod plays that file too,
        /// and a new mod gets its own copy in every container that plays it.
        /// </summary>
        private void EditAtSource(List<Provider> providers)
        {
            var label = _request.Expression?.Label;
            var reason = label == null ? "copied" : $"expression {label} attached";
            // One output file per distinct result. Every container, race and location that plays a
            // file with the same face shares its edited version; one that needs the file edited
            // differently (another race's face pack, another animation in it) gets its own copy,
            // since a file can only hold one of them.
            var edited = new Dictionary<(string File, string Hash), string>();
            var editedInPlace = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Files a key that was not selected plays (a walk mapped to several weapon folders) stay as they are.
            var selected = _providers.Select(p => (p.Container.Address, GamePath.Normalize(p.Key))).ToHashSet();
            var playedElsewhere = Result.Containers
                .SelectMany(c => c.FileEntries().Where(e => !selected.Contains((c.Address, GamePath.Normalize(e.Key)))))
                .Select(e => GamePath.NormalizeLocal(e.Local)).ToHashSet(StringComparer.Ordinal);
            foreach (var provider in providers)
            {
                if (Local(provider.FullPath) is not { } bytes) continue;
                if (WithExpression(bytes, provider.Path) is not { } content) continue;

                var hash = AnimationConversionPlan.Hash(content);
                var relative = GamePath.ToLocal(provider.Local);
                if (!edited.TryGetValue((provider.FullPath, hash), out var local))
                {
                    if (_request.Mode.EditsSourceMod() && !playedElsewhere.Contains(GamePath.NormalizeLocal(provider.Local)) &&
                        editedInPlace.Add(provider.FullPath))
                    {
                        // The same file, edited: the key keeps pointing at it.
                        local = _locals.Reserve(relative, relative);
                        _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, local, content, reason));
                    }
                    else local = Write(content, relative, provider, reason);
                    edited[(provider.FullPath, hash)] = local;
                }

                // A new mod's containers start out empty, so each maps its key again; in place only
                // a key whose file became a copy of its own changes.
                var files = Result.GetContainer(provider.Container.Address).GetOrCreateFiles();
                if (!_request.Mode.EditsSourceMod() ||
                    !string.Equals(GamePath.NormalizeLocal(local), GamePath.NormalizeLocal(provider.Local), StringComparison.Ordinal))
                    files[GamePath.FindKey(files, provider.Path.GamePath) ?? provider.Path.GamePath] = GamePath.ToLocal(local);

                _written[(provider.FullPath, provider.Path.GamePath)] = (local, hash);
                _plan.Outputs.Add(new AnimationOutput(provider.Container.Label, provider.Path.GamePath, local, hash));
                _plan.Changes.Add(label == null
                    ? new PlanChange("Game path", provider.Container.Label, GamePath.Normalize(provider.Key), provider.Path.GamePath)
                    : new PlanChange("Expression", provider.Container.Label, GamePath.Normalize(provider.Key), label));
            }
        }

        /// <summary>
        /// Attaching a face beside the original: a new single-select group whose option plays the
        /// edited animations, after an empty "-" that plays the originals. The group outranks the
        /// mod's other groups, so its choice wins over the containers the originals live in, which
        /// stay as they are; it starts on the face, since that is what was asked for. Target races
        /// of a retarget are in it too, with their rebuilt animation. The option also holds what the
        /// animations load from the options they were taken from (see <see cref="AddOptionCompanions"/>).
        /// </summary>
        private void PlanExpressionGroup(List<Provider> providers, string label)
        {
            var sources = OneSourcePerPath(providers);
            if (_plan.HasBlockers) return;

            var name = ModGroupBuilder.UniqueName(Result, ExpressionGroupName);
            var scope = $"{name} / {label}";
            var files = new JsonObject();
            var edited = new Dictionary<(string File, string Hash), string>();
            foreach (var provider in sources)
            {
                var destination = provider.Path;
                if (provider.RetargetedFrom != null)
                {
                    // A target race without a file to load gets none (see PlaceRetargeted).
                    if (Game(Loaded(provider.Path).GamePath) == null || CopyPath(provider, provider.Path) is not { } copy) continue;
                    destination = copy;
                    // Two target races may load the same file.
                    if (files.ContainsKey(destination.GamePath)) continue;
                }
                if (Content(provider, destination.Race) is not { } bytes) continue;
                if (WithExpression(bytes, destination) is not { } content) continue;

                var hash = AnimationConversionPlan.Hash(content);
                if (!edited.TryGetValue((provider.FullPath, hash), out var local))
                    edited[(provider.FullPath, hash)] = local = Write(content, AtSourceLocal(provider, destination.Race), provider,
                        provider.RetargetedFrom == null
                            ? $"expression {label} attached"
                            : $"{RebuiltReason(provider, destination.Race)}, expression {label} attached");
                files[destination.GamePath] = GamePath.ToLocal(local);
                _plan.Outputs.Add(new AnimationOutput(scope, destination.GamePath, local, hash));
                _plan.Changes.Add(new PlanChange("Expression", scope, GamePath.Normalize(provider.Key), label));
            }
            if (files.Count == 0) return;

            var options = new JsonArray
            {
                ModGroupBuilder.OffOption(),
                ModGroupBuilder.Option(label, string.Empty, files),
            };
            AddOptionCompanions(sources, TakenFrom(sources), options, scope, moves: false);
            _plan.Changes.Add(ModGroupBuilder.Add(Result, name,
                "Plays the animation with the expression; \"-\" plays it without. Created by Universal Mod Converter.",
                ModGroupBuilder.TopPriority(Result) + 1, "Single", 1, options));
        }

        private readonly Dictionary<ushort, FacialAnimation?> _faces = new();

        /// <summary>
        /// The face <paramref name="race"/> plays, found once. A game expression is looked up in
        /// that race's own face animations, or the nearest skeleton parent's when the race has
        /// none; another mod's face is played by name. Null when there is none, which blocks the
        /// plan, unless it is only wanted for races that followed a file (<paramref name="follower"/>).
        /// </summary>
        private FacialAnimation? Face(ushort race, bool follower = false)
        {
            if (!_faces.TryGetValue(race, out var face)) face = FindFace(race);
            if (face == null && !follower && _facesMissing.Add(race))
                Block("expression_missing", $"The expression {_request.Expression!.Label} could not be found for {RaceNames.Describe(race)}.");
            return face;
        }

        private readonly HashSet<ushort> _facesMissing = [];

        private FacialAnimation? FindFace(ushort race)
        {
            var expression = _request.Expression!;
            var face = expression.Face;
            if (expression.Pose is { } pose)
                face = ResolvingRace(race, r => GameExpressions.Find(r, pose, Game) != null, _owner._parentRace) is { } owner
                    ? GameExpressions.Find(owner, pose, Game)
                    : null;

            // A face with no timing of its own plays as the game plays it as an emote, if it does.
            if (face is { Timing: null } && FaceTiming.ExpressionTimeline(face.Entry) is { } emote && Game(emote) is { } tmb)
            {
                try
                {
                    face = face with { Timing = TmbTimeline.Parse(tmb).TimingOf(face.Entry) };
                }
                catch (InvalidDataException)
                {
                    // Unreadable: the face holds its first frame instead.
                }
            }

            if (face != null && expression.Pose == null)
            {
                if (_faces.Count == 0)
                    Note("expression_from_mod",
                        $"{expression.Label} plays from the face animations of the mod it comes from" +
                        (face.Pack == null ? string.Empty : $" (the face pack '{face.Pack}')") +
                        ": keep that mod enabled, or the face falls back to the game's own of that name, if there is one.");
                // Played by name from the character's own pack, or its skeleton parent's.
                var found = face;
                if (ResolvingRace(race, r => expression.PackRaces.Contains(r) || GameExpressions.Has(r, found, Game),
                        _owner._parentRace) == null)
                    Warn("expression_race_missing",
                        $"{expression.Label}: neither that mod nor the game has this face for {RaceNames.Describe(race)}, " +
                        "so that race shows no face.");
            }
            return _faces[race] = face;
        }

        /// <summary>
        /// The animation for <paramref name="path"/> with the chosen expression attached to what
        /// that path plays, or unchanged when none was chosen. Null when attaching failed, which
        /// blocks the plan; for races that only followed a file there (<paramref name="follower"/>)
        /// it is a warning, and they keep the game's animation.
        /// </summary>
        private byte[]? WithExpression(byte[] content, PapPath path, bool follower = false)
        {
            if (_request.Expression is not { } expression) return content;
            if (Face(path.Race, follower) is not { } face)
            {
                if (follower)
                    Warn("follower_skipped", $"The expression {expression.Label} could not be found for {RaceNames.Describe(path.Race)}, " +
                                             $"so the races that play its {path.Key} keep the game's animation there.");
                return null;
            }

            try
            {
                var notes = new List<string>();
                var played = Played(path, new PapFile(content).BodyEntries.ToList()).Select(e => e.Entry.Name).ToHashSet(StringComparer.Ordinal);
                var result = PapExpressions.Attach(content, face, played, notes);
                foreach (var note in notes) Note("expression_note", $"{path.Key}: {note}");
                return result;
            }
            catch (InvalidDataException ex)
            {
                if (follower)
                    Warn("follower_skipped", $"{RaceNames.Name(path.Race)}'s {path.Key}: attaching {expression.Label} failed ({ex.Message}), " +
                                             "so the races that play it keep the game's animation there.");
                else Block("expression_failed", $"{path.Key}: attaching {expression.Label} failed: {ex.Message}");
                return null;
            }
        }
    }
}
