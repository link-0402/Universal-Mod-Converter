using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UniversalModConverter.Core;

public sealed record GearConversionRequest(GearItem Source, GearItem Target, ConversionOutputMode Mode)
{
    /// <summary>
    /// Added to the mod: the option the converted item's new files go into instead of beside the
    /// source's (see <see cref="Core.ConvertedOption"/>), or null to add them beside.
    /// </summary>
    public ConvertedOptionRequest? ConvertedOption { get; init; }

    /// <summary>
    /// A race conversion: the item stays the same (<see cref="Target"/> is <see cref="Source"/>),
    /// and the model the mod ships for one race becomes another race's, reshaped for it. Null for
    /// a conversion to another item.
    /// </summary>
    public GearRaceChange? Race { get; init; }
}

/// <summary>The races a gear race conversion moves the item's model between.</summary>
public readonly record struct GearRaceChange(ushort Source, ushort Target);

/// <summary>Which gear can be converted to another race, and to which races.</summary>
public static class GearRaceConversion
{
    /// <summary>
    /// Head gear, facewear and accessories. The other slots are shaped to the body, whose skin
    /// and body parts a reshaped model cannot bring along.
    /// </summary>
    public static bool Supports(GearSlot slot) => !slot.IsBodyShaped();

    /// <summary>Races the model of <paramref name="source"/> may become: any other, Lalafell only among Lalafell.</summary>
    public static IReadOnlyList<ushort> Targets(ushort source)
        => GenderRaces.Playable.Where(r => r != source && CustomizationTargets.IsLalafell(r) == CustomizationTargets.IsLalafell(source))
            .ToArray();

    /// <summary>Why the request cannot convert between its races, or null.</summary>
    public static string? BlockReason(GearItem source, GearItem target, GearRaceChange race)
    {
        if (!Supports(source.Slot))
            return $"Only head gear, facewear and accessories can be converted to another race, not {source.Slot.Label()} gear.";
        if (source.Slot != target.Slot || source.SetId != target.SetId)
            return "A race conversion keeps the item. Convert it to another item separately.";
        if (!GenderRaces.Playable.Contains(race.Source) || !GenderRaces.Playable.Contains(race.Target))
            return "Both races must be playable races.";
        if (race.Source == race.Target) return "Source and target are the same race.";
        if (!Targets(race.Source).Contains(race.Target))
            return "Lalafell can only be converted to and from other Lalafell.";
        return null;
    }

    /// <summary>The race code in a model's file name, as in <c>c0101e6001_met.mdl</c>, replaced.</summary>
    public static string RenameModel(string fileName, GearItem item, GearRaceChange race)
    {
        var token = $"{item.PathEndpoint.Token}_{item.Slot.Suffix()}";
        return fileName.Replace($"c{race.Source:D4}{token}", $"c{race.Target:D4}{token}", StringComparison.OrdinalIgnoreCase);
    }
}

public enum LocalFileOperation
{
    /// <summary>Copy <c>Source</c> to <c>Destination</c> unchanged (new mods only).</summary>
    Copy,

    /// <summary>Write <c>Content</c> to <c>Destination</c>, creating or replacing it.</summary>
    Write,

    /// <summary>Rename <c>Source</c> to <c>Destination</c> (in place only).</summary>
    Move,

    /// <summary>Remove <c>Source</c> (in place only, after its content was written elsewhere).</summary>
    Delete,
}

/// <summary>One mod-relative file operation. Paths use Penumbra's backslash separators.</summary>
public sealed record PlannedFileOperation(
    LocalFileOperation Operation, string? Source, string Destination, byte[]? Content, string Reason);

/// <summary>A human-readable line of the preview.</summary>
public sealed record GearPlanChange(string Category, string Scope, string From, string To);

public sealed class GearConversionPlan : ModFilePlan
{
    internal GearConversionPlan(GearConversionRequest request, PenumbraMod result) : base(result)
    {
        Request = request;
    }

    public GearConversionRequest Request { get; }

    public override ConversionOutputMode Mode => Request.Mode;

    /// <summary>Where the converted item's own option went, when it got one (see <see cref="Core.ConvertedOption"/>).</summary>
    public ConvertedOptionPlacement? ConvertedPlacement { get; internal set; }

    /// <summary>Source game path → target game path for every converted resource.</summary>
    public Dictionary<string, string> GamePathMap { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The mod file each converted model came from, by the container holding it and the model's
    /// target game path. Converting renames paths but never reorders meshes or parts, so the
    /// source file shows the same parts at the same indices; the Parts window previews them
    /// on a character wearing the source item.
    /// </summary>
    public Dictionary<(ContainerAddress Container, string TargetPath), string> ModelSources { get; } = [];
}

/// <summary>
/// Plans gear (equipment, accessory and facewear) conversions on game paths, the only
/// thing Penumbra and the game resolve. Local file names are arbitrary and never used to
/// decide what belongs to an item.
///
/// The dependency walk mirrors the game: a model at <c>{root}/model/...</c> loads its
/// short material names from <c>{root}/material/v{IMC MaterialId}/</c>, materials load
/// full texture paths, and VFX load full texture paths. Every resource reached this way
/// that lives under the source root and is supplied by the mod is retargeted to the
/// target root. Only the models the mod ships are converted; vanilla resources those
/// models depend on (materials the mod does not ship) are copied from the game so the
/// target never references files that do not exist.
/// </summary>
public sealed partial class GearConversionPlanner(IGameFileProvider game)
{
    /// <summary>Plans one conversion on its own, finishing the mod definition as it goes.</summary>
    public GearConversionPlan Plan(string modDirectory, GearConversionRequest request)
    {
        var context = new ModPlanContext(modDirectory, request.Mode);
        var plan = Plan(context, request);
        context.RunFinalizers();
        return plan;
    }

    /// <summary>
    /// Plans one conversion into a shared context. The caller runs the finalizers once every
    /// conversion of the run has been planned.
    /// </summary>
    public GearConversionPlan Plan(ModPlanContext context, GearConversionRequest request)
    {
        if (context.Mode != request.Mode)
            throw new ArgumentException("The request and the planning context disagree about the output mode.",
                nameof(request));
        return new Session(game, context, request).Run();
    }

    [GeneratedRegex(@"/material/v(?<variant>\d{4})/(?<name>[^/]+)$", RegexOptions.CultureInvariant)]
    internal static partial Regex MaterialPathRegex();

    [GeneratedRegex(@"/vfx/eff/v[ea](?<id>\d{4})\.avfx$", RegexOptions.CultureInvariant)]
    private static partial Regex VfxPathRegex();

    private sealed record FileProvider(ModContainer Container, string Key, string Local, string FullPath);

    private sealed record SwapProvider(ModContainer Container, string Key, string Target);

    private sealed class Session
    {
        private readonly IGameFileProvider _game;
        private readonly ModPlanContext _context;
        private readonly string _root;
        private readonly GearConversionRequest _request;
        private readonly GearItem _src;
        private readonly GearItem _tgt;
        private readonly GearPathEndpoint _srcEp;
        private readonly GearPathEndpoint _tgtEp;
        private readonly string _srcRoot;
        private readonly PenumbraMod _mod;
        private readonly GearConversionPlan _plan;

        private readonly Dictionary<string, List<FileProvider>> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<SwapProvider>> _swaps = new(StringComparer.Ordinal);
        private readonly Dictionary<string, byte[]?> _localCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, byte[]?> _gameCache = new(StringComparer.Ordinal);

        /// <summary>Source path → target path for resources under the source root.</summary>
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);
        /// <summary>Material paths a model of the source loads (the rest are retextures of its own models).</summary>
        private readonly HashSet<string> _modelMaterials = new(StringComparer.Ordinal);

        /// <summary>Mod-supplied resources outside the source root the conversion needs unchanged.</summary>
        private readonly HashSet<string> _dependencies = new(StringComparer.Ordinal);

        /// <summary>Vanilla resources (source path → bytes) the target needs in the default container.</summary>
        private readonly SortedDictionary<string, byte[]> _generated = new(StringComparer.Ordinal);

        private readonly HashSet<string> _visited = new(StringComparer.Ordinal);
        private readonly Queue<string> _queue = new();

        /// <summary>Material file name → material folders (vNNNN) the mod supplies under the source root.</summary>
        private readonly Dictionary<string, SortedSet<int>> _materialFolders = new(StringComparer.Ordinal);

        private ushort _sourceVariant;
        private ImcEntry _sourceEntry;

        /// <summary>The game's own entry of the source variant, or null when it has none.</summary>
        private ImcEntry? _sourceVanilla;

        /// <summary>Material folders options switch the source variant to, besides the default one.</summary>
        private readonly SortedSet<int> _optionMaterialIds = [];

        /// <summary>
        /// IMC entries options and IMC groups can give the source variant instead of the default
        /// one. Their VFX and decals are loaded by ID, which no file references.
        /// </summary>
        private readonly List<ImcEntry> _optionEntries = [];
        private readonly SortedDictionary<ushort, ImcEntry> _targetImc = new();

        /// <summary>Part tags past <c>_a</c> that a gear model brings to an accessory, which only Penumbra switches.</summary>
        private readonly SortedSet<string> _accessoryTags = new(StringComparer.Ordinal);

        /// <summary>A race conversion's races, or null for a conversion to another item.</summary>
        private readonly GearRaceChange? _race;

        /// <summary>A race conversion: the route that reshapes the model from the source race to the target race.</summary>
        private RacialDeformationPlan? _route;

        /// <summary>
        /// A race conversion of head gear: the game's extra skeleton for the source race, which the
        /// target race gets an EST entry for beside its model; null when the mod's own entries or
        /// the game's entry for the target race already say what it loads.
        /// </summary>
        private ushort? _raceSkeleton;

        public Session(IGameFileProvider game, ModPlanContext context, GearConversionRequest request)
        {
            _game = game;
            _context = context;
            _root = context.ModDirectory;
            _request = request;
            _src = request.Source;
            _tgt = request.Target;
            _srcEp = _src.PathEndpoint;
            _tgtEp = _tgt.PathEndpoint;
            _srcRoot = _src.Root;
            _race = request.Race;
            _mod = context.Source;
            _plan = new GearConversionPlan(request, context.Result);
            foreach (var file in context.InputFiles) _plan.InputFiles.Add(file);
        }

        private bool EditsSourceMod => _request.Mode.EditsSourceMod();

        /// <summary>
        /// Additive mode: the source item keeps working, so nothing is moved or removed and the
        /// converted paths are added to the containers the source paths already live in.
        /// </summary>
        private bool KeepsSource => _request.Mode.KeepsSource();

        /// <summary>The definition before this conversion, when its new files get an option of their own.</summary>
        private PenumbraMod? _before;

        public GearConversionPlan Run()
        {
            if (_race is { } race)
            {
                if (GearRaceConversion.BlockReason(_src, _tgt, race) is { } reason)
                {
                    Block("race_conversion", reason);
                    return _plan;
                }
            }
            else if (_src.SetId == _tgt.SetId && _src.Slot == _tgt.Slot && _src.IsAccessory == _tgt.IsAccessory)
            {
                Block("identical_roots", "Source and target are the same item slot.");
                return _plan;
            }

            if (_src.Slot == GearSlot.Glasses != (_tgt.Slot == GearSlot.Glasses) &&
                _src.SetId == _tgt.SetId && _src.Slot.Suffix() == _tgt.Slot.Suffix())
            {
                Block("identical_roots", "Head and facewear with the same model ID share every game path.");
                return _plan;
            }

            // In a run, the result already holds what the earlier conversions made.
            if (KeepsSource && _request.ConvertedOption != null) _before = _plan.Result.Clone();
            IndexContainers();
            if (_race != null && !PrepareRaceConversion()) return _plan;
            ResolveVariants();
            SeedAndWalk();

            // Vanilla copies alone are not a conversion: the mod itself must change the item.
            if (!HasModContent())
            {
                Block("empty_plan", $"This mod does not change {Describe(_src)}; there is nothing to convert.");
                return _plan;
            }

            RenameLeftRingRetextures();
            foreach (var (source, target) in _map) _plan.GamePathMap[source] = target;
            foreach (var (source, target) in _map)
                if (source.EndsWith(".mdl", StringComparison.Ordinal) && _files.TryGetValue(source, out var models))
                    foreach (var model in models)
                        _plan.ModelSources.TryAdd((model.Container.Address, target), model.FullPath);
            var rewritten = RewriteContents();
            if (_plan.HasBlockers) return _plan;

            if (EditsSourceMod) BuildInPlace(rewritten);
            else BuildNewMod(rewritten);
            return _plan;
        }

        private bool HasModContent()
            => _map.Keys.Any(k => _files.ContainsKey(k) || _swaps.ContainsKey(k)) ||
               _mod.Containers.Any(c => (c.Manipulations?.OfType<JsonObject>() ?? []).Any(m =>
                   GearManipulations.Retarget(m, _src, _tgt, _sourceVariant, TargetVariants).Kind != RetargetKind.Unrelated)) ||
               _mod.Groups.Any(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, _sourceVariant));

        // ── Indexing ────────────────────────────────────────────────────────

        private void IndexContainers()
        {
            foreach (var container in _mod.Containers)
            {
                foreach (var (key, local) in container.FileEntries())
                {
                    string full;
                    try
                    {
                        full = PathSafety.ResolveRelative(_root, GamePath.ToLocal(local));
                    }
                    catch (Exception ex)
                    {
                        Warn("unsafe_local_path", $"{container.Label}: '{local}' is not a valid mod-local path ({ex.Message}).");
                        continue;
                    }

                    // Penumbra ignores redirects to missing files and the game loads vanilla,
                    // so such entries do not provide anything and are left untouched.
                    if (!File.Exists(full))
                    {
                        Warn("missing_local_file", $"{container.Label}: {local} (for {key}) does not exist and is ignored.");
                        continue;
                    }

                    var path = GamePath.Normalize(key);
                    Add(_files, path, new FileProvider(container, key, local, full));
                    AddMaterialFolder(path);
                }

                foreach (var (key, target) in container.SwapEntries())
                {
                    var path = GamePath.Normalize(key);
                    Add(_swaps, path, new SwapProvider(container, key, target));
                    AddMaterialFolder(path);
                }
            }

            static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
            {
                if (!index.TryGetValue(key, out var list)) index[key] = list = [];
                list.Add(value);
            }
        }

        /// <summary>Also in a race conversion, whose materials stay where they are: the item's other variants load theirs.</summary>
        private void AddMaterialFolder(string path)
        {
            if (!path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal) ||
                MaterialPathRegex().Match(path) is not { Success: true } match) return;
            if (!_materialFolders.TryGetValue(match.Groups["name"].Value, out var folders))
                _materialFolders[match.Groups["name"].Value] = folders = [];
            folders.Add(int.Parse(match.Groups["variant"].Value));
        }

        // ── IMC variants ────────────────────────────────────────────────────

        /// <summary>
        /// Determines the source look (IMC entry of the chosen source variant, including the
        /// mod's own overrides) and every variant of the target set. All target variants are
        /// pointed at the source look so every item sharing the target model shows the
        /// converted model with a material set that exists.
        /// </summary>
        private void ResolveVariants()
        {
            _sourceVariant = _src.Variant > 0 ? _src.Variant : (ushort)1;
            var sourceRows = ReadImc(_src);
            if (sourceRows.TryGetValue(_sourceVariant, out var vanilla))
                _sourceVanilla = _sourceEntry = vanilla;
            else
            {
                _sourceEntry = new ImcEntry(1, 0, 0x3FF, 0, 0, 0);
                Warn("source_imc_missing",
                    $"No IMC entry exists for {Describe(_src)}; assuming material folder v0001 with all attributes visible.");
            }

            var overridden = false;
            foreach (var manipulation in _mod.Default.Manipulations?.OfType<JsonObject>() ?? [])
                if (GearManipulations.IsImcFor(manipulation, _src, _sourceVariant) &&
                    ImcEntry.FromJson(manipulation["Manipulation"]?["Entry"]) is { } entry)
                {
                    _sourceEntry = entry;
                    overridden = true;
                }

            if (!overridden)
                foreach (var group in _mod.Groups.Where(g => g.IsImc))
                    if (GearManipulations.ImcGroupMatches(group.Node, _src, _sourceVariant) &&
                        !(Json.TryGetBool(group.Node["OnlyAttributes"], out var only) && only) &&
                        ImcEntry.FromJson(group.Node["DefaultEntry"]) is { MaterialId: > 0 } entry)
                    {
                        _sourceEntry = entry;
                        break;
                    }

            if (_sourceEntry.MaterialId == 0) _sourceEntry = _sourceEntry with { MaterialId = 1 };

            // Options may point the source variant at material folders of their own. Their IMC
            // entries are retargeted along with it, so the target needs those folders too.
            foreach (var container in _mod.Containers.Where(c => !c.Address.IsDefault))
            foreach (var manipulation in container.Manipulations?.OfType<JsonObject>() ?? [])
                if (GearManipulations.IsImcFor(manipulation, _src, _sourceVariant) &&
                    ImcEntry.FromJson(manipulation["Manipulation"]?["Entry"]) is { } optionEntry)
                    AddOptionEntry(optionEntry);
            // So may IMC groups, which win over the default option's entry.
            foreach (var group in _mod.Groups.Where(g => g.IsImc))
                if (GearManipulations.ImcGroupMatches(group.Node, _src, _sourceVariant) && SourceGroupEntry(group.Node) is { } groupEntry)
                    AddOptionEntry(groupEntry);

            foreach (var (variant, entry) in ReadImc(_tgt)) _targetImc[variant] = entry;
            if (_targetImc.Count == 0)
                Warn("target_imc_missing", $"No IMC data could be read for {Describe(_tgt)}; only variant {TargetVariant} is redirected.");

            if (_sourceEntry.MaterialAnimationId != 0)
                Warn("material_animation",
                    $"The source variant uses material animation {_sourceEntry.MaterialAnimationId}; animation files are not relocated.");

            void AddOptionEntry(ImcEntry entry)
            {
                _optionEntries.Add(entry);
                if (entry.MaterialId > 0 && entry.MaterialId != _sourceEntry.MaterialId)
                    _optionMaterialIds.Add(entry.MaterialId);
            }
        }

        /// <summary>What an IMC group shows the source variant with, whatever the mod's default option says.</summary>
        private ImcEntry? SourceGroupEntry(JsonObject group)
            => GearManipulations.ImcGroupEntry(group, _sourceVanilla) is { } entry
                ? entry.MaterialId == 0 ? entry with { MaterialId = 1 } : entry
                : null;

        private ushort TargetVariant => _tgt.Variant > 0 ? _tgt.Variant : (ushort)1;

        private IReadOnlyList<ushort> TargetVariants
            => _targetImc.Count > 0 ? _targetImc.Keys.ToArray() : [TargetVariant];

        private Dictionary<ushort, ImcEntry> ReadImc(GearItem item)
        {
            var bytes = Game(GearSlots.ImcFile(item));
            return bytes == null
                ? []
                : GameMetadata.ReadImc(bytes, item.Slot.ImcPartIndex()).ToDictionary(r => r.Variant, r => r.Entry);
        }

        // ── Dependency walk ─────────────────────────────────────────────────

        private void SeedAndWalk()
        {
            if (_race != null)
            {
                // Only the model changes: it is the only path named for its race. Its materials and
                // textures stay where they are, loaded by both races' models, and so do the effects
                // and decals of the item's IMC entries, which every race and variant shares.
                Enqueue(RaceSourceModel);
                foreach (var entry in ItemEntries())
                {
                    if (entry.VfxId != 0) Enqueue(GamePath.Normalize(GearSlots.VfxPath(_src, entry.VfxId)));
                    if (entry.DecalId != 0) Enqueue(GamePath.Normalize(GearSlots.DecalPath(entry.DecalId)));
                }
                PlanRaceSkeletons();
                while (_queue.Count > 0) Visit(_queue.Dequeue());
                return;
            }

            foreach (var race in GenderRaces.Playable)
            {
                // Only the models the mod ships are converted. A race it has no model for keeps
                // seeing the target's own model, rather than a vanilla copy of the source's.
                var model = GamePath.Normalize(GearSlots.ModelPath(_src, race));
                if (_files.ContainsKey(model) || _swaps.ContainsKey(model))
                    Enqueue(model);
            }

            // TexTools-style catch-all: anything under the source root that carries this slot's
            // item token belongs to the item even when nothing references it.
            var slotToken = $"{_srcEp.Token}_{_src.Slot.Suffix()}";
            foreach (var path in _files.Keys.Concat(_swaps.Keys))
                if (IsOwned(path) && ContainsToken(Path.GetFileName(path), slotToken))
                    Enqueue(path);
            // A left ring has no material of its own: every one of the game's left ring models
            // loads the right ring's, so a left ring retexture is a _rir material.
            if (_src.Slot == GearSlot.LFinger)
            {
                var rightToken = $"{_srcEp.Token}_{GearSlot.RFinger.Suffix()}";
                foreach (var path in _files.Keys.Concat(_swaps.Keys))
                    if (path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal) &&
                        path.EndsWith(".mtrl", StringComparison.Ordinal) && ContainsToken(Path.GetFileName(path), rightToken))
                        Enqueue(path);
            }

            // The item's metadata loads files by ID, not by a reference in another file: the VFX
            // and decal of every look its entries give it, and the extra skeletons its EST entries
            // name. Those the mod supplies come along (a VFX colour option, say).
            if (_sourceEntry.VfxId != 0)
            {
                var vfx = GamePath.Normalize(GearSlots.VfxPath(_src, _sourceEntry.VfxId));
                if (!ProvidedIn(vfx, _mod.Default) && Game(vfx) is { } vanilla) Generate(vfx, vanilla);
                Enqueue(vfx);
            }
            foreach (var vfxId in _optionEntries.Select(e => e.VfxId).Where(id => id != 0 && id != _sourceEntry.VfxId).Distinct())
            {
                // Like an option's material folder: the game's copy only when no container supplies it.
                var vfx = GamePath.Normalize(GearSlots.VfxPath(_src, vfxId));
                if (!_files.ContainsKey(vfx) && !_swaps.ContainsKey(vfx) && !_generated.ContainsKey(vfx) &&
                    Game(vfx) is { } vanilla)
                    Generate(vfx, vanilla);
                Enqueue(vfx);
            }
            foreach (var decalId in _optionEntries.Append(_sourceEntry).Select(e => e.DecalId).Where(id => id != 0).Distinct())
                Enqueue(GamePath.Normalize(GearSlots.DecalPath(decalId)));
            foreach (var folder in ExtraSkeletonFolders())
            foreach (var path in _files.Keys.Concat(_swaps.Keys))
                if (path.StartsWith(folder, StringComparison.Ordinal))
                    Enqueue(path);

            while (_queue.Count > 0) Visit(_queue.Dequeue());
        }

        /// <summary>Every IMC entry the source item has, whatever the variant: the game's, those of the mod's options and those of its IMC groups.</summary>
        private IEnumerable<ImcEntry> ItemEntries()
            => ReadImc(_src).Values
                .Concat(_mod.Containers.SelectMany(c => c.Manipulations?.OfType<JsonObject>() ?? [])
                    .Where(m => GearManipulations.IsImcFor(m, _src, null))
                    .Select(m => ImcEntry.FromJson(m["Manipulation"]?["Entry"])).OfType<ImcEntry>())
                .Concat(_mod.Groups.Where(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, null))
                    .Select(g => GearManipulations.ImcGroupEntry(g.Node, _sourceVanilla)).OfType<ImcEntry>());

        /// <summary>
        /// The folders of the extra skeletons the converted item uses: those the mod's EST entries
        /// give the source, and the game's own, which <see cref="InjectDefaults"/> carries over.
        /// None when the target slot cannot load the source's.
        /// </summary>
        private HashSet<string> ExtraSkeletonFolders()
        {
            var folders = new HashSet<string>(StringComparer.Ordinal);
            if (_src.Slot.EstType() is null || _tgt.Slot.EstType() != _src.Slot.EstType()) return folders;

            foreach (var container in _mod.Containers)
            foreach (var manipulation in container.Manipulations?.OfType<JsonObject>() ?? [])
                if (GearManipulations.IsEstFor(manipulation, _src) &&
                    manipulation["Manipulation"] is JsonObject m &&
                    Json.TryGetInt(m["Entry"], out var skeleton) && skeleton != 0 &&
                    GenderRaces.TryParse(Json.GetString(m["Race"]), Json.GetString(m["Gender"]), out var race))
                    folders.Add(GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)!);

            if (_src.Slot.EstFile() is { } estFile && Game(estFile) is { } est)
                foreach (var race in GenderRaces.Playable)
                {
                    ushort skeleton;
                    try { ExtraSkeletonTable.TryGet(est, race, _src.SetId, out skeleton); }
                    catch (InvalidDataException) { break; }
                    if (skeleton != 0) folders.Add(GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)!);
                }
            return folders;
        }

        /// <summary>
        /// The game's left ring models load the right ring's material (every one names
        /// <c>mt_..._rir_a.mtrl</c>; no <c>_ril</c> material exists). A converted model names its
        /// own material, but a material none of them loads retextures the target's own left ring,
        /// so it takes the right ring's name, which that ring shares.
        /// </summary>
        private void RenameLeftRingRetextures()
        {
            if (_tgt.Slot != GearSlot.LFinger) return;
            var right = _tgtEp with { Slot = GearSlot.RFinger.Suffix() };
            var renamed = false;
            foreach (var path in _map.Keys.ToList())
            {
                if (_modelMaterials.Contains(path) || !path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal) ||
                    MaterialPathRegex().Match(path) is not { Success: true } match ||
                    !match.Groups["name"].Value.EndsWith(".mtrl", StringComparison.Ordinal))
                    continue;
                var target = $"{_tgt.Root}/material/v{match.Groups["variant"].Value}/" +
                             GamePath.Normalize(GearPaths.RewriteOwnedReference(match.Groups["name"].Value, _srcEp, right));
                renamed |= target != _map[path];
                _map[path] = target;
            }
            if (renamed)
                Warn("left_ring_shared_material",
                    $"The game's left ring {_tgt.PathEndpoint.Token} loads the right ring's material, so the converted material " +
                    $"is named for the right ring and changes the right ring {_tgt.PathEndpoint.Token} too.");
        }

        private static bool ContainsToken(string fileName, string token)
        {
            var index = fileName.IndexOf(token, StringComparison.Ordinal);
            return index >= 0 && (index + token.Length == fileName.Length || !char.IsLetterOrDigit(fileName[index + token.Length]));
        }

        /// <summary>Effective source EQDP entry: the mod's default container overrides vanilla.</summary>
        private ushort? SourceEqdp(ushort race)
        {
            foreach (var manipulation in _mod.Default.Manipulations?.OfType<JsonObject>() ?? [])
                if (GearManipulations.IsEqdpFor(manipulation, _src, race) &&
                    Json.TryGetInt(manipulation["Manipulation"]?["Entry"], out var entry))
                    return (ushort)entry;
            return Game(_src.Slot.EqdpFile(race)) is { } bytes ? GameMetadata.ReadEqdp(bytes, _src.SetId) : null;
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

        private void Enqueue(string path)
        {
            if (_visited.Add(path)) _queue.Enqueue(path);
        }

        private void Visit(string path)
        {
            var owned = IsOwned(path);
            var provided = _files.ContainsKey(path) || _swaps.ContainsKey(path);
            if (owned && (provided || _generated.ContainsKey(path))) _map[path] = TargetPath(path);
            else if (!owned && provided) _dependencies.Add(path);
            else return; // Vanilla file the target can keep referencing unchanged.

            foreach (var (origin, bytes, containers) in ContentSources(path))
            {
                IReadOnlyList<string> references;
                try
                {
                    references = ResourceReferences.Read(path, bytes);
                }
                catch (Exception ex)
                {
                    Block("unreadable_resource", $"{origin} ({path}) cannot be parsed: {ex.Message}");
                    continue;
                }

                if (path.EndsWith(".mdl", StringComparison.Ordinal))
                    foreach (var material in references)
                        VisitMaterial(path, material, origin, containers);
                else
                    foreach (var reference in references)
                        Enqueue(GamePath.Normalize(reference));
            }
        }

        /// <param name="containers">Every container shipping this file as the model, none for the game's own.</param>
        private void VisitMaterial(string modelPath, string material, string origin, IReadOnlyList<ModContainer> containers)
        {
            if (ResourceReferences.IsSkinMaterial(material)) return;
            if (material.TrimStart('/').Contains('/'))
            {
                _modelMaterials.Add(GamePath.Normalize(material));
                Enqueue(GamePath.Normalize(material));
                return;
            }

            // A short material name is looked up beside the model; a model outside a model folder
            // (a swap to a background part, say) has no item folder to look in.
            var at = modelPath.IndexOf("/model/", StringComparison.Ordinal);
            if (at < 0 || !string.Equals(modelPath[..at], _srcRoot, StringComparison.Ordinal)) return;
            var name = GamePath.Normalize(material);
            var folders = new SortedSet<int> { _sourceEntry.MaterialId };
            folders.UnionWith(_optionMaterialIds);
            if (_materialFolders.TryGetValue(name, out var supplied)) folders.UnionWith(supplied);

            // Options that share the file must agree: one without an IMC entry shows the default folder.
            var ownFolder = containers.Select(OwnMaterialFolder).Distinct().ToList() is [var shared] ? shared : null;
            foreach (var folder in folders)
            {
                var path = $"{_srcRoot}/material/v{folder:D4}/{name}";
                // The default folder must work whatever the options say, unless the model comes with
                // an option that switches away from it; one an option switches to only needs the
                // game's copy when no container of the mod supplies it.
                var needed = folder == _sourceEntry.MaterialId
                    ? ownFolder == null && !ProvidedIn(path, _mod.Default)
                    : _optionMaterialIds.Contains(folder) && !_files.ContainsKey(path) && !_swaps.ContainsKey(path);
                if (needed && !_generated.ContainsKey(path))
                {
                    // A race conversion keeps the item, whose game files stay where the model finds them.
                    if (Game(path) is { } vanilla)
                    {
                        if (_race == null) Generate(path, vanilla);
                    }
                    else if (!_files.ContainsKey(path) && !_swaps.ContainsKey(path))
                        Warn("missing_material",
                            $"{origin} uses '{material}', but {path} exists neither in the mod nor in the game." +
                            " If a separate modpack supplies it (a base mod this one builds on, for example), combine the two with Merge modpacks first.");
                }
                _modelMaterials.Add(path);
                Enqueue(path);
            }
        }

        /// <summary>
        /// The material folder a model <paramref name="container"/> ships is always shown with: an
        /// option that also gives the source variant an IMC entry with a folder other than the
        /// default one, which no other option and no IMC group sets differently. Null otherwise.
        /// </summary>
        private int? OwnMaterialFolder(ModContainer container)
        {
            if (container.Address.IsDefault) return null;
            if (_mod.Groups.Any(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, _sourceVariant))) return null;
            int[] Folders(ModContainer c) => (c.Manipulations?.OfType<JsonObject>() ?? [])
                .Where(m => GearManipulations.IsImcFor(m, _src, _sourceVariant))
                .Select(m => ImcEntry.FromJson(m["Manipulation"]?["Entry"])).OfType<ImcEntry>()
                .Select(e => (int)e.MaterialId).Distinct().ToArray();
            if (Folders(container) is not [var own] || own <= 0 || own == _sourceEntry.MaterialId) return null;
            return _mod.Containers.Where(c => !c.Address.IsDefault).All(c => Folders(c).All(f => f == own)) ? own : null;
        }

        /// <summary>
        /// Every byte source the game could load for a path (all options, swaps, vanilla copies), with the containers that
        /// ship it. A swap loads the game's file at its target, never the mod's own one there.
        /// </summary>
        private IEnumerable<(string Origin, byte[] Bytes, IReadOnlyList<ModContainer> Containers)> ContentSources(string path)
        {
            if (!ResourceReferences.CanContainReferences(path)) yield break;
            if (_files.TryGetValue(path, out var files))
                foreach (var same in files.GroupBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase))
                    if (Local(same.Key) is { } bytes)
                        yield return ($"{same.First().Container.Label}: {same.First().Local}", bytes, [.. same.Select(f => f.Container)]);
            if (_generated.TryGetValue(path, out var generated))
                yield return ($"game file {path}", generated, []);
            if (_swaps.TryGetValue(path, out var swaps))
                foreach (var swap in swaps)
                    if (Game(swap.Target) is { } vanilla)
                        yield return ($"{swap.Container.Label}: swap to game file {GamePath.Normalize(swap.Target)}", vanilla, [swap.Container]);
        }

        private void Generate(string path, byte[] bytes)
        {
            _generated[path] = bytes;
            _plan.Changes.Add(new GearPlanChange("Game dependency", "Default", path, "copied from the game"));
            // A path visited before its vanilla copy existed must be traced again.
            _visited.Remove(path);
            Enqueue(path);
        }

        private bool ProvidedIn(string path, ModContainer container)
            => (_files.TryGetValue(path, out var files) && files.Any(f => f.Container == container)) ||
               (_swaps.TryGetValue(path, out var swaps) && swaps.Any(s => s.Container == container));

        /// <summary>Whether <paramref name="container"/> of the output redirects the normalized game path.</summary>
        private static bool Redirects(ModContainer container, string path)
            => container.FileEntries().Any(e => GamePath.Normalize(e.Key) == path) ||
               container.SwapEntries().Any(e => GamePath.Normalize(e.Key) == path);

        /// <summary>
        /// Whether the output ships a material of the target named for <paramref name="race"/>,
        /// which is what the material half of an EQDP entry makes the game look for.
        /// </summary>
        private bool ShipsRaceMaterial(PenumbraMod result, ushort race)
        {
            var prefix = $"{_tgt.Root}/material/";
            var token = $"c{race:D4}";
            return result.Containers.Any(c => c.FileEntries().Select(e => e.Key).Concat(c.SwapEntries().Select(e => e.Key))
                .Select(GamePath.Normalize)
                .Any(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(".mtrl", StringComparison.Ordinal) &&
                          Path.GetFileName(k).Contains(token, StringComparison.Ordinal)));
        }

        private bool IsOwned(string path)
            => _race != null ? path == RaceSourceModel : path.StartsWith(_srcRoot + "/", StringComparison.Ordinal);

        private string TargetPath(string path)
        {
            if (_race != null) return RaceTargetModel;
            var match = MaterialPathRegex().Match(path);
            if (match.Success && path.StartsWith(_srcRoot + "/material/", StringComparison.Ordinal))
                return $"{_tgt.Root}/material/v{match.Groups["variant"].Value}/" +
                       GamePath.Normalize(GearPaths.RewriteOwnedReference(match.Groups["name"].Value, _srcEp, _tgtEp));
            // The game names an item's effects by its category (ve0001 for gear, va0001 for an
            // accessory), so one that changes category is renamed to what the target loads.
            if (VfxPathRegex().Match(path) is { Success: true } vfx)
            {
                var vfxId = int.Parse(vfx.Groups["id"].Value);
                if (path == GamePath.Normalize(GearSlots.VfxPath(_src, vfxId)))
                    return GamePath.Normalize(GearSlots.VfxPath(_tgt, vfxId));
            }
            return GamePath.Normalize(GearPaths.RewriteGamePath(path, _srcEp, _tgtEp));
        }

        // ── Content rewriting ───────────────────────────────────────────────

        /// <summary>Rewritten bytes per source (absolute local path, game path of a vanilla copy, or <see cref="SwapSource"/>).</summary>
        private Dictionary<string, byte[]> RewriteContents()
        {
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, target) in _map)
            {
                if (!ResourceReferences.CanContainReferences(path)) continue;
                if (_files.TryGetValue(path, out var files))
                    foreach (var file in files)
                        if (!result.ContainsKey(file.FullPath) && Local(file.FullPath) is { } bytes)
                            Rewrite(file.FullPath, $"{file.Container.Label}: {file.Local}", path, bytes);
                if (_generated.TryGetValue(path, out var generated))
                    Rewrite(path, $"game file {path}", path, generated);
                // A race conversion renames nothing a swapped file could name.
                if (_race == null && _swaps.TryGetValue(path, out var swaps))
                    foreach (var swap in swaps.DistinctBy(s => GamePath.Normalize(s.Target)))
                        if (Game(swap.Target) is { } swapped)
                            Rewrite(SwapSource(path, swap), $"game file {GamePath.Normalize(swap.Target)}", path, swapped);
            }

            if (_accessoryTags.Count > 0)
                Warn("accessory_part_tags",
                    $"The converted model has parts tagged {string.Join(", ", _accessoryTags)}. On an accessory the game " +
                    "itself only switches parts tagged _a; the others are switched by Penumbra through its \"Enable Custom " +
                    "Shape and Attribute Support\" setting (under Advanced in its settings, on by default).");
            return result;

            void Rewrite(string id, string origin, string path, byte[] bytes)
            {
                try
                {
                    var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var reference in ResourceReferences.Read(path, bytes))
                    {
                        var replacement = RewriteReference(path, reference);
                        if (!string.Equals(replacement, reference, StringComparison.Ordinal))
                            replacements[reference] = replacement;
                    }
                    var output = replacements.Count > 0 ? ResourceReferences.Rewrite(path, bytes, replacements) : bytes;
                    foreach (var (from, to) in replacements)
                        _plan.Changes.Add(new GearPlanChange("Reference", origin, from, to));
                    if (path.EndsWith(".mdl", StringComparison.Ordinal) && _race != null)
                        output = Reshape(origin, output);
                    else if (path.EndsWith(".mdl", StringComparison.Ordinal))
                    {
                        output = RetagParts(origin, output);
                        if (_tgt.IsAccessory) output = ForAccessory(origin, path, output);
                    }
                    if (!ReferenceEquals(output, bytes)) result[id] = output;
                }
                catch (Exception ex)
                {
                    Block("rewrite_failed", $"{origin} cannot be rewritten: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// The game shows or hides a model's parts by tags named for the slot it is worn in
        /// (<c>atr_tv_a</c> on a top, <c>atr_nv_a</c> on a necklace), from the same bit of that slot's
        /// IMC attribute mask. A model that changes slots keeps its toggles only when its tags change
        /// family with it, as Penumbra's item swap does; the suffix stays, so the IMC entries and
        /// groups carried over bit for bit still line up.
        /// </summary>
        private byte[] RetagParts(string origin, byte[] data)
        {
            var strings = ResourceReferences.ReadMdlStrings(data);
            var renames = PartTags.Renames(strings, _src.Slot, _tgt.Slot);
            if (renames.Count == 0) return data;

            // Both names are equally long, so the string table is edited in place, in a model of any
            // version. Only a model that already has the new name too needs rebuilding, to merge them.
            var clashes = renames.Where(r => strings.Contains(r.Value)).Select(r => r.Key).ToList();
            IReadOnlyList<string> merged = [];
            byte[] output;
            if (clashes.Count == 0) output = ResourceReferences.RewriteMdlStrings(data, renames);
            else
            {
                try
                {
                    var model = MdlFile.Read(data);
                    merged = model.RenameAttributes(renames);
                    output = model.WriteRebuilt();
                }
                catch (Exception ex) when (ex is UnsupportedMdlVersionException or InvalidDataException)
                {
                    var reason = ex is UnsupportedMdlVersionException { Version: MdlFile.Version5 }
                        ? "as an MDL version 5 model it cannot be edited here"
                        : $"it cannot be rebuilt ({ex.Message})";
                    Warn("part_tags_not_merged",
                        $"{origin} has parts tagged {string.Join(", ", clashes)} as well as parts tagged " +
                        $"{string.Join(", ", clashes.Select(c => renames[c]))}. Those would have to be merged, but {reason}, " +
                        $"so the parts tagged {string.Join(", ", clashes)} keep their old tags and the {_tgt.Slot.Label()} cannot " +
                        "switch them. Re-export the model with a current tool, then convert it again.");
                    foreach (var clash in clashes) renames.Remove(clash);
                    if (renames.Count == 0) return data;
                    output = ResourceReferences.RewriteMdlStrings(data, renames);
                }
            }

            foreach (var (from, to) in renames)
                _plan.Changes.Add(new GearPlanChange("Part tag", origin, from,
                    merged.Contains(to) ? $"{to} (merged with the {to} the model already had)" : to));
            if (_tgt.IsAccessory && !_src.IsAccessory)
                _accessoryTags.UnionWith(renames.Values.Where(t => !t.EndsWith("_a", StringComparison.Ordinal)));
            return output;
        }

        /// <summary>
        /// An accessory slot looks every material up in the item's own folder; only equipment
        /// slots send body materials (skin, bibo, pubes, piercings) to the character's body. So
        /// such a material in a model moved to an accessory is never found. Unused ones are
        /// dropped here; mesh groups with geometry still using one are switched off by the
        /// session, which leaves the parts in place so the Parts window lines up with the
        /// source model. Groups without vertices are left alone: working accessory mods carry
        /// them (a ring with empty bibo groups still shows).
        /// </summary>
        private byte[] ForAccessory(string origin, string path, byte[] data)
        {
            MdlFile model;
            try { model = MdlFile.Read(data); }
            catch (InvalidDataException) { return data; }
            catch (UnsupportedMdlVersionException)
            {
                // An old model cannot be taken apart, but what it lists can still be read.
                var listed = ResourceReferences.Read(path, data).Where(ResourceReferences.IsSkinMaterial).Distinct().ToList();
                if (listed.Count > 0)
                    Warn("accessory_skin_material",
                        $"{origin} has parts with body materials ({string.Join(", ", listed)}), which an accessory cannot " +
                        "load, so the game would not show the model. As an MDL version 5 model it cannot be edited here: " +
                        "re-export it with a current tool, then leave those parts out with the plan row's Parts button.");
                return data;
            }

            // Parts without vertices draw nothing, whatever their material (see GearOutputModel.IsForcedOff).
            var skin = model.Meshes.Where(m => m.VertexCount > 0)
                .Select(m => m.MaterialIndex < model.Materials.Length ? model.Materials[m.MaterialIndex] : null)
                .OfType<string>().Where(ResourceReferences.IsSkinMaterial).Distinct().ToList();
            if (skin.Count > 0)
                Warn("accessory_skin_left_out",
                    $"{origin} has parts with body materials ({string.Join(", ", skin)}): skin, bibo, pubes or piercings. " +
                    "An accessory looks for its materials in its own folder and cannot load these, so those mesh groups " +
                    "are left out.");

            var unused = model.RemoveUnusedMaterials();
            if (unused.Count == 0) return data;
            try
            {
                var rebuilt = model.WriteRebuilt();
                _plan.Changes.Add(new GearPlanChange("Model", origin, string.Join(", ", unused), "unused material dropped"));
                return rebuilt;
            }
            catch (InvalidDataException ex)
            {
                Warn("unused_material_kept",
                    $"{origin} lists materials no part uses ({string.Join(", ", unused)}), which may keep it from showing, " +
                    $"but it cannot be rebuilt without them: {ex.Message}");
                return data;
            }
        }

        private string RewriteReference(string filePath, string reference)
        {
            var isShortMaterial = filePath.EndsWith(".mdl", StringComparison.Ordinal) &&
                                  !reference.TrimStart('/').Contains('/');
            // The game loads an equipment model's material under the name the model gives it, and a
            // race conversion keeps the item and its materials, so the names stay as they are.
            if (isShortMaterial)
                return _race != null || ResourceReferences.IsSkinMaterial(reference)
                    ? reference
                    : GearPaths.RewriteOwnedReference(reference, _srcEp, _tgtEp);
            return _map.TryGetValue(GamePath.Normalize(reference), out var mapped) ? mapped : reference;
        }

        /// <summary>What <see cref="RewriteContents"/> files a swapped game file under.</summary>
        private static string SwapSource(string path, SwapProvider swap) => $"{path}>{GamePath.Normalize(swap.Target)}";

        /// <summary>Converted copies of swapped game files, by <see cref="SwapSource"/>.</summary>
        private readonly Dictionary<string, string> _swapCopies = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The game's file a swap loads names things under their old names. Where the conversion
        /// renames one of them, the target gets a converted copy of that file in place of the swap;
        /// null when the swap still does.
        /// </summary>
        private string? SwapCopy(string path, SwapProvider swap, string target, Dictionary<string, byte[]> rewritten)
        {
            var source = SwapSource(path, swap);
            if (!rewritten.TryGetValue(source, out var content)) return null;
            // A file of the same option wins over its swap, which then never loads.
            if (_files.TryGetValue(path, out var files) && files.Any(f => f.Container == swap.Container)) return null;
            if (_swapCopies.TryGetValue(source, out var known)) return known;
            if (SharesAcrossRun(path) && _context.CopyOf(source, content) is { } shared)
            {
                _reusedCopies.Add(shared);
                return _swapCopies[source] = shared;
            }

            var destination = _context.Locals.Reserve(target, null);
            _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination, content,
                $"game file {GamePath.Normalize(swap.Target)}, references retargeted"));
            _context.NoteCopy(source, content, destination);
            return _swapCopies[source] = destination;
        }

        /// <summary>
        /// Adds a redirect or swap for <paramref name="target"/> to a container's list and returns the key it has there. The
        /// same one there already (from another slot of the set converted earlier in the run, say) is no conflict; a
        /// different one blocks, whether the mod's own or another source path's that comes to the same target.
        /// </summary>
        private string? Place(JsonObject entries, string target, string value, Func<string, string> normalize, string label)
        {
            if (GamePath.FindKey(entries, target) is { } existing)
            {
                if (normalize(Json.GetString(entries[existing]) ?? string.Empty) != normalize(value))
                {
                    var normalized = GamePath.Normalize(target);
                    Block("target_conflict", _map.Values.Count(t => t == normalized) > 1
                        ? $"{label}: two different files map to {target}."
                        : $"{label} already redirects {target}.");
                    return null;
                }
                target = existing;
            }
            entries[target] = value;
            return target;
        }

        // ── Output: in place ────────────────────────────────────────────────

        private const string KeptNote = " (the source path stays as well: another file of the mod or the game loads it)";

        private void BuildInPlace(Dictionary<string, byte[]> rewritten)
        {
            var result = _plan.Result;
            // Additive mode moves nothing, so the (expensive) question of what may move is moot.
            var exclusive = KeepsSource ? [] : ExclusiveSourcePaths(_map.Keys, new HashSet<string> { _src.Slot.Suffix() });
            var locals = _context.Locals;

            // Which (container, key) pairs reference each local file, and whether each pair moves.
            var usage = new Dictionary<string, List<bool>>(StringComparer.OrdinalIgnoreCase);
            foreach (var container in _mod.Containers)
            foreach (var (key, local) in container.FileEntries())
            {
                var path = GamePath.Normalize(key);
                var moves = !KeepsSource && _map.TryGetValue(path, out var target) && target != path && exclusive.Contains(path);
                if (!usage.TryGetValue(GamePath.NormalizeLocal(local), out var list))
                    usage[GamePath.NormalizeLocal(local)] = list = [];
                list.Add(moves);
            }

            var localTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var original in _mod.Containers)
            {
                var container = result.GetContainer(original.Address);
                // Paths that stay go first, so that one coming to the same target finds them settled,
                // and what moves away makes room before anything is added.
                var files = original.FileEntries()
                    .Select(e => (e.Key, e.Local, Path: GamePath.Normalize(e.Key)))
                    .Where(e => _map.ContainsKey(e.Path))
                    .Select(e => (e.Key, e.Local, e.Path, Provider: Provider(e.Path, original, e.Key)))
                    .Where(e => e.Provider != null).OrderBy(e => _map[e.Path] != e.Path).ToList();
                var swaps = original.SwapEntries()
                    .Select(e => (e.Key, e.Target, Path: GamePath.Normalize(e.Key)))
                    .Where(e => _map.ContainsKey(e.Path)).ToList();
                bool Moves(string path) => !KeepsSource && _map[path] != path && exclusive.Contains(path);
                foreach (var file in files.Where(f => Moves(f.Path))) container.Files?.Remove(file.Key);
                foreach (var swap in swaps.Where(s => Moves(s.Path))) container.FileSwaps?.Remove(swap.Key);

                foreach (var (key, local, path, found) in files)
                {
                    var target = _map[path];
                    var provider = found!;
                    if (target == path)
                    {
                        // Same root (cross-slot within one set): the key stays, only references change.
                        // There is no second key to add here, and rewriting the file would retarget
                        // the original's own references, so additive mode leaves it alone and says so.
                        if (KeepsSource)
                        {
                            if (rewritten.ContainsKey(provider.FullPath))
                                Warn("additive_shared_path",
                                    $"{path} is loaded under the same game path by both items, so it keeps the " +
                                    "original's references and the converted item reuses them.");
                            continue;
                        }

                        if (rewritten.TryGetValue(provider.FullPath, out var updated) && localTargets.TryAdd(provider.FullPath, local))
                            _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null,
                                Path.GetRelativePath(_root, provider.FullPath), updated, "references retargeted"));
                        continue;
                    }

                    var newLocal = InPlaceLocal(provider, usage, rewritten, locals, localTargets);
                    if (Place(container.GetOrCreateFiles(), target, GamePath.ToLocal(newLocal), GamePath.NormalizeLocal, original.Label)
                        is not { } placed) continue;
                    _plan.Changes.Add(new GearPlanChange("Game path", original.Label, key,
                        Moves(path) ? placed
                        : KeepsSource ? $"{placed} (added; the original stays)"
                        : placed + KeptNote));
                }

                foreach (var (key, value, path) in swaps)
                {
                    var target = _map[path];
                    // The original goes on using a key both items have.
                    if (target == path && KeepsSource) continue;
                    var copy = SwapCopy(path, new SwapProvider(original, key, value), target, rewritten);
                    if (target == path)
                    {
                        if (copy == null) continue;
                        container.FileSwaps?.Remove(key);
                    }
                    var placed = copy != null
                        ? Place(container.GetOrCreateFiles(), target, copy, GamePath.NormalizeLocal, original.Label)
                        : Place(container.GetOrCreateFileSwaps(), target, value, GamePath.Normalize, original.Label);
                    if (placed != null) _plan.Changes.Add(new GearPlanChange("File swap", original.Label, key, placed));
                }
            }

            AddGeneratedFiles(result.Default, rewritten, locals);
            if (_race != null) RaceManipulations(result, keepUnrelated: true);
            else RetargetManipulations(result, keepUnrelated: true, keepSource: KeepsSource);
            InjectDefaults(result);
            RetargetImcGroups(result);
            var moved = MoveIntoConvertedOption(result);
            if (!KeepsSource && _race == null)
            {
                _context.MovedGear.Add(new MovedGear(_srcRoot, _src.Slot.Suffix(), _map, _plan));
                _context.AddFinalizerOnce("gear-shared|" + _srcRoot, DropSharedSources);
            }

            // Game files the target needs but the mod does not ship land in the default container,
            // so they apply even when the option holding the converted item is switched off.
            if (KeepsSource && !moved && _generated.Count > 0)
                Warn("additive_default_dependency",
                    $"{_generated.Count} file(s) the game provides were added to the mod's default files so the " +
                    "converted item is complete. They apply whenever the mod is enabled, not only when the " +
                    "option holding the converted item is on.");
        }

        /// <summary>
        /// Slots of one set converted in one run each leave behind what the other still loaded in the
        /// original. Once all have planned, what only they loaded goes, with the files nothing uses then.
        /// </summary>
        private void DropSharedSources(PenumbraMod result)
        {
            var moved = _context.MovedGear.Where(g => g.Root == _srcRoot &&
                g.Map.Values.Any(target => result.Containers.Any(c => Redirects(c, target)))).ToList();
            if (moved.Count < 2) return;
            var unused = ExclusiveSourcePaths(moved.SelectMany(g => g.Map.Keys).ToHashSet(StringComparer.Ordinal),
                moved.Select(g => g.Slot).ToHashSet(StringComparer.Ordinal));
            unused.ExceptWith(_context.MovedGear.SelectMany(g => g.Map.Values));

            var locals = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var container in result.Containers)
            {
                foreach (var (key, local) in container.FileEntries().ToList())
                    if (GamePath.Normalize(key) is var path && unused.Contains(path) &&
                        _files.TryGetValue(path, out var files) && files.Any(f => f.Local == local))
                    {
                        container.Files!.Remove(key);
                        locals[GamePath.NormalizeLocal(local)] = GamePath.ToLocal(local);
                    }
                foreach (var (key, _) in container.SwapEntries().ToList())
                    if (unused.Contains(GamePath.Normalize(key))) container.FileSwaps!.Remove(key);
            }

            foreach (var (_, local) in result.Containers.SelectMany(c => c.FileEntries())) locals.Remove(GamePath.NormalizeLocal(local));
            foreach (var local in locals.Values)
                moved[^1].Plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Delete, local, local, null, "no longer used"));
            foreach (var changes in moved.Select(g => g.Plan.Changes))
                for (var i = 0; i < changes.Count; i++)
                    if (changes[i].To.EndsWith(KeptNote, StringComparison.Ordinal) && unused.Contains(GamePath.Normalize(changes[i].From)))
                        changes[i] = changes[i] with { To = changes[i].To[..^KeptNote.Length] };
        }

        /// <summary>
        /// Moves the files this conversion wrote, and the metadata it added, out of the options they
        /// were added beside and into the converted item's own option, when it is to have one.
        /// </summary>
        private bool MoveIntoConvertedOption(PenumbraMod result)
        {
            if (_before == null || _request.ConvertedOption is not { } request) return false;
            // Adding to the mod writes only new files: converted copies and files taken from the game.
            // A copy an earlier conversion of the run made is as new to this one as its own.
            var written = _plan.Files.Where(f => f.Operation is LocalFileOperation.Write or LocalFileOperation.Copy)
                .Select(f => GamePath.NormalizeLocal(f.Destination))
                .Concat(_reusedCopies.Select(GamePath.NormalizeLocal))
                .ToHashSet(StringComparer.Ordinal);
            var outcome = Core.ConvertedOption.Move(_before, result, written, request.Name, request.Description, _dependencies);
            if (outcome.Refusal is { } reason)
                Warn("converted_option_refused", $"The converted item gets no option of its own: {reason} Everything is added beside the original's.");
            if (outcome.Kept is { } kept) Warn("converted_option_kept", kept);
            if (!outcome.Moved) return false;

            foreach (var (from, path) in outcome.MovedFiles)
                if (_plan.ModelSources.Remove((from, path), out var model))
                    _plan.ModelSources.TryAdd((outcome.Option, path), model);
            _plan.ConvertedPlacement = outcome.Placement;
            _plan.Changes.Add(new GearPlanChange("Group", outcome.Label!,
                $"{Plural(outcome.MovedFiles.Select(f => f.GamePath).Distinct().Count(), "new file")}" +
                (outcome.Manipulations > 0 ? $", {Plural(outcome.Manipulations, "metadata entry", "metadata entries")}" : string.Empty),
                "in the converted item's own option, switched on" +
                (outcome.Placement?.TurnedMulti == true ? "; the group becomes multi-select" : string.Empty)));
            return true;

            static string Plural(int count, string one, string? many = null)
                => count == 1 ? $"1 {one}" : $"{count} {many ?? one + "s"}";
        }

        private string InPlaceLocal(FileProvider provider, Dictionary<string, List<bool>> usage,
            Dictionary<string, byte[]> rewritten, LocalAllocator locals, Dictionary<string, string> assigned)
        {
            if (assigned.TryGetValue(provider.FullPath, out var known)) return known;
            var relative = Path.GetRelativePath(_root, provider.FullPath);
            var allMove = !KeepsSource &&
                          usage.TryGetValue(GamePath.NormalizeLocal(provider.Local), out var uses) && uses.All(u => u);
            var content = rewritten.GetValueOrDefault(provider.FullPath);
            var renamed = RewriteLocal(relative);
            string destination;

            if (allMove)
            {
                // Nothing else uses the file: move it to a target-named path and edit it there.
                destination = string.Equals(renamed, relative, StringComparison.OrdinalIgnoreCase)
                    ? relative
                    : locals.Reserve(renamed, relative);
                if (!string.Equals(destination, relative, StringComparison.OrdinalIgnoreCase))
                {
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Move, relative, destination, null,
                        "renamed with its converted game path"));
                    locals.Release(relative);
                }
                if (content != null)
                    _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination, content,
                        "references retargeted"));
            }
            else if (content != null && SharesAcrossRun(provider.FullPath) && _context.CopyOf(provider.FullPath, content) is { } shared)
            {
                // An earlier conversion of the run made this very copy (a material two slots share).
                destination = shared;
                _reusedCopies.Add(shared);
            }
            else if (content != null)
            {
                // Still used unchanged elsewhere: the converted copy gets its own file.
                destination = locals.Reserve(string.Equals(renamed, relative, StringComparison.OrdinalIgnoreCase)
                    ? AppendSuffix(relative, CopySuffix) : renamed, null);
                _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination, content,
                    "converted copy of a shared file"));
                _context.NoteCopy(provider.FullPath, content, destination);
            }
            else destination = relative;

            _plan.InputFiles.Add(provider.FullPath);
            assigned[provider.FullPath] = destination;
            return destination;
        }

        /// <summary>
        /// Source paths an in-place conversion may move away. Anything a file outside the
        /// conversion loads (one of the mod's, or the game's for the set's other slots) stays in
        /// place so the rest of the mod and the set keep working. File names decide nothing.
        /// </summary>
        /// <param name="mapped">The source paths the conversion maps, or those of every conversion of the set in a run.</param>
        /// <param name="slots">The slots, by suffix, those conversions move.</param>
        private HashSet<string> ExclusiveSourcePaths(IReadOnlyCollection<string> mapped, IReadOnlySet<string> slots)
        {
            var external = SharedRaceSkeletonFiles();
            foreach (var path in _files.Keys.Union(_swaps.Keys))
            {
                if (mapped.Contains(path) || !ResourceReferences.CanContainReferences(path)) continue;
                foreach (var (_, bytes, _) in ContentSources(path))
                {
                    IReadOnlyList<string> references;
                    try { references = ResourceReferences.Read(path, bytes); }
                    catch (Exception) { continue; }
                    foreach (var reference in references)
                    {
                        if (path.EndsWith(".mdl", StringComparison.Ordinal) && !reference.TrimStart('/').Contains('/'))
                        {
                            var root = path[..Math.Max(0, path.IndexOf("/model/", StringComparison.Ordinal))];
                            if (root == _srcRoot)
                                foreach (var candidate in mapped.Where(k =>
                                             k.EndsWith("/" + GamePath.Normalize(reference), StringComparison.Ordinal)))
                                    external.Add(candidate);
                        }
                        else external.Add(GamePath.Normalize(reference));
                    }
                }
            }

            foreach (var path in OtherSlotLoads(slots)) external.Add(path);

            // A file that stays keeps its old references, so what it loads stays too.
            var pending = new Queue<string>(external);
            while (pending.Count > 0)
            {
                var path = pending.Dequeue();
                if (!IsOwned(path)) continue;
                var loads = new List<string>();
                if (ResourceReferences.CanContainReferences(path) && !path.EndsWith(".mdl", StringComparison.Ordinal))
                    foreach (var bytes in Loaded(path))
                        try { loads.AddRange(ResourceReferences.Read(path, bytes)); }
                        catch (Exception) { /* Unreadable: it loads nothing we can know of. */ }
                foreach (var load in loads)
                    if (external.Add(GamePath.Normalize(load))) pending.Enqueue(GamePath.Normalize(load));
            }

            return mapped.Where(p => !external.Contains(p)).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>What the mod loads at a path, or the game's file where it has nothing there.</summary>
        private IEnumerable<byte[]> Loaded(string path)
            => _files.ContainsKey(path) || _swaps.ContainsKey(path)
                ? ContentSources(path).Select(s => s.Bytes)
                : Game(path) is { } vanilla ? [vanilla] : [];

        /// <summary>
        /// A race conversion takes the source race's extra skeleton along. Another item's EST entry,
        /// the mod's or the game's, may name the same skeleton for that race: then its files stay too.
        /// </summary>
        private HashSet<string> SharedRaceSkeletonFiles()
        {
            var files = new HashSet<string>(StringComparer.Ordinal);
            if (_race is not { } race || _src.Slot.EstFile() is not { } estFile) return files;
            var skeletons = new HashSet<int>();
            foreach (var manipulation in _mod.Containers.SelectMany(c => c.Manipulations?.OfType<JsonObject>() ?? []))
                if (Json.StringEquals(manipulation["Type"], "Est") && manipulation["Manipulation"] is JsonObject m &&
                    Json.StringEquals(m["Slot"], _src.Slot.EstType()!) && !GearManipulations.IsEstFor(manipulation, _src) &&
                    GenderRaces.TryParse(Json.GetString(m["Race"]), Json.GetString(m["Gender"]), out var own) && own == race.Source &&
                    Json.TryGetInt(m["Entry"], out var skeleton))
                    skeletons.Add(skeleton);
            if (Game(estFile) is { } est) AddOthers(est);
            foreach (var folder in skeletons.Select(s => GearSlots.ExtraSkeletonFolder(_src.Slot, race.Source, s)!))
                files.UnionWith(_map.Keys.Where(p => p.StartsWith(folder, StringComparison.Ordinal)));
            return files;

            // The table holds its count, then the set and race of each entry, then their skeletons.
            void AddOthers(byte[] table)
            {
                try { ExtraSkeletonTable.Skeletons(table, race.Source); }
                catch (InvalidDataException) { return; } // PlanRaceSkeletons reports it.
                var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(table);
                for (var i = 0; i < count; i++)
                    if (BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(4 + i * 4 + 2)) == race.Source &&
                        BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(4 + i * 4)) != _src.SetId)
                        skeletons.Add(BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(4 + count * 4 + i * 2)));
            }
        }

        /// <summary>
        /// What the set's other slots load from its folder: the materials their models (the mod's
        /// or the game's) name in the material folders their IMC entries use, and their effects.
        /// The game files of the converted <paramref name="slots"/> are left out: moving their files
        /// is the point, and the source item falls back to the game's look.
        /// </summary>
        private HashSet<string> OtherSlotLoads(IReadOnlySet<string> slots)
        {
            var loads = new HashSet<string>(StringComparer.Ordinal);
            // Head gear and facewear share their model paths, so they count as one slot.
            var others = Enum.GetValues<GearSlot>()
                .Where(s => s.IsAccessory() == _src.IsAccessory && !slots.Contains(s.Suffix()))
                .DistinctBy(s => s.Suffix())
                .Select(s => new GearItem(s, _src.SetId, 0));
            foreach (var item in others)
            {
                var entries = ReadImc(item).Values.ToList();
                foreach (var container in _mod.Containers)
                foreach (var manipulation in container.Manipulations?.OfType<JsonObject>() ?? [])
                    if (GearManipulations.IsImcFor(manipulation, item, null) &&
                        ImcEntry.FromJson(manipulation["Manipulation"]?["Entry"]) is { } entry)
                        entries.Add(entry);
                var folders = entries.Select(e => (int)e.MaterialId).Where(id => id > 0).Distinct().ToList();
                foreach (var vfxId in entries.Select(e => (int)e.VfxId).Where(id => id != 0).Distinct())
                    loads.Add(GamePath.Normalize(GearSlots.VfxPath(item, vfxId)));

                foreach (var race in GenderRaces.Playable)
                {
                    var model = GamePath.Normalize(GearSlots.ModelPath(item, race));
                    foreach (var bytes in Loaded(model))
                    {
                        IReadOnlyList<string> materials;
                        try { materials = ResourceReferences.Read(model, bytes); }
                        catch (Exception) { continue; }
                        foreach (var material in materials.Where(m => !ResourceReferences.IsSkinMaterial(m)))
                        {
                            if (material.TrimStart('/').Contains('/'))
                                loads.Add(GamePath.Normalize(material));
                            else
                                foreach (var folder in folders)
                                    loads.Add($"{_srcRoot}/material/v{folder:D4}/{GamePath.Normalize(material)}");
                        }
                    }
                }
            }
            return loads;
        }

        // ── Output: new mod ─────────────────────────────────────────────────

        private void BuildNewMod(Dictionary<string, byte[]> rewritten)
        {
            var result = _plan.Result;
            var locals = _context.Locals;
            var assigned = new Dictionary<(string, bool), string>();

            foreach (var original in _mod.Containers)
            {
                var container = result.GetContainer(original.Address);
                foreach (var (key, _) in original.FileEntries())
                {
                    var path = GamePath.Normalize(key);
                    var owned = _map.TryGetValue(path, out var target);
                    var converted = owned && target != path;
                    if (!owned && !_dependencies.Contains(path)) continue;
                    if (Provider(path, original, key) is not { } provider) continue;

                    var newKey = converted ? target! : path;
                    var newLocal = NewModLocal(provider, rename: converted, useRewritten: owned);
                    if (Place(container.GetOrCreateFiles(), newKey, GamePath.ToLocal(newLocal), GamePath.NormalizeLocal, original.Label)
                        is { } placed && converted)
                        _plan.Changes.Add(new GearPlanChange("Game path", original.Label, key, placed));
                }

                foreach (var (key, value) in original.SwapEntries())
                {
                    var path = GamePath.Normalize(key);
                    var owned = _map.TryGetValue(path, out var target);
                    if (!owned && !_dependencies.Contains(path)) continue;
                    var newKey = owned ? target! : path;
                    var placed = owned && SwapCopy(path, new SwapProvider(original, key, value), newKey, rewritten) is { } copy
                        ? Place(container.GetOrCreateFiles(), newKey, copy, GamePath.NormalizeLocal, original.Label)
                        : Place(container.GetOrCreateFileSwaps(), newKey, value, GamePath.Normalize, original.Label);
                    if (placed != null && newKey != path) _plan.Changes.Add(new GearPlanChange("File swap", original.Label, key, placed));
                }
            }

            AddGeneratedFiles(result.Default, rewritten, locals);
            if (_race != null) RaceManipulations(result, keepUnrelated: false);
            else RetargetManipulations(result, keepUnrelated: false);
            InjectDefaults(result);
            // IMC groups about other items are dropped once the whole run has planned.
            RetargetImcGroups(result);
            _context.AddFinalizerOnce("new-mod", mod =>
            {
                PruneGroups(mod);
                mod.Meta.Remove("DefaultPreferredItems");
                mod.Meta["Identifier"] = Guid.NewGuid().ToString();
            });
            return;

            string NewModLocal(FileProvider provider, bool rename, bool useRewritten)
            {
                var content = useRewritten ? rewritten.GetValueOrDefault(provider.FullPath) : null;
                var slot = (provider.FullPath, content != null);
                if (assigned.TryGetValue(slot, out var known)) return known;
                _plan.InputFiles.Add(provider.FullPath);
                // One copy per file and content for the whole run: slots of one set going to one
                // target set map a file they share to the same game path.
                if ((!rename && content == null || SharesAcrossRun(provider.FullPath)) &&
                    _context.CopyOf(provider.FullPath, content) is { } shared)
                    return assigned[slot] = shared;

                var relative = Path.GetRelativePath(_root, provider.FullPath);
                var destination = locals.Reserve(rename || content != null ? RewriteLocal(relative) : relative, null);
                _plan.Files.Add(content != null
                    ? new PlannedFileOperation(LocalFileOperation.Write, relative, destination, content, "references retargeted")
                    : new PlannedFileOperation(LocalFileOperation.Copy, relative, destination, null,
                        rename ? "converted resource" : "shared dependency"));
                _context.NoteCopy(provider.FullPath, content, destination);
                assigned[slot] = destination;
                return destination;
            }
        }

        private void AddGeneratedFiles(ModContainer defaults, Dictionary<string, byte[]> rewritten, LocalAllocator locals)
        {
            foreach (var (source, bytes) in _generated)
            {
                var target = _map[source];
                var files = defaults.GetOrCreateFiles();
                if (GamePath.FindKey(files, target) != null)
                {
                    if (!EditsSourceMod) continue;
                    Block("target_conflict", $"The default option already redirects {target}.");
                    continue;
                }

                var destination = locals.Reserve(GamePath.ToLocal(target), null);
                _plan.Files.Add(new PlannedFileOperation(LocalFileOperation.Write, null, destination,
                    rewritten.GetValueOrDefault(source, bytes), $"game file {source}"));
                files[target] = destination;
            }
        }

        private string RewriteLocal(string relative)
        {
            var slashed = relative.Replace('\\', '/');
            var rewritten = _race is { } race
                ? RaceSkeletonPath(GearRaceConversion.RenameModel(slashed, _src, race), race.Source, race.Target)
                : GearPaths.RewriteGamePath(slashed, _srcEp, _tgtEp);
            return GamePath.ToLocal(rewritten);
        }

        /// <summary>Copies of shared files this conversion takes from an earlier conversion of the run.</summary>
        private readonly HashSet<string> _reusedCopies = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Whether a converted copy may serve several conversions of a run. A model's may not: the
        /// Parts window edits each conversion's own model.
        /// </summary>
        private static bool SharesAcrossRun(string fullPath) => !fullPath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase);

        /// <summary>What a converted copy kept beside its original is told apart by.</summary>
        private string CopySuffix => _race is { } race ? $"_c{race.Target:D4}" : "_" + _tgtEp.Token;

        private static string AppendSuffix(string relative, string suffix)
            => Path.Combine(Path.GetDirectoryName(relative) ?? string.Empty,
                Path.GetFileNameWithoutExtension(relative) + suffix + Path.GetExtension(relative));

        /// <summary>The provider of one Files entry, or null when its local file is missing (Penumbra ignores those too).</summary>
        private FileProvider? Provider(string path, ModContainer container, string key)
        {
            var provider = _files.TryGetValue(path, out var list)
                ? list.FirstOrDefault(f => f.Container == container && f.Key == key)
                : null;
            if (provider == null || File.Exists(provider.FullPath)) return provider;
            Warn("missing_local_file",
                $"{container.Label}: {provider.Local} (for {key}) does not exist and is skipped.");
            return null;
        }

        // ── Metadata ────────────────────────────────────────────────────────

        /// <param name="keepSource">
        /// Also keep the source item's own entry next to the converted one. Their identities
        /// differ (a different set or slot), so the dedup below leaves both standing.
        /// </param>
        private void RetargetManipulations(PenumbraMod result, bool keepUnrelated, bool keepSource = false)
        {
            foreach (var original in _mod.Containers)
            {
                // In a run of several conversions the result already holds what the earlier ones
                // made of the metadata, which must survive this one. In place, that list is this
                // conversion's input (for a single conversion it is the source's own). A new mod
                // retargets the source's entries and adds them to whatever the result holds.
                var container = result.GetContainer(original.Address);
                if ((keepUnrelated ? container.Manipulations : original.Manipulations) is not { } manipulations) continue;
                var output = new JsonArray();
                if (!keepUnrelated && container.Manipulations is { } earlier)
                    foreach (var node in earlier)
                        output.Add(node?.DeepClone());
                var retargeted = new List<JsonObject>();
                foreach (var node in manipulations)
                {
                    if (node is not JsonObject manipulation) continue;
                    var outcome = GearManipulations.Retarget(manipulation, _src, _tgt, _sourceVariant, TargetVariants);
                    switch (outcome.Kind)
                    {
                        case RetargetKind.Unrelated:
                            if (keepUnrelated) output.Add(manipulation.DeepClone());
                            break;
                        case RetargetKind.OtherVariant:
                            if (keepUnrelated) output.Add(manipulation.DeepClone());
                            else _plan.Changes.Add(new GearPlanChange("Metadata", original.Label,
                                GearManipulations.Describe(manipulation), "dropped (other source variant)"));
                            break;
                        case RetargetKind.NotTransferable:
                            // A lost extra skeleton can stop physics; the other entries mean nothing in the new slot.
                            Warn(Json.StringEquals(manipulation["Type"], "Est") ? "est_not_transferable" : "metadata_not_transferable",
                                $"{original.Label}: {outcome.Reason}");
                            if (keepUnrelated) output.Add(manipulation.DeepClone());
                            break;
                        case RetargetKind.Retargeted:
                            if (keepSource) output.Add(manipulation.DeepClone());
                            retargeted.AddRange(outcome.Results);
                            foreach (var item in outcome.Results)
                                _plan.Changes.Add(new GearPlanChange("Metadata", original.Label,
                                    GearManipulations.Describe(manipulation), GearManipulations.Describe(item)));
                            break;
                    }
                }

                // A converted source entry wins over an existing entry for the same target identity.
                var identities = retargeted.Select(GearManipulations.Identity).ToHashSet(StringComparer.Ordinal);
                var merged = new JsonArray();
                foreach (var node in output)
                    if (node is JsonObject existing && identities.Contains(GearManipulations.Identity(existing)))
                        Warn("metadata_replaced", $"{original.Label}: {GearManipulations.Describe(existing)} is replaced by the converted item's entry.");
                    else merged.Add(node?.DeepClone());
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in retargeted)
                    if (seen.Add(GearManipulations.Identity(item))) merged.Add(item);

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
            var existing = (defaults.Manipulations?.OfType<JsonObject>() ?? [])
                .Select(GearManipulations.Identity).ToHashSet(StringComparer.Ordinal);
            var added = new List<JsonObject>();

            void Add(JsonObject manipulation, string note)
            {
                if (!existing.Add(GearManipulations.Identity(manipulation))) return;
                added.Add(manipulation);
                _plan.Changes.Add(new GearPlanChange("Metadata", "Default", note, GearManipulations.Describe(manipulation)));
            }

            // EQDP: which races have their own model and material for the slot. Races the output
            // ships a model for are marked as having one, or the game never asks for the file and
            // loads the model of the race it falls back to instead (an item with no female model
            // shows the male one). A race the source had no model for saw the mod that way, through
            // its fallback; where the target has a model of its own for it, that is switched off so
            // the race keeps falling back to the converted one. Every other race keeps the target's.
            foreach (var race in GenderRaces.Playable)
            {
                var model = GamePath.Normalize(GearSlots.ModelPath(_tgt, race));
                var holders = result.Containers.Where(c => Redirects(c, model)).ToList();
                ushort bits;
                string note;
                if (holders.Count > 0)
                {
                    // The source's own entry says whether its materials are per race; without a
                    // model bit it says nothing, so the shipped files decide.
                    bits = SourceEqdp(race) is { } source &&
                           GameMetadata.EqdpHasModel(GameMetadata.RepositionEqdp(source, _src.Slot, _tgt.Slot), _tgt.Slot)
                        ? GameMetadata.EqdpBits(GameMetadata.RepositionEqdp(source, _src.Slot, _tgt.Slot), _tgt.Slot)
                        : (ushort)(2 | (ShipsRaceMaterial(result, race) ? 1 : 0));
                    note = $"{RaceNames.Name(race)} model shipped by the mod";
                }
                else if (SourceModelRace(race) is { } shown && shown != race &&
                         result.Containers.Where(c => Redirects(c, GamePath.Normalize(GearSlots.ModelPath(_tgt, shown)))).ToList()
                             is { Count: > 0 } fallbackHolders)
                {
                    // A material of the race's own is only looked for when the output ships one.
                    holders = fallbackHolders;
                    bits = (ushort)(SourceEqdp(race) is { } source &&
                                    (GameMetadata.EqdpBits(GameMetadata.RepositionEqdp(source, _src.Slot, _tgt.Slot), _tgt.Slot) & 1) != 0 &&
                                    ShipsRaceMaterial(result, race) ? 1 : 0);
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
                    Add(entry, note);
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
                    _plan.Changes.Add(new GearPlanChange("Metadata", holder.Label, note, GearManipulations.Describe(entry)));
                }
            }

            // EQP / GMP: visibility of other slots and the visor, only meaningful for the same slot.
            if (_src.Slot.HasEqp() && _tgt.Slot == _src.Slot && Game(GameMetadata.EqpFile) is { } eqp)
            {
                var source = GameMetadata.ReadExpandedEntry(eqp, _src.SetId, GameMetadata.DefaultEqpEntry);
                if (source != GameMetadata.ReadExpandedEntry(eqp, _tgt.SetId, GameMetadata.DefaultEqpEntry))
                    Add(GearManipulations.Eqp(_tgt, source), "source visibility flags");
            }
            else if (_src.Slot.HasEqp() && _tgt.Slot != _src.Slot)
                Warn("eqp_not_transferable",
                    $"Visibility flags (EQP) of the {_src.Slot} slot do not apply to the {_tgt.Slot} slot; the target keeps its own.");

            if (_src.Slot.HasGmp() && _tgt.Slot.HasGmp() && Game(GameMetadata.GmpFile) is { } gmp)
            {
                var source = GameMetadata.ReadExpandedEntry(gmp, _src.SetId, 0);
                if (source != GameMetadata.ReadExpandedEntry(gmp, _tgt.SetId, 0))
                    Add(GearManipulations.Gmp(_tgt, source), "source visor settings");
            }

            // EST: extra skeletons (physics bones) for heads and bodies.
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
                    Add(GearManipulations.Est(_tgt, race, source), "source extra skeleton");
                }
            }

            // IMC: every target variant shows the source variant's material set and attributes.
            foreach (var variant in TargetVariants)
            {
                var vanilla = _targetImc.TryGetValue(variant, out var entry) ? entry : (ImcEntry?)null;
                var wanted = _sourceEntry with { SoundId = vanilla?.SoundId ?? _sourceEntry.SoundId };
                if (vanilla == wanted) continue;
                Add(GearManipulations.Imc(_tgt, variant, wanted), $"source variant {_sourceVariant}");
            }

            if (added.Count == 0) return;
            var manipulations = defaults.GetOrCreateManipulations();
            foreach (var manipulation in added) manipulations.Add(manipulation);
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
                    if (Json.TryGetBool(node["OnlyAttributes"], out var only) && only && SourceGroupEntry(node) is { } look)
                    {
                        node["OnlyAttributes"] = false;
                        node["DefaultEntry"] = (_targetImc.TryGetValue(TargetVariant, out var own) ? look with { SoundId = own.SoundId } : look).ToJson();
                    }
                    _plan.Changes.Add(new GearPlanChange("IMC group", group.Name, Describe(_src), Describe(_tgt with { Variant = TargetVariant })));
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
                g.Containers.Any(c => (c.Manipulations?.OfType<JsonObject>() ?? []).Any(m => GearManipulations.ImcGroupCovers(copy, m)))).ToList();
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

        private void PruneGroups(PenumbraMod result)
            => ModGroupPruning.Prune(result, _mod, group => _plan.Changes.Add(
                new GearPlanChange("Group", group.Name, "option group", "not included (no converted content)")), _context.KeptGroups());

        // ── Race conversion ─────────────────────────────────────────────────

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
                _ = MdlFile.Read(output);
                _plan.Changes.Add(new GearPlanChange("Model", origin, RaceNames.Name(from),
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
            foreach (var manipulation in container.Manipulations?.OfType<JsonObject>() ?? [])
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
            var target = SkeletonFile(to, skeleton);
            if (_files.ContainsKey(target) || _swaps.ContainsKey(target) || Game(target) != null)
            {
                EnqueueSkeleton(to, skeleton);
                return;
            }

            var sourceFolder = GearSlots.ExtraSkeletonFolder(_src.Slot, from, skeleton)!;
            var shipped = _files.Keys.Concat(_swaps.Keys).Where(p => p.StartsWith(sourceFolder, StringComparison.Ordinal)).ToList();
            foreach (var path in shipped) _map[path] = RaceSkeletonPath(path, from, to);
            foreach (var path in new[] { SkeletonFile(from, skeleton), PhysicsFile(from, skeleton) })
                if (!shipped.Contains(path) && Game(path) is { } bytes)
                {
                    _generated[path] = bytes;
                    _map[path] = RaceSkeletonPath(path, from, to);
                }

            if (!_map.ContainsKey(SkeletonFile(from, skeleton)))
            {
                Warn("extra_skeleton_missing",
                    $"The item loads extra skeleton m{skeleton:D4}, which neither the mod nor the game has for " +
                    $"{RaceNames.Name(from)} or {RaceNames.Name(to)}; the model may not show for {RaceNames.Name(to)}.");
                return;
            }
            _plan.Changes.Add(new GearPlanChange("Extra skeleton", "Default", $"{RaceNames.Name(from)} m{skeleton:D4}",
                $"copied for {RaceNames.Name(to)}, who has none"));
            Warn("race_skeleton_copied",
                $"{RaceNames.Name(to)} has no extra skeleton m{skeleton:D4} of its own, so the {RaceNames.Name(from)} one is copied " +
                "for it: the model shows, but the bones it moves keep their " + RaceNames.Name(from) + " positions.");
        }

        private string SkeletonFile(ushort race, ushort skeleton)
            => $"{GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)}skl_c{race:D4}m{skeleton:D4}.sklb";

        private string PhysicsFile(ushort race, ushort skeleton)
            => $"{GearSlots.ExtraSkeletonFolder(_src.Slot, race, skeleton)}phy_c{race:D4}m{skeleton:D4}.phyb";

        /// <summary>A path in one race's extra skeleton folder, moved to another race's.</summary>
        private static string RaceSkeletonPath(string path, ushort from, ushort to)
            => path.Replace($"c{from:D4}/skeleton/", $"c{to:D4}/skeleton/", StringComparison.OrdinalIgnoreCase)
                .Replace($"_c{from:D4}m", $"_c{to:D4}m", StringComparison.OrdinalIgnoreCase);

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
            foreach (var manipulation in container.Manipulations?.OfType<JsonObject>() ?? [])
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
            foreach (var original in _mod.Containers)
            {
                // As in RetargetManipulations: the result holds what earlier conversions of a run made.
                var container = result.GetContainer(original.Address);
                if ((keepUnrelated ? container.Manipulations : original.Manipulations) is not { } manipulations) continue;
                var output = new JsonArray();
                if (!keepUnrelated && container.Manipulations is { } earlier)
                    foreach (var node in earlier)
                        output.Add(node?.DeepClone());
                var converted = new List<JsonObject>();
                foreach (var node in manipulations)
                {
                    if (node is not JsonObject manipulation) continue;
                    if (!IsRaceEntry(manipulation, out var race))
                    {
                        if (keepUnrelated || GearManipulations.Retarget(manipulation, _src, _src, _sourceVariant, [_sourceVariant]).Kind
                            != RetargetKind.Unrelated)
                            output.Add(manipulation.DeepClone());
                        continue;
                    }
                    if (race != from)
                    {
                        // A new mod is about the target race, whose own skeleton goes on applying to it.
                        if (keepUnrelated || race == to && GearManipulations.IsEstFor(manipulation, _src))
                            output.Add(manipulation.DeepClone());
                        continue;
                    }

                    var copy = (JsonObject)manipulation.DeepClone();
                    var (raceName, gender) = GenderRaces.Names(to);
                    copy["Manipulation"]!["Race"] = raceName;
                    copy["Manipulation"]!["Gender"] = gender;
                    converted.Add(copy);
                    if (keepUnrelated && KeepsSource) output.Add(manipulation.DeepClone());
                    _plan.Changes.Add(new GearPlanChange("Metadata", original.Label, GearManipulations.Describe(manipulation),
                        GearManipulations.Describe(copy) + (keepUnrelated && !KeepsSource ? " (moved with the model)" : string.Empty)));
                }

                // A converted entry wins over the mod's own one for the target race.
                var identities = converted.Select(GearManipulations.Identity).ToHashSet(StringComparer.Ordinal);
                var merged = new JsonArray();
                foreach (var node in output)
                    if (node is JsonObject existing && identities.Contains(GearManipulations.Identity(existing)))
                        Warn("metadata_replaced", $"{original.Label}: {GearManipulations.Describe(existing)} is replaced by the converted model's entry.");
                    else merged.Add(node?.DeepClone());
                foreach (var item in converted) merged.Add(item);

                if (merged.Count > 0) container.Node["Manipulations"] = merged;
                else container.Node.Remove("Manipulations");
            }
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
                var own = holder.Manipulations?.OfType<JsonObject>().LastOrDefault(m => GearManipulations.IsEqdpFor(m, _src, to));
                if (own != null)
                {
                    // The mod's entry, or the source race's given to the target, must still let it load its model.
                    if (Json.TryGetInt(own["Manipulation"]!["Entry"], out var entry) && !GameMetadata.EqdpHasModel((ushort)entry, _src.Slot))
                    {
                        own["Manipulation"]!["Entry"] = Json.SameKindNumber(own["Manipulation"]!["Entry"], entry | 2 << shift);
                        _plan.Changes.Add(new GearPlanChange("Metadata", holder.Label, $"{RaceNames.Name(to)} model shipped by the mod",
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
                _plan.Changes.Add(new GearPlanChange("Metadata", holder.Label, note, GearManipulations.Describe(manipulation)));
            }
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private byte[]? Local(string fullPath)
        {
            if (_localCache.TryGetValue(fullPath, out var cached)) return cached;
            byte[]? bytes = null;
            if (File.Exists(fullPath))
            {
                PathSafety.EnsureContained(_root, fullPath, requireExisting: true);
                bytes = File.ReadAllBytes(fullPath);
                _plan.InputFiles.Add(fullPath);
            }
            else Warn("missing_local_file", $"{Path.GetRelativePath(_root, fullPath)} is referenced by the mod but does not exist.");
            _localCache[fullPath] = bytes;
            return bytes;
        }

        private byte[]? Game(string path)
        {
            path = GamePath.Normalize(path);
            if (_gameCache.TryGetValue(path, out var cached)) return cached;
            byte[]? bytes;
            try { bytes = _game.ReadFile(path); }
            catch (Exception) { bytes = null; }
            _gameCache[path] = bytes;
            return bytes;
        }

        private void Warn(string code, string message) => _plan.Report(code, message, false);

        private void Block(string code, string message) => _plan.Report(code, message, true);

        private static string Describe(GearItem item) => $"{item.Slot} {item.PathEndpoint.Token} (variant {item.Variant})";
    }

    /// <summary>Hands out unique mod-relative destinations (case-insensitive, like Windows).</summary>
    internal sealed class LocalAllocator
    {
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool _reuseReleased;

        /// <param name="reuseReleased">
        /// False when several conversions share the allocator. A name one of them vacates must
        /// not be handed to another, or the second would write over a file the first still moves.
        /// </param>
        public LocalAllocator(string? existingRoot, bool reuseReleased = true)
        {
            _reuseReleased = reuseReleased;
            if (existingRoot == null) return;
            foreach (var file in System.IO.Directory.EnumerateFiles(existingRoot, "*", SearchOption.AllDirectories))
                _taken.Add(Path.GetRelativePath(existingRoot, file));
        }

        /// <summary>Reserves <paramref name="wanted"/> (or a numbered variant). <paramref name="self"/> may be reused.</summary>
        public string Reserve(string wanted, string? self)
        {
            wanted = GamePath.ToLocal(wanted);
            var candidate = wanted;
            for (var i = 2; _taken.Contains(candidate) &&
                            !string.Equals(candidate, self, StringComparison.OrdinalIgnoreCase); i++)
                candidate = AppendNumber(wanted, i);
            _taken.Add(candidate);
            return candidate;
        }

        public void Release(string path)
        {
            if (_reuseReleased) _taken.Remove(path);
        }

        private static string AppendNumber(string path, int number)
            => Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
                $"{Path.GetFileNameWithoutExtension(path)}_{number}{Path.GetExtension(path)}");
    }
}
